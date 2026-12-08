using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;

namespace SpaceRpg.Simulation;

public enum FreightStage { Docked, Waiting, InFlight, Unloading, Mothballed, Retired }
public sealed record FreightTrip(string Origin, string Destination, Cargo Cargo, long InitialGrams,
    long BookedSecond, long DepartureSecond, long ArrivalSecond, long DepartureFuelGrams,
    long ArrivalFuelGrams, long PaidCredits, long InitialFuelGrams, long CompanyCost = 0);
public sealed record FreightVessel(string Id, string OwnerPort, string PortId, long BuiltSecond,
    FreightStage Stage = FreightStage.Docked, FreightTrip? Trip = null, long CargoGrams = 0,
    long FuelGrams = 0, long CompletedTrips = 0);
public sealed record FreightPlan(long DepartureSecond, long ArrivalSecond, long DepartureFuelGrams,
    long ArrivalFuelGrams, long FuelGrams, double DeltaV);

public sealed partial class SimulationCore
{
    public const long FreightDryGrams = 5000000;
    public const long FreightCapacityGrams = 5000000;
    public const long FreightFuelCapacityGrams = 10000000;
    public const long FreightBuildMaterialGrams = 5000000;
    public const long FreightBuildPartsGrams = 500000;
    public const double FreightIsp = 3000;

    public void EnableFreight()
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (c.Freight != null) throw new InvalidOperationException("Freight is already enabled.");
        state = state with { Campaign = c with { Freight = Array.Empty<FreightVessel>() } };
        Record(HistoryKind.FreightEnabled, "Independent freight construction and trade enabled.");
    }

    // Same circular prograde Hohmann equations, phase convention, second
    // rounding and sequential rocket-equation burns as the player adapter.
    // Solve minimum loaded fuel iteratively, including fuel's own mass.
    public static FreightPlan PlanFreight(Settlement origin, Settlement destination, long epoch, long payload) =>
        PlanTransport(origin, destination, epoch, payload, FreightDryGrams, FreightCapacityGrams, FreightFuelCapacityGrams);

    private static FreightPlan PlanTransport(Settlement origin, Settlement destination, long epoch, long payload,
        long dryGrams, long cargoCapacity, long fuelCapacity)
    {
        if (origin.Id == destination.Id || origin.RadiusKm == destination.RadiusKm ||
            payload < 0 || payload > cargoCapacity || epoch < 0)
            throw new ArgumentException("Invalid freight route or payload.");
        const double tau = 2 * Math.PI;
        double Wrap(double a) { double r = a % tau; return r < 0 ? r + tau : r; }
        double r1 = origin.RadiusKm, r2 = destination.RadiusKm;
        double n1 = Math.Sqrt(SolarMu / r1) / r1, n2 = Math.Sqrt(SolarMu / r2) / r2;
        double axis = r1 * 0.5 + r2 * 0.5;
        double flight = Math.PI / (Math.Sqrt(SolarMu / axis) / axis);
        double phase = Wrap(Math.PI - n2 * flight);
        double a1 = Wrap(origin.EpochAngle + n1 * (epoch % (tau / n1)));
        double a2 = Wrap(destination.EpochAngle + n2 * (epoch % (tau / n2)));
        double travel = Wrap(Math.Sign(n2 - n1) * (phase - Wrap(a2 - a1)));
        double wait = Math.Min(travel, tau - travel) < 1e-12 ? 0 : travel / Math.Abs(n2 - n1);
        double dv1 = Math.Sqrt(SolarMu / r1) * (Math.Sqrt(r2 / axis) - 1);
        double dv2 = Math.Sqrt(SolarMu / r2) * (1 - Math.Sqrt(r1 / axis));
        long Burn(long mass, double dv) => checked((long)Math.Ceiling(mass *
            (1 - Math.Exp(-Math.Abs(dv) * 1000 / (9.80665 * FreightIsp)))));
        long fuel = 0, first = 0, second = 0;
        for (int i = 0; i < 128; i++)
        {
            long wet = dryGrams + payload + fuel;
            first = Burn(wet, dv1);
            second = Burn(wet - first, dv2);
            long required = checked(first + second);
            if (required == fuel)
            {
                long departure = checked(epoch + (long)Math.Ceiling(wait));
                return new FreightPlan(departure, checked(departure + (long)Math.Ceiling(flight)), first, second,
                    fuel, Math.Abs(dv1) + Math.Abs(dv2));
            }
            if (required > fuelCapacity || required < fuel)
                throw new InvalidOperationException("Route exceeds freighter fuel capacity.");
            fuel = required;
        }
        throw new InvalidOperationException("Freight fuel calculation did not converge.");
    }

    private static long IncomingFreight(CampaignState c, string portId, Cargo cargo) =>
        (c.Freight ?? Array.Empty<FreightVessel>()).Where(v => v.Trip?.Destination == portId &&
            v.Trip.Cargo == cargo).Sum(v => v.CargoGrams);

    private void ResolveFreightDaily()
    {
        var c = state.Campaign!;
        if (c.Freight == null) return;
        var ports = c.Settlements.ToArray();
        var fleet = c.Freight.ToList();
        var firms = c.Enterprises?.ToArray();
        // One locally constructed vessel per settlement. Construction uses
        // finite stock in addition to protected quarter-target reserves.
        for (int i = 0; i < ports.Length; i++)
        {
            var p = ports[i];
            int fi = firms == null ? -1 : Array.FindIndex(firms, f => f.HomePort == p.Id);
            int total = fleet.Count(v => v.OwnerPort == p.Id);
            int active = fleet.Count(v => v.OwnerPort == p.Id && v.Stage != FreightStage.Retired);
            if (p.Industry is not { Population: > 0 } industry || WorkingPopulation(p) == 0 || (firms == null ? total > 0 : fi < 0 || active >= EnterpriseFleetLimit || total >= 16) ||
                p.Stock.Material - FreightBuildMaterialGrams < industry.TargetStock.Material / 4 ||
                p.Stock.Parts - FreightBuildPartsGrams < industry.TargetStock.Parts / 4 ||
                p.Governance is { ConfidenceEmergency: true } || (industry.ShortageMask & 3) != 0) continue;
            long buildPrice = 0;
            if (firms != null)
            {
                var f = firms[fi];
                buildPrice = checked(FreightPrice(FreightBuildMaterialGrams, p.CreditsPerKg.Material) +
                    FreightPrice(FreightBuildPartsGrams, p.CreditsPerKg.Parts));
                if (f.Credits < buildPrice || !TreasuryCanReceive(c, p, buildPrice) ||
                    (total > 0 && (f.Revenue <= f.Procurement + f.BerthFees ||
                        f.Credits - buildPrice < f.CapitalCredits / 4))) continue;
                firms[fi] = f with { Credits = f.Credits - buildPrice, Construction = f.Construction + buildPrice };
            }
            var vessel = new FreightVessel("freight-" + p.Id + (total == 0 ? "" : "-" + (total + 1)), p.Id, p.Id, state.Second);
            fleet.Add(vessel);
            ports[i] = p with { Credits = p.Credits + buildPrice, Stock = p.Stock with { Material = p.Stock.Material - FreightBuildMaterialGrams,
                Parts = p.Stock.Parts - FreightBuildPartsGrams } };
            Record(HistoryKind.FreighterBuilt, $"{vessel.Id}: built at {p.Id}", new HistorySubjects(FreightId: vessel.Id));
        }
        for (int i = 0; i < fleet.Count; i++)
        {
            var v = fleet[i];
            if (v.Stage == FreightStage.Unloading)
            {
                int di = Array.FindIndex(ports, p => p.Id == v.PortId);
                var dest = ports[di];
                var cargo = v.Trip!.Cargo;
                long room = dest.Industry!.Capacity.Get(cargo) - dest.Stock.Get(cargo);
                long unload = Math.Min(room, v.CargoGrams);
                if (unload > 0)
                {
                    ports[di] = Reprice(dest with { Stock = dest.Stock.Set(cargo, dest.Stock.Get(cargo) + unload) });
                    v = v with { CargoGrams = v.CargoGrams - unload };
                }
                if (v.CargoGrams == 0)
                {
                    Record(HistoryKind.FreightDelivered, $"{v.Id}: {v.Trip.InitialGrams / 1000} kg {cargo} delivered to {v.PortId}", new HistorySubjects(FreightId: v.Id));
                    SettleEnterpriseTrip(firms, v);
                    v = v with { Stage = FreightStage.Docked, Trip = null, CompletedTrips = v.CompletedTrips + 1 };
                }
                fleet[i] = v;
                if (v.Stage != FreightStage.Docked) continue;
            }
            if (firms != null)
            {
                v = ReviewEnterpriseBerth(c with { Freight = fleet.ToArray() }, ports, firms, v);
                fleet[i] = v;
            }
            if (v.Stage != FreightStage.Docked) continue;
            int oi = Array.FindIndex(ports, p => p.Id == v.PortId);
            var origin = ports[oi];
            if (origin.Industry is not { Population: > 0 } source || WorkingPopulation(origin) == 0 || origin.Governance is { ConfidenceEmergency: true }) continue;
            // Stable order, essential cargo first. Respect outstanding player
            // commitments and all other freight already booked for a destination.
            bool booked = false;
            int companyIndex = firms == null ? -1 : Array.FindIndex(firms, f => f.HomePort == v.OwnerPort);
            foreach (var cargo in new[] { Cargo.Water, Cargo.Food, Cargo.Parts, Cargo.Material, Cargo.Precursors, Cargo.Propellant })
            {
                foreach (var dest in ports.OrderBy(p => p.Id, StringComparer.Ordinal).ToArray())
                {
                    if (dest.Id == origin.Id || dest.Industry is not { Population: > 0 } target) continue;
                    if ((c.Relations ?? Array.Empty<DiplomaticRelation>()).Any(r =>
                        RelationStatus(r.Standing) == DiplomaticStatus.Strained &&
                        ((r.FirstPortId == origin.Id && r.SecondPortId == dest.Id) ||
                         (r.SecondPortId == origin.Id && r.FirstPortId == dest.Id)))) continue;
                    if ((c.Contracts ?? Array.Empty<DeliveryContract>()).Any(x => x.Status == ContractStatus.Accepted &&
                        x.PortId == dest.Id && x.Cargo == cargo)) continue;
                    long incoming = fleet.Where(x => x.Trip?.Destination == dest.Id && x.Trip.Cargo == cargo).Sum(x => x.CargoGrams);
                    long effective = dest.Stock.Get(cargo) + incoming;
                    if (effective >= target.TargetStock.Get(cargo) / 2) continue;
                    long surplus = origin.Stock.Get(cargo) - source.TargetStock.Get(cargo);
                    long grams = Math.Min(FreightCapacityGrams, Math.Min(surplus, target.TargetStock.Get(cargo) - effective));
                    grams = grams / 1000 * 1000;
                    if (grams < 100000) continue;
                    FreightPlan plan;
                    try { plan = PlanFreight(origin, dest, state.Second, grams); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException) { continue; }
                    long fuelDebit = plan.FuelGrams + (cargo == Cargo.Propellant ? grams : 0);
                    if (origin.Stock.Propellant - fuelDebit < source.TargetStock.Propellant / 4) continue;
                    long price = FreightPrice(grams, origin.CreditsPerKg.Get(cargo));
                    long cost = 0;
                    long originReceives = price;
                    if (firms != null)
                    {
                        cost = checked(price + FreightPrice(plan.FuelGrams, origin.CreditsPerKg.Propellant) + EnterpriseServiceFee);
                        price = FreightPrice(grams, dest.CreditsPerKg.Get(cargo));
                        var f = firms[companyIndex];
                        decimal pending = fleet.Where(x => x.OwnerPort == v.OwnerPort && x.Trip != null).Sum(x => (decimal)x.Trip!.PaidCredits);
                        if (price <= cost || f.Credits < cost || f.Credits - cost + pending + price > long.MaxValue) continue;
                        originReceives = cost;
                    }
                    // Shipping is prepaid by the destination; source pays fuel
                    // in kind. Do not exceed treasury headroom including escrow.
                    decimal reserved = (c.Contracts ?? Array.Empty<DeliveryContract>()).Where(x =>
                        x.Status == ContractStatus.Accepted && x.PortId == origin.Id).Sum(x => (decimal)x.RewardCredits);
                    if (dest.Credits < price || origin.Credits + reserved + originReceives > long.MaxValue) continue;
                    int di = Array.FindIndex(ports, p => p.Id == dest.Id);
                    var stock = origin.Stock.Set(cargo, origin.Stock.Get(cargo) - grams);
                    stock = stock with { Propellant = stock.Propellant - plan.FuelGrams };
                    ports[oi] = Reprice(origin with { Stock = stock, Credits = origin.Credits + originReceives });
                    ports[di] = dest with { Credits = dest.Credits - price };
                    if (firms != null)
                    {
                        var f = firms[companyIndex];
                        firms[companyIndex] = f with { Credits = f.Credits - cost, Procurement = f.Procurement + cost };
                    }
                    var trip = new FreightTrip(origin.Id, dest.Id, cargo, grams, state.Second,
                        plan.DepartureSecond, plan.ArrivalSecond, plan.DepartureFuelGrams,
                        plan.ArrivalFuelGrams, price, plan.FuelGrams, cost);
                    fleet[i] = v with { Stage = FreightStage.Waiting, Trip = trip, CargoGrams = grams, FuelGrams = plan.FuelGrams };
                    Record(HistoryKind.FreightBooked, $"{v.Id}: {grams / 1000} kg {cargo}, {origin.Id} -> {dest.Id}, prepaid {price} credits" + (firms == null ? "" : $"; company cost {cost}, proceeds held until unloading"), new HistorySubjects(FreightId: v.Id));
                    booked = true;
                    break;
                }
                if (booked) break;
            }
        }
        state = state with { Campaign = c with { Settlements = ports, Freight = fleet.ToArray(), Enterprises = firms } };
    }

    private long NextFreightBoundary(long fallback)
    {
        foreach (var v in state.Campaign?.Freight ?? Array.Empty<FreightVessel>())
        {
            long next = v.Stage == FreightStage.Waiting ? v.Trip!.DepartureSecond :
                v.Stage == FreightStage.InFlight ? v.Trip!.ArrivalSecond : fallback;
            fallback = Math.Min(fallback, next);
        }
        return fallback;
    }

    private void ProcessFreightBoundaries()
    {
        if (state.Campaign is not { Freight: not null } c) return;
        var fleet = c.Freight.ToArray();
        var ports = c.Settlements.ToArray();
        var firms = c.Enterprises?.ToArray();
        bool changed = false;
        for (int i = 0; i < fleet.Length; i++)
        {
            var v = fleet[i];
            if (v.Stage == FreightStage.Waiting && v.Trip!.DepartureSecond == state.Second)
            {
                v = v with { Stage = FreightStage.InFlight, FuelGrams = v.FuelGrams - v.Trip.DepartureFuelGrams };
                Record(HistoryKind.FreightDeparted, v.Id, new HistorySubjects(FreightId: v.Id));
                changed = true;
            }
            if (v.Stage == FreightStage.InFlight && v.Trip!.ArrivalSecond == state.Second)
            {
                var trip = v.Trip;
                v = v with { Stage = FreightStage.Unloading, PortId = trip.Destination,
                    FuelGrams = v.FuelGrams - trip.ArrivalFuelGrams };
                Record(HistoryKind.FreightArrived, $"{v.Id}: {trip.Destination}", new HistorySubjects(FreightId: v.Id));
                int di = Array.FindIndex(ports, p => p.Id == trip.Destination);
                var dest = ports[di];
                long unload = Math.Min(v.CargoGrams, dest.Industry!.Capacity.Get(trip.Cargo) - dest.Stock.Get(trip.Cargo));
                ports[di] = Reprice(dest with { Stock = dest.Stock.Set(trip.Cargo, dest.Stock.Get(trip.Cargo) + unload) });
                v = v with { CargoGrams = v.CargoGrams - unload };
                if (v.CargoGrams == 0)
                {
                    Record(HistoryKind.FreightDelivered, $"{v.Id}: {trip.InitialGrams / 1000} kg {trip.Cargo} delivered to {v.PortId}", new HistorySubjects(FreightId: v.Id));
                    SettleEnterpriseTrip(firms, v);
                    v = v with { Stage = FreightStage.Docked, Trip = null, CompletedTrips = v.CompletedTrips + 1 };
                }
                changed = true;
            }
            fleet[i] = v;
        }
        if (changed) state = state with { Campaign = c with { Settlements = ports, Freight = fleet, Enterprises = firms } };
    }

    private static void ValidateFreight(WorldState s)
    {
        var c = s.Campaign!;
        if (c.Freight == null) return;
        var owners = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in c.Freight)
        {
            if (v == null || !ids.Add(v.Id) || (c.Enterprises == null && (!owners.Add(v.OwnerPort) || v.Id != "freight-" + v.OwnerPort)) ||
                !c.Settlements.Any(p => p.Id == v.OwnerPort && p.Industry != null) ||
                !c.Settlements.Any(p => p.Id == v.PortId && p.Industry != null) ||
                !Enum.IsDefined(v.Stage) || v.BuiltSecond < 0 || v.BuiltSecond > s.Second ||
                v.BuiltSecond % SecondsPerDay != 0 || v.CompletedTrips < 0 ||
                v.CargoGrams < 0 || v.CargoGrams > FreightCapacityGrams || v.FuelGrams < 0 ||
                v.FuelGrams > FreightFuelCapacityGrams)
                throw new InvalidDataException("Invalid freight vessel.");
            if (v.Stage is FreightStage.Docked or FreightStage.Mothballed or FreightStage.Retired)
            {
                if (c.Enterprises == null && v.Stage != FreightStage.Docked) throw new InvalidDataException("Commercial vessel state without enterprise.");
                if (v.Trip != null || v.CargoGrams != 0 || v.FuelGrams != 0)
                    throw new InvalidDataException("Invalid docked freighter.");
                continue;
            }
            var t = v.Trip ?? throw new InvalidDataException("Missing freight trip.");
            var origin = c.Settlements.SingleOrDefault(p => p.Id == t.Origin);
            var dest = c.Settlements.SingleOrDefault(p => p.Id == t.Destination);
            if (origin?.Industry == null || dest?.Industry == null || origin.Id == dest.Id ||
                !Enum.IsDefined(t.Cargo) || t.InitialGrams < 100000 || t.InitialGrams > FreightCapacityGrams ||
                t.InitialGrams % 1000 != 0 || t.BookedSecond < v.BuiltSecond || t.BookedSecond > s.Second ||
                t.BookedSecond % SecondsPerDay != 0 || t.PaidCredits <= 0 || (c.Enterprises == null ? t.CompanyCost != 0 : t.CompanyCost <= 0 || t.CompanyCost >= t.PaidCredits) || v.CargoGrams <= 0 ||
                v.CargoGrams > t.InitialGrams) throw new InvalidDataException("Invalid freight booking.");
            FreightPlan plan;
            try { plan = PlanFreight(origin, dest, t.BookedSecond, t.InitialGrams); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
            { throw new InvalidDataException("Invalid freight orbit.", ex); }
            if (t.DepartureSecond != plan.DepartureSecond || t.ArrivalSecond != plan.ArrivalSecond ||
                t.DepartureFuelGrams != plan.DepartureFuelGrams || t.ArrivalFuelGrams != plan.ArrivalFuelGrams ||
                t.InitialFuelGrams != plan.FuelGrams ||
                (v.Stage == FreightStage.Waiting && (v.PortId != t.Origin || s.Second >= t.DepartureSecond ||
                    v.CargoGrams != t.InitialGrams || v.FuelGrams != plan.FuelGrams)) ||
                (v.Stage == FreightStage.InFlight && (v.PortId != t.Origin || s.Second < t.DepartureSecond ||
                    s.Second >= t.ArrivalSecond || v.CargoGrams != t.InitialGrams || v.FuelGrams != plan.ArrivalFuelGrams)) ||
                (v.Stage == FreightStage.Unloading && (v.PortId != t.Destination || s.Second < t.ArrivalSecond ||
                    v.FuelGrams != 0)))
                throw new InvalidDataException("Freight state disagrees with orbital schedule.");
        }
    }
}
