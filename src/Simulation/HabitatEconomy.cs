using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum PowerPolicy { WaterFirst, FoodFirst, ManufacturingFirst }
public enum Infrastructure { SolarArray, Hydroponics, Recycler, Workshop, Storage, Housing }

// A module rating is an abstract daily throughput, not a physical plant model.
// All material inventories use gram-seconds, like the core food/water ledger.
public sealed record EconomyDesign(int GenerationWatts, int EssentialWatts,
    int FoodWatts, int RecyclerWatts, int WorkshopWatts, long FoodGramsPerDay,
    int RecoveryPercent, long PartsGramsPerDay, long FoodCapacityGrams,
    long WaterCapacityGrams, long PartsCapacityGrams);
public sealed record EconomyState(EconomyDesign Design, PowerPolicy Policy,
    long PrecursorUnits, long MaterialUnits, long PartsUnits,
    decimal FoodProducedUnits = 0, decimal WaterRecoveredUnits = 0,
    decimal PartsProducedUnits = 0, decimal PartsUsedUnits = 0,
    decimal ConstructionUsedUnits = 0, decimal EnergyUsedWattSeconds = 0);
public sealed record EconomyFlow(int GenerationWatts, int EssentialWatts, int FoodWatts,
    int RecyclerWatts, int WorkshopWatts, int AdultOperators,
    long FoodDemand, long WaterDemand, long FoodProduction, long WaterRecovery, long PartsProduction, int ResearchWatts = 0);

public sealed partial class SimulationCore
{
    private const long MaxModuleGrams = 1000000000;
    private const int MaxModuleWatts = 1000000;
    private const int PartsGramsPerRepairPoint = 1;

    public void EnableEconomy(EconomyDesign design, long precursorGrams, long materialGrams,
        long partsGrams, PowerPolicy policy = PowerPolicy.WaterFirst)
    {
        if (state.Economy != null) throw new InvalidOperationException("Economy already enabled.");
        if (state.LifeCycles == null || state.Maintenance == null)
            throw new InvalidOperationException("Enable habitat life cycles and maintenance first.");
        var candidate = state with { Economy = new EconomyState(design, policy,
            ToUnits(precursorGrams), ToUnits(materialGrams), ToUnits(partsGrams)) };
        ValidateEconomy(candidate);
        state = candidate;
        RecheckEconomyShortage();
        Record(HistoryKind.EconomyEnabled, "Finite habitat production enabled");
    }

    private static EconomyFlow CalculateEconomy(WorldState s)
    {
        var e = s.Economy!;
        var d = e.Design;
        long population = s.Crew.LongCount(c => c.IsAlive);
        long food = checked(EffectiveFoodPerPerson(s.Rates, s.Rations) * population);
        long water = checked(WaterPerPerson(s.Rates, s.Maintenance) * population);
        int essential = Math.Min(d.GenerationWatts, d.EssentialWatts);
        int remaining = d.GenerationWatts - essential;
        int foodWatts = 0, recyclerWatts = 0, workshopWatts = 0;
        int Allocate(int demand)
        {
            int grant = Math.Min(remaining, demand);
            remaining -= grant;
            return grant;
        }

        // A daily maintenance assignment reserves those adults from production.
        // Production uses shared operator capacity, not a second task scheduler.
        int operators = s.Crew.Count(c => c.LifeStage == LifeStage.Adult && !Protected(c) && !ResearchReserved(s, c) &&
            c.Id != s.Maintenance?.LeadId && c.Id != s.Maintenance?.AssistantId);
        bool foodAvailable = operators > 0 && d.FoodGramsPerDay > 0;
        bool partsAvailable = operators > 0 && d.PartsGramsPerDay > 0;
        void Food() => foodWatts = Allocate(foodAvailable ? d.FoodWatts : 0);
        void Water() => recyclerWatts = Allocate(population > 0 ? d.RecyclerWatts : 0);
        void Parts() => workshopWatts = Allocate(partsAvailable ? d.WorkshopWatts : 0);
        switch (e.Policy)
        {
            case PowerPolicy.FoodFirst: Food(); Water(); Parts(); break;
            case PowerPolicy.ManufacturingFirst: Parts(); Water(); Food(); break;
            default: Water(); Food(); Parts(); break;
        }

        // One adult supports half of nominal shared production throughput;
        // two support full throughput. Water recovery is automatic.
        long Rated(long nominal, int supplied, int required) =>
            required == 0 ? 0 : (long)((decimal)nominal * supplied / required * Math.Min(operators, 2) / 2);
        int researchWatts = ResearchReady(s) ? Allocate(ResearchSpecification(s.Research!.ActiveProject!.Value).Watts) : 0;
        int recoveryPercent = TechnologyOperational(s, Technology.AdvancedRecycling) ? Math.Min(98, d.RecoveryPercent + 3) : d.RecoveryPercent;
        long partRating = TechnologyOperational(s, Technology.PrecisionFabrication) ? d.PartsGramsPerDay * 5 / 4 : d.PartsGramsPerDay;
        long recovery = d.RecyclerWatts == 0 ? 0 : (long)((decimal)water * recoveryPercent *
            (s.Maintenance?.ConditionBasisPoints ?? 0) * recyclerWatts /
            (100m * 10000 * d.RecyclerWatts));
        return new EconomyFlow(d.GenerationWatts, essential, foodWatts, recyclerWatts,
            workshopWatts, operators, food, water, Rated(d.FoodGramsPerDay, foodWatts, d.FoodWatts),
            recovery, Rated(partRating, workshopWatts, d.WorkshopWatts), researchWatts);
    }

    public EconomyFlow EconomyForecast() => state.Economy == null
        ? throw new InvalidOperationException("No habitat economy.") : CalculateEconomy(state);

    // The food tank and precursor reserve jointly support consumption, but
    // conversion throughput can constrain survival before feedstock runs out.
    private static long FoodRunway(WorldState s, EconomyFlow f)
    {
        if (f.FoodDemand == 0) return long.MaxValue;
        long combined = (long)Math.Min(long.MaxValue,
            ((decimal)s.FoodUnits + s.Economy!.PrecursorUnits) / f.FoodDemand);
        long throughput = f.FoodDemand > f.FoodProduction
            ? s.FoodUnits / (f.FoodDemand - f.FoodProduction) : long.MaxValue;
        return Math.Min(combined, throughput);
    }

    private static long EconomyRunway(WorldState s, EconomyFlow f) =>
        Math.Min(FoodRunway(s, f), Runway(s.WaterUnits, f.WaterDemand - f.WaterRecovery));

    private static ResourceShortage EconomyShortage(WorldState s, EconomyFlow f)
    {
        var result = ResourceShortage.None;
        if (FoodRunway(s, f) == 0) result |= ResourceShortage.Food;
        if (Runway(s.WaterUnits, f.WaterDemand - f.WaterRecovery) == 0) result |= ResourceShortage.Water;
        return result;
    }

    private SupplyForecast ForecastEconomy()
    {
        var f = CalculateEconomy(state);
        long food = FoodRunway(state, f), water = Runway(state.WaterUnits, f.WaterDemand - f.WaterRecovery);
        long? remaining = state.Voyage == null ? null : Math.Max(0, state.Voyage.ArrivalSecond - state.Second);
        var limiting = food == long.MaxValue && water == long.MaxValue ? ResourceShortage.None :
            food == water ? ResourceShortage.Food | ResourceShortage.Water :
            food < water ? ResourceShortage.Food : ResourceShortage.Water;
        double? foodBalance = null, waterBalance = null;
        if (remaining is long t)
        {
            double gross = (double)t * f.FoodDemand;
            double produced = Math.Min(state.Economy!.PrecursorUnits, (double)t * f.FoodProduction);
            foodBalance = Math.Min(state.Economy.Design.FoodCapacityGrams,
                (state.FoodUnits + produced - gross) / SecondsPerDay);
            waterBalance = (state.WaterUnits - (double)t * (f.WaterDemand - f.WaterRecovery)) / SecondsPerDay;
        }
        return new SupplyForecast(Math.Min(food, water), remaining, foodBalance, waterBalance, limiting);
    }

    private void AdvanceEconomy(long seconds, EconomyFlow f)
    {
        AdvanceResearch(seconds, f);
        var e = state.Economy!;
        var d = e.Design;
        // A full output tank curtails production without wasting the input.
        // All arithmetic uses integer units, including fractional grams.
        decimal consumed = (decimal)f.FoodDemand * seconds;
        long produced = (long)Math.Min(e.PrecursorUnits, Math.Min((decimal)f.FoodProduction * seconds,
            ToUnits(d.FoodCapacityGrams) - (decimal)state.FoodUnits + consumed));
        long food = (long)(state.FoodUnits + (decimal)produced - consumed);
        decimal recovered = (decimal)f.WaterRecovery * seconds;
        long water = (long)(state.WaterUnits - (decimal)f.WaterDemand * seconds + recovered);
        long parts = (long)Math.Min(WorkshopMaterialAvailable(f), Math.Min((decimal)f.PartsProduction * seconds,
            ToUnits(d.PartsCapacityGrams) - e.PartsUnits));
        decimal energy = (decimal)(f.EssentialWatts + f.FoodWatts + f.RecyclerWatts + f.WorkshopWatts + f.ResearchWatts) * seconds;
        state = state with { FoodUnits = food, WaterUnits = water, Economy = e with
        {
            PrecursorUnits = e.PrecursorUnits - produced,
            MaterialUnits = e.MaterialUnits - parts,
            PartsUnits = e.PartsUnits + parts,
            FoodProducedUnits = e.FoodProducedUnits + produced,
            WaterRecoveredUnits = e.WaterRecoveredUnits + recovered,
            PartsProducedUnits = e.PartsProducedUnits + parts,
            EnergyUsedWattSeconds = e.EnergyUsedWattSeconds + energy
        }};
    }

    private int FundMaintenance(int repair)
    {
        var e = state.Economy!;
        long cost = ToUnits(PartsGramsPerRepairPoint);
        int funded = (int)Math.Min(repair, e.PartsUnits / cost);
        long used = funded * cost;
        state = state with { Economy = e with { PartsUnits = e.PartsUnits - used,
            PartsUsedUnits = e.PartsUsedUnits + used } };
        return funded;
    }

    private void RecheckEconomyShortage()
    {
        if (state.Blocked != ResourceShortage.None)
            state = state with { Blocked = CurrentShortage() };
    }

    public void SetPowerPolicy(PowerPolicy policy)
    {
        if (!Enum.IsDefined(policy)) throw new ArgumentOutOfRangeException(nameof(policy));
        var e = state.Economy ?? throw new InvalidOperationException("No habitat economy.");
        if (e.Policy == policy) return;
        state = state with { Economy = e with { Policy = policy } };
        RecheckEconomyShortage();
        Record(HistoryKind.PowerPolicyChanged, policy.ToString());
    }

    // External delivery is an explicit scenario command, not free production.
    public void StockEconomy(long precursorGrams, long materialGrams)
    {
        if (state.Campaign != null) throw new InvalidOperationException("Campaign supplies must be acquired through settlement trade.");
        var e = state.Economy ?? throw new InvalidOperationException("No habitat economy.");
        if (precursorGrams < 0 || materialGrams < 0 || (precursorGrams == 0 && materialGrams == 0))
            throw new ArgumentException("Supply quantities must be nonnegative and nonempty.");
        long precursor = checked(e.PrecursorUnits + ToUnits(precursorGrams));
        long material = checked(e.MaterialUnits + ToUnits(materialGrams));
        state = state with { Economy = e with { PrecursorUnits = precursor, MaterialUnits = material } };
        RecheckEconomyShortage();
        Record(HistoryKind.EconomyStocked, $"precursors={precursorGrams};materials={materialGrams}");
    }

    public void BuildInfrastructure(Infrastructure module)
    {
        var e = state.Economy ?? throw new InvalidOperationException("No habitat economy.");
        var d = e.Design;
        var rules = state.LifeCycles!;
        long costGrams;
        switch (module)
        {
            case Infrastructure.SolarArray: costGrams = 50000; d = d with { GenerationWatts = checked(d.GenerationWatts + 500) }; break;
            case Infrastructure.Hydroponics: costGrams = 40000; d = d with {
                FoodGramsPerDay = checked(d.FoodGramsPerDay + 1000), FoodWatts = checked(d.FoodWatts + 250) }; break;
            case Infrastructure.Recycler: costGrams = 30000;
                if (d.RecoveryPercent >= 95) throw new InvalidOperationException("Recycler efficiency limit reached.");
                d = d with { RecoveryPercent = Math.Min(95, d.RecoveryPercent + 5), RecyclerWatts = checked(d.RecyclerWatts + 100) }; break;
            case Infrastructure.Workshop: costGrams = 40000; d = d with {
                PartsGramsPerDay = checked(d.PartsGramsPerDay + 100), WorkshopWatts = checked(d.WorkshopWatts + 250) }; break;
            case Infrastructure.Storage: costGrams = 20000; d = d with {
                FoodCapacityGrams = checked(d.FoodCapacityGrams + 100000),
                WaterCapacityGrams = checked(d.WaterCapacityGrams + 100000),
                PartsCapacityGrams = checked(d.PartsCapacityGrams + 10000) }; break;
            case Infrastructure.Housing: costGrams = 80000;
                rules = rules with { PopulationCapacity = checked(rules.PopulationCapacity + 2) }; break;
            default: throw new ArgumentOutOfRangeException(nameof(module));
        }
        long cost = ToUnits(costGrams);
        if (e.MaterialUnits < cost) throw new InvalidOperationException("Insufficient construction material.");
        var candidate = state with { LifeCycles = rules, Economy = e with { Design = d,
            MaterialUnits = e.MaterialUnits - cost, ConstructionUsedUnits = e.ConstructionUsedUnits + cost } };
        ValidateRules(rules);
        ValidateEconomy(candidate);
        _ = checked(state.Rates.FoodGramsPerPersonDay * rules.PopulationCapacity);
        _ = checked((state.Rates.WaterGramsPerPersonDay + state.Rates.WaterGramsPerPersonDay / 4) * rules.PopulationCapacity);
        state = candidate;
        RecheckEconomyShortage();
        Record(HistoryKind.InfrastructureBuilt, $"{module}: {costGrams} g material");
    }

    private static void ValidateEconomy(WorldState s)
    {
        if (s.Economy is not { } e) return;
        var d = e.Design;
        bool Watts(int v) => v >= 0 && v <= MaxModuleWatts;
        bool Rate(long v) => v >= 0 && v <= MaxModuleGrams;
        bool Capacity(long v) => v > 0 && v <= long.MaxValue / SecondsPerDay;
        if (s.LifeCycles == null || s.Maintenance == null || d == null ||
            !Enum.IsDefined(e.Policy) || !Watts(d.GenerationWatts) || !Watts(d.EssentialWatts) ||
            !Watts(d.FoodWatts) || !Watts(d.RecyclerWatts) || !Watts(d.WorkshopWatts) ||
            !Rate(d.FoodGramsPerDay) || !Rate(d.PartsGramsPerDay) ||
            d.RecoveryPercent < 0 || d.RecoveryPercent > 95 ||
            d.FoodGramsPerDay > 0 && d.FoodWatts == 0 ||
            d.PartsGramsPerDay > 0 && d.WorkshopWatts == 0 ||
            d.RecoveryPercent > 0 && d.RecyclerWatts == 0 ||
            !Capacity(d.FoodCapacityGrams) || !Capacity(d.WaterCapacityGrams) || !Capacity(d.PartsCapacityGrams) ||
            e.PrecursorUnits < 0 || e.MaterialUnits < 0 || e.PartsUnits < 0 ||
            e.PartsUnits > ToUnits(d.PartsCapacityGrams) || s.FoodUnits > ToUnits(d.FoodCapacityGrams) ||
            s.WaterUnits > ToUnits(d.WaterCapacityGrams) ||
            e.FoodProducedUnits < 0 || e.WaterRecoveredUnits < 0 || e.PartsProducedUnits < 0 ||
            e.PartsUsedUnits < 0 || e.ConstructionUsedUnits < 0 || e.EnergyUsedWattSeconds < 0)
            throw new InvalidDataException("Invalid habitat economy.");
        // Bound per-day rates before the power/throughput arithmetic.
        if (s.Rates.FoodGramsPerPersonDay > MaxModuleGrams || s.Rates.WaterGramsPerPersonDay > MaxModuleGrams)
            throw new InvalidDataException("Habitat demand exceeds supported rate range.");
    }
}
