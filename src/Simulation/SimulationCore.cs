using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SpaceRpg.Simulation;

public enum VoyageStage { Idle, Waiting, InFlight, Arrived }
[Flags]
public enum ResourceShortage { None = 0, Food = 1, Water = 2 }
public enum HistoryKind { VoyageScheduled, Departed, Arrived, SuppliesExhausted, Resupplied, RationPolicyChanged }
public enum RationPolicy { Normal, Reduced }

public sealed record CrewMember(string Id, string Name, string Role, long BirthSecond,
    long MoraleUnits = 8640000, int RationStressPerDay = 2)
{
    public decimal Morale => MoraleUnits / 86400m;
}
public sealed record SupplyForecast(long SecondsUntilShortage, long? SecondsToArrival,
    decimal? FoodBalanceAtArrivalGrams, decimal? WaterBalanceAtArrivalGrams,
    ResourceShortage LimitingSupply);
public sealed record ConsumptionRates(long FoodGramsPerPersonDay, long WaterGramsPerPersonDay);
public sealed record TransferParameters(double OriginRadiusKm, double DestinationRadiusKm,
    double CentralMu, double OriginAngle, double DestinationAngle,
    long WetMassGrams, double SpecificImpulseSeconds);
public sealed record VoyageSchedule(
    string Destination, long StartSecond, long DepartureSecond, long ArrivalSecond,
    long DepartureFuelGrams, long ArrivalFuelGrams, TransferParameters? Transfer = null);
public sealed record HistoryEvent(long Sequence, long Second, HistoryKind Kind, string Detail);

// Food and water are stored in gram-seconds (one gram = 86400 units).
// This integer representation makes time acceleration independent of step size.
public sealed record WorldState(
    int SchemaVersion, long Second, long FoodUnits, long WaterUnits, long FuelGrams,
    ConsumptionRates Rates, CrewMember[] Crew, VoyageSchedule? Voyage,
    VoyageStage Stage, ResourceShortage Blocked, HistoryEvent[] History,
    RationPolicy Rations = RationPolicy.Normal)
{
    public decimal FoodGrams => FoodUnits / 86400m;
    public decimal WaterGrams => WaterUnits / 86400m;
}

public sealed class SimulationCore
{
    public const long SecondsPerDay = 86400;
    private WorldState state;
    private readonly List<HistoryEvent> history;
    private const long MaxMorale = 100 * SecondsPerDay;
    private long FoodRate => checked(EffectiveFoodPerPerson(state.Rates, state.Rations) * state.Crew.LongLength);
    private long WaterRate => checked(state.Rates.WaterGramsPerPersonDay * state.Crew.LongLength);
    private static long EffectiveFoodPerPerson(ConsumptionRates rates, RationPolicy policy) =>
        policy == RationPolicy.Reduced
            ? rates.FoodGramsPerPersonDay - rates.FoodGramsPerPersonDay / 4
            : rates.FoodGramsPerPersonDay;

    private SimulationCore(WorldState snapshot)
    {
        Validate(snapshot);
        state = snapshot with { Crew = snapshot.Crew.ToArray(), History = Array.Empty<HistoryEvent>() };
        history = new List<HistoryEvent>(snapshot.History);
    }

    public static SimulationCore Create(IEnumerable<CrewMember> crew, ConsumptionRates rates,
        long foodGrams, long waterGrams, long fuelGrams)
    {
        ArgumentNullException.ThrowIfNull(crew);
        return Restore(new WorldState(1, 0, ToUnits(foodGrams), ToUnits(waterGrams),
            fuelGrams, rates, crew.ToArray(), null, VoyageStage.Idle,
            ResourceShortage.None, Array.Empty<HistoryEvent>()));
    }

    public static SimulationCore Restore(WorldState snapshot) => new(snapshot);
    public WorldState Snapshot() => state with { Crew = state.Crew.ToArray(), History = history.ToArray() };

    private static long ToUnits(long grams)
    {
        if (grams < 0) throw new ArgumentOutOfRangeException(nameof(grams));
        return checked(grams * SecondsPerDay);
    }

    public void ScheduleVoyage(string destination, long waitSeconds, long flightSeconds,
        long departureFuelGrams, long arrivalFuelGrams, TransferParameters? transfer = null)
    {
        if (state.Stage is VoyageStage.Waiting or VoyageStage.InFlight)
            throw new InvalidOperationException("A voyage is already active.");
        if (state.Blocked != ResourceShortage.None)
            throw new InvalidOperationException("Resolve the supply shortage first.");
        if (string.IsNullOrWhiteSpace(destination) || waitSeconds < 0 || flightSeconds <= 0 ||
            departureFuelGrams < 0 || arrivalFuelGrams < 0)
            throw new ArgumentException("Invalid voyage parameters.");
        ValidateTransfer(transfer);
        if (checked(departureFuelGrams + arrivalFuelGrams) > state.FuelGrams)
            throw new InvalidOperationException("Insufficient propellant for both burns.");

        long departure = checked(state.Second + waitSeconds);
        long arrival = checked(departure + flightSeconds);
        var voyage = new VoyageSchedule(destination, state.Second, departure, arrival,
            departureFuelGrams, arrivalFuelGrams, transfer);
        state = state with { Voyage = voyage, Stage = VoyageStage.Waiting };
        Record(HistoryKind.VoyageScheduled, destination);
        ProcessBoundary();
    }

    // Advances to the earliest requested time, burn boundary or resource shortage.
    // No resource ever becomes negative; a shortage stops the clock until resupply.
    public long AdvanceTo(long targetSecond)
    {
        if (targetSecond < state.Second) throw new ArgumentOutOfRangeException(nameof(targetSecond));
        while (state.Second < targetSecond)
        {
            if (state.Blocked != ResourceShortage.None) break;
            long boundary = state.Stage switch
            {
                VoyageStage.Waiting => state.Voyage!.DepartureSecond,
                VoyageStage.InFlight => state.Voyage!.ArrivalSecond,
                _ => targetSecond
            };
            long wanted = Math.Min(targetSecond, boundary) - state.Second;
            long foodRate = FoodRate, waterRate = WaterRate;
            long available = Math.Min(state.FoodUnits / foodRate, state.WaterUnits / waterRate);
            long step = Math.Min(wanted, available);
            if (step > 0)
            {
                state = state with
                {
                    Second = state.Second + step,
                    FoodUnits = state.FoodUnits - step * foodRate,
                    WaterUnits = state.WaterUnits - step * waterRate,
                    Crew = AdvanceCrew(step)
                };
            }
            ProcessBoundary();
            if (state.Second < targetSecond && step < wanted)
            {
                var shortage = CurrentShortage();
                state = state with { Blocked = shortage };
                Record(HistoryKind.SuppliesExhausted, shortage.ToString());
                break;
            }
        }
        return state.Second;
    }

    // Fixed-point morale: one point is 86400 units. Rate changes are commands,
    // never dependent on render frames or how the player partitions time.
    private CrewMember[] AdvanceCrew(long seconds)
    {
        return state.Crew.Select(member =>
        {
            long units = member.MoraleUnits;
            if (state.Rations == RationPolicy.Normal)
                units += Math.Min(seconds, MaxMorale - units);
            else if (member.RationStressPerDay > 0)
            {
                long rate = member.RationStressPerDay;
                units = seconds > units / rate ? 0 : units - seconds * rate;
            }
            return member with { MoraleUnits = units };
        }).ToArray();
    }

    public void SetRations(RationPolicy policy)
    {
        if (!Enum.IsDefined(policy)) throw new ArgumentOutOfRangeException(nameof(policy));
        if (state.Rations == policy) return;
        state = state with { Rations = policy };
        if (state.Blocked != ResourceShortage.None)
            state = state with { Blocked = CurrentShortage() };
        Record(HistoryKind.RationPolicyChanged, policy.ToString());
    }

    public SupplyForecast Forecast()
    {
        long foodSeconds = state.FoodUnits / FoodRate;
        long waterSeconds = state.WaterUnits / WaterRate;
        long? remaining = state.Voyage == null ? null : Math.Max(0, state.Voyage.ArrivalSecond - state.Second);
        ResourceShortage limiting = foodSeconds == waterSeconds
            ? ResourceShortage.Food | ResourceShortage.Water
            : foodSeconds < waterSeconds ? ResourceShortage.Food : ResourceShortage.Water;
        // Decimal avoids overflow in the signed projected inventory for long trips.
        return new SupplyForecast(Math.Min(foodSeconds, waterSeconds), remaining,
            remaining.HasValue ? (state.FoodUnits - (decimal)remaining.Value * FoodRate) / SecondsPerDay : null,
            remaining.HasValue ? (state.WaterUnits - (decimal)remaining.Value * WaterRate) / SecondsPerDay : null,
            limiting);
    }

    public void Resupply(long foodGrams, long waterGrams, long fuelGrams)
    {
        if (foodGrams < 0 || waterGrams < 0 || fuelGrams < 0 ||
            (foodGrams == 0 && waterGrams == 0 && fuelGrams == 0))
            throw new ArgumentException("Supply quantities must be nonnegative and nonempty.");
        // This is a command, not automatic access to stores. The game adapter must
        // authorize transfers from an actual inventory before invoking it.
        long food = checked(state.FoodUnits + ToUnits(foodGrams));
        long water = checked(state.WaterUnits + ToUnits(waterGrams));
        long fuel = checked(state.FuelGrams + fuelGrams);
        state = state with { FoodUnits = food, WaterUnits = water, FuelGrams = fuel };
        if (state.Blocked != ResourceShortage.None)
            state = state with { Blocked = CurrentShortage() };
        Record(HistoryKind.Resupplied, FormattableString.Invariant(
            $"food={foodGrams};water={waterGrams};fuel={fuelGrams}"));
    }

    private ResourceShortage CurrentShortage()
    {
        var result = ResourceShortage.None;
        if (state.FoodUnits < FoodRate) result |= ResourceShortage.Food;
        if (state.WaterUnits < WaterRate) result |= ResourceShortage.Water;
        return result;
    }

    private void ProcessBoundary()
    {
        var voyage = state.Voyage;
        if (voyage == null) return;
        if (state.Stage == VoyageStage.Waiting && state.Second == voyage.DepartureSecond)
        {
            state = state with { FuelGrams = state.FuelGrams - voyage.DepartureFuelGrams,
                Stage = VoyageStage.InFlight };
            Record(HistoryKind.Departed, voyage.Destination);
        }
        if (state.Stage == VoyageStage.InFlight && state.Second == voyage.ArrivalSecond)
        {
            state = state with { FuelGrams = state.FuelGrams - voyage.ArrivalFuelGrams,
                Stage = VoyageStage.Arrived };
            Record(HistoryKind.Arrived, voyage.Destination);
        }
    }

    private void Record(HistoryKind kind, string detail) =>
        history.Add(new HistoryEvent(history.Count + 1L, state.Second, kind, detail));

    public void Save(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, Snapshot());
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static SimulationCore Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Restore(JsonSerializer.Deserialize<WorldState>(stream)
            ?? throw new InvalidDataException("Missing simulation state."));
    }

    private static void ValidateTransfer(TransferParameters? p)
    {
        if (p == null) return;
        if (!double.IsFinite(p.OriginRadiusKm) || p.OriginRadiusKm <= 0 ||
            !double.IsFinite(p.DestinationRadiusKm) || p.DestinationRadiusKm <= 0 ||
            p.OriginRadiusKm == p.DestinationRadiusKm ||
            !double.IsFinite(p.CentralMu) || p.CentralMu <= 0 ||
            !double.IsFinite(p.OriginAngle) || !double.IsFinite(p.DestinationAngle) ||
            p.WetMassGrams <= 0 || !double.IsFinite(p.SpecificImpulseSeconds) ||
            p.SpecificImpulseSeconds <= 0)
            throw new ArgumentException("Invalid orbital transfer parameters.");
    }

    private static void Validate(WorldState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.SchemaVersion != 1 || s.Second < 0 || s.FoodUnits < 0 ||
            s.WaterUnits < 0 || s.FuelGrams < 0 || s.Rates == null ||
            s.Rates.FoodGramsPerPersonDay <= 0 || s.Rates.WaterGramsPerPersonDay <= 0 ||
            s.Crew == null || s.Crew.Length == 0 || s.History == null ||
            !Enum.IsDefined(s.Stage) || !Enum.IsDefined(s.Rations))
            throw new InvalidDataException("Invalid world state.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in s.Crew)
            if (member == null || string.IsNullOrWhiteSpace(member.Id) ||
                string.IsNullOrWhiteSpace(member.Name) || string.IsNullOrWhiteSpace(member.Role) ||
                member.BirthSecond > s.Second || member.MoraleUnits < 0 || member.MoraleUnits > MaxMorale ||
                member.RationStressPerDay < 0 || member.RationStressPerDay > 100 || !ids.Add(member.Id))
                throw new InvalidDataException("Invalid or duplicate crew identity.");

        // Check the normal rate too, so switching policies cannot overflow.
        _ = checked(s.Rates.FoodGramsPerPersonDay * s.Crew.LongLength);
        long f = checked(EffectiveFoodPerPerson(s.Rates, s.Rations) * s.Crew.LongLength);
        long w = checked(s.Rates.WaterGramsPerPersonDay * s.Crew.LongLength);
        var shortage = (s.FoodUnits < f ? ResourceShortage.Food : ResourceShortage.None) |
            (s.WaterUnits < w ? ResourceShortage.Water : ResourceShortage.None);
        if (s.Blocked != ResourceShortage.None && s.Blocked != shortage)
            throw new InvalidDataException("Invalid shortage state.");

        var v = s.Voyage;
        if ((v == null) != (s.Stage == VoyageStage.Idle))
            throw new InvalidDataException("Inconsistent voyage state.");
        if (v != null)
        {
            ValidateTransfer(v.Transfer);
            if (string.IsNullOrWhiteSpace(v.Destination) || v.StartSecond < 0 ||
                v.StartSecond > s.Second || v.DepartureSecond < v.StartSecond ||
                v.ArrivalSecond <= v.DepartureSecond || v.DepartureFuelGrams < 0 ||
                v.ArrivalFuelGrams < 0)
                throw new InvalidDataException("Invalid voyage schedule.");
            VoyageStage expected = s.Second < v.DepartureSecond ? VoyageStage.Waiting :
                s.Second < v.ArrivalSecond ? VoyageStage.InFlight : VoyageStage.Arrived;
            long remainingFuel = expected == VoyageStage.Waiting
                ? checked(v.DepartureFuelGrams + v.ArrivalFuelGrams)
                : expected == VoyageStage.InFlight ? v.ArrivalFuelGrams : 0;
            if (s.Stage != expected || s.FuelGrams < remainingFuel)
                throw new InvalidDataException("Inconsistent voyage clock or burn budget.");
        }

        long previous = -1;
        for (int i = 0; i < s.History.Length; i++)
        {
            var e = s.History[i];
            if (e == null || e.Sequence != i + 1L || e.Second < 0 ||
                e.Second < previous || e.Second > s.Second || !Enum.IsDefined(e.Kind) ||
                e.Detail == null)
                throw new InvalidDataException("Invalid history sequence.");
            previous = e.Second;
        }
    }
}
