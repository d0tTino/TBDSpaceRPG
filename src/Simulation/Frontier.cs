using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum ColonyStage { Unclaimed, Waiting, InFlight, Founded }
public sealed record FrontierSite(string Id, string Name, double RadiusKm, double EpochAngle);
public sealed record ColonyExpedition(string SponsorPort, long BookedSecond, long DepartureSecond, long ArrivalSecond,
    long DepartureFuelGrams, long ArrivalFuelGrams, int Settlers, CargoStock Supplies, long Credits, PopulationCohort[]? Migrants = null);
public sealed record FrontierState(FrontierSite Site, ColonyStage Stage = ColonyStage.Unclaimed,
    ColonyExpedition? Expedition = null);

public sealed partial class SimulationCore
{
    public const int ColonySettlers = 4;
    public const long ColonyHullGrams = 5000000, ColonyHullPartsGrams = 500000;
    public const long ColonyCapital = 100000, ColonyCompanyCapital = 50000;
    private static CargoStock ColonyStarter => new(240000, 480000, 5000000, 1000000, 2000000, 100000);
    private static Settlement FrontierPort(FrontierSite site) =>
        new(site.Id, site.Name, site.RadiusKm, site.EpochAngle, EmptyCargo,
            new CargoStock(8, 6, 5, 6, 3, 15), 0);

    private static FrontierState? CloneFrontier(FrontierState? f) => f?.Expedition is { Migrants: not null } e ?
        f with { Expedition = e with { Migrants = e.Migrants.ToArray() } } : f;

    public void EnableFrontier()
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (c.Frontier != null || c.Settlements.Length >= 32 || c.Settlements.Any(p => p.Id == "ceres" || p.RadiusKm == 413700000))
            throw new InvalidOperationException("Ceres frontier unavailable.");
        state = state with { Campaign = c with { Frontier = new FrontierState(
            new FrontierSite("ceres", "Ceres orbital outpost", 413700000, Math.PI / 2)) } };
        Record(HistoryKind.FrontierEnabled, "Unsettled Ceres frontier opened for expedition planning.");
    }

    public static CargoStock ExpeditionRemaining(ColonyExpedition e, long second)
    {
        long elapsed = Math.Clamp(second, e.BookedSecond, e.ArrivalSecond) - e.BookedSecond;
        long days = elapsed / SecondsPerDay + (elapsed % SecondsPerDay == 0 ? 0 : 1);
        return e.Supplies with { Food = e.Supplies.Food - days * e.Settlers * 1000L,
            Water = e.Supplies.Water - days * e.Settlers * 2000L };
    }

    public static long ExpeditionFuelRemaining(FrontierState f) => f.Expedition is not { } e ? 0 :
        f.Stage == ColonyStage.Waiting ? e.DepartureFuelGrams + e.ArrivalFuelGrams :
        f.Stage == ColonyStage.InFlight ? e.ArrivalFuelGrams : 0;

    private static ColonyExpedition PlanColony(Settlement sponsor, FrontierSite site, long now)
    {
        var target = FrontierPort(site);
        // Geometry is independent of mass. Provision the entire wait and
        // flight, rounding consumption up to a whole day; retain 60 days
        // of starter stores. Include human mass and all supplies in burns.
        var geometry = PlanTransport(sponsor, target, now, 0, ColonyHullGrams + ColonyHullPartsGrams, 30000000, 30000000);
        long duration = geometry.ArrivalSecond - now;
        long days = duration / SecondsPerDay + (duration % SecondsPerDay == 0 ? 0 : 1);
        var supplies = ColonyStarter with {
            Food = checked(ColonyStarter.Food + days * ColonySettlers * 1000L),
            Water = checked(ColonyStarter.Water + days * ColonySettlers * 2000L) };
        long payload = checked(Commodities.Sum(k => supplies.Get(k)) + ColonySettlers * 80000L);
        var plan = PlanTransport(sponsor, target, now, payload, ColonyHullGrams + ColonyHullPartsGrams, 30000000, 30000000);
        return new ColonyExpedition(sponsor.Id, now, plan.DepartureSecond, plan.ArrivalSecond,
            plan.DepartureFuelGrams, plan.ArrivalFuelGrams, ColonySettlers, supplies, ColonyCapital);
    }

    private void ResolveFrontierDaily()
    {
        var c = state.Campaign!;
        if (c.Frontier is not { Stage: ColonyStage.Unclaimed } f || state.Second / SecondsPerDay % 30 != 0) return;
        if (c.Settlements.Length >= 32) return;
        foreach (var p in c.Settlements.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            if (p.Industry is not { Population: >= 20 } i || p.Credits < ColonyCapital ||
                !StationTechnologyOperational(p, Technology.AdvancedRecycling) ||
                p.Governance is { ConfidenceEmergency: true } || !HealthyReserves(p) || i.ShortageMask != 0) continue;
            ColonyExpedition e;
            try { e = PlanColony(p, f.Site, state.Second); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException) { continue; }
            var migrants = SelectColonists(p);
            if (p.Demographics != null && migrants.Length == 0) continue;
            if (p.Demographics != null) e = e with { Migrants = migrants };
            var stock = p.Stock;
            foreach (var k in Commodities)
                stock = stock.Set(k, stock.Get(k) - e.Supplies.Get(k));
            stock = stock with { Material = stock.Material - ColonyHullGrams,
                Parts = stock.Parts - ColonyHullPartsGrams,
                Propellant = stock.Propellant - e.DepartureFuelGrams - e.ArrivalFuelGrams };
            if (Commodities.Any(k => stock.Get(k) < i.TargetStock.Get(k) / 4)) continue;
            var ports = c.Settlements.ToArray();
            ports[Array.FindIndex(ports, x => x.Id == p.Id)] = Reprice(TransferColonists(p with {
                Stock = stock, Credits = p.Credits - e.Credits, Industry = i with { Population = i.Population - e.Settlers } }, migrants));
            state = state with { Campaign = c with { Settlements = ports,
                Frontier = f with { Stage = ColonyStage.Waiting, Expedition = e } } };
            Record(HistoryKind.ColonyCommissioned, $"{p.Id}: {e.Settlers} settlers and funded habitat expedition to {f.Site.Id}.");
            break;
        }
    }

    private long NextColonyBoundary(long fallback) =>
        state.Campaign?.Frontier is { Expedition: not null } f ? Math.Min(fallback,
            f.Stage == ColonyStage.Waiting ? f.Expedition.DepartureSecond :
            f.Stage == ColonyStage.InFlight ? f.Expedition.ArrivalSecond : fallback) : fallback;

    private void ProcessColonyBoundaries()
    {
        if (state.Campaign is not { Frontier: { Expedition: not null } f } c) return;
        var e = f.Expedition;
        if (f.Stage == ColonyStage.Waiting && state.Second == e.DepartureSecond)
        {
            f = f with { Stage = ColonyStage.InFlight };
            state = state with { Campaign = c = c with { Frontier = f } };
            Record(HistoryKind.ColonyDeparted, $"{f.Site.Id}: departure burn {e.DepartureFuelGrams} g.");
        }
        if (f.Stage != ColonyStage.InFlight || state.Second != e.ArrivalSecond) return;
        // The one-way transport hull becomes habitat infrastructure.
        // No port is created before arrival. Supplies are net of transit consumption.
        var starter = ExpeditionRemaining(e, state.Second);
        var outpost = FrontierPort(f.Site) with { Stock = starter, Credits = e.Credits,
            Industry = new SettlementIndustry(e.Settlers,
                new CargoStock(3500, 7000, 0, 500, 8000, 100),
                EmptyCargo, new CargoStock(2000000, 4000000, 20000000, 5000000, 20000000, 2000000),
                new CargoStock(480000, 960000, 5000000, 1000000, 2000000, 200000),
                FrontierPort(f.Site).CreditsPerKg, EmptyCargo) };
        state = state with { Campaign = c with { Settlements = c.Settlements.Append(Reprice(outpost)).ToArray(),
            Frontier = f with { Stage = ColonyStage.Founded } } };
        EnableSettlementGovernance(outpost.Id, CivicCharter.CooperativeCouncil);
        EnableSettlementResearch(outpost.Id, 20, 500);
        if (e.Migrants != null)
        {
            EnableSettlementDemographics(outpost.Id, 12, e.Migrants);
            if (c.Settlements.Any(p => p.Works != null)) EnableSettlementWorks(outpost.Id);
        }
        c = state.Campaign!;
        if (c.Enterprises != null)
        {
            var ports = c.Settlements.ToArray();
            ports[^1] = ports[^1] with { Credits = ports[^1].Credits - ColonyCompanyCapital };
            state = state with { Campaign = c with { Settlements = ports, Enterprises = c.Enterprises.Append(
                new FreightEnterprise(outpost.Id, state.Second, ColonyCompanyCapital, ColonyCompanyCapital)).ToArray() } };
            Record(HistoryKind.EnterpriseFounded, $"{outpost.Id}: {ColonyCompanyCapital} credits of founding capital.", new HistorySubjects(PortId: outpost.Id));
        }
        Record(HistoryKind.ColonyFounded, $"{f.Site.Id}: {e.Settlers} settlers established orbital habitat.", new HistorySubjects(PortId: outpost.Id));
    }

    private static void ValidateFrontier(WorldState s)
    {
        var c = s.Campaign!;
        if (c.Frontier is not { } f) return;
        if (f.Site == null || f.Site != new FrontierSite("ceres", "Ceres orbital outpost", 413700000, Math.PI / 2) ||
            !Enum.IsDefined(f.Stage)) throw new InvalidDataException("Invalid frontier site.");
        var colony = c.Settlements.SingleOrDefault(p => p.Id == f.Site.Id);
        if ((colony != null) != (f.Stage == ColonyStage.Founded) ||
            (colony == null && c.Settlements.Any(p => p.RadiusKm == f.Site.RadiusKm)) ||
            (f.Expedition == null) != (f.Stage == ColonyStage.Unclaimed))
            throw new InvalidDataException("Frontier stage disagrees with settlement registry.");
        if (f.Expedition is not { } e) return;
        var sponsor = c.Settlements.SingleOrDefault(p => p.Id == e.SponsorPort);
        if (sponsor?.Industry == null || sponsor.Id == f.Site.Id || e.BookedSecond < 0 ||
            e.BookedSecond > s.Second || e.BookedSecond % (30 * SecondsPerDay) != 0)
            throw new InvalidDataException("Invalid colony sponsor.");
        ColonyExpedition expected;
        try { expected = PlanColony(sponsor, f.Site, e.BookedSecond); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
        { throw new InvalidDataException("Invalid colony orbit.", ex); }
        if (expected != (e with { Migrants = null }) ||
            (sponsor.Demographics is { } d && d.EnabledSecond < e.BookedSecond && e.Migrants == null) ||
            (e.Migrants != null && (!ValidCohorts(e.Migrants) || Population(e.Migrants) != e.Settlers ||
                e.Migrants.Any(x => x.Age < 18 || x.Age >= 65) || e.Migrants.Sum(x => x.Skilled) != 1 ||
                sponsor.Demographics == null || sponsor.Demographics.Emigrants != e.Settlers)) || f.Stage == ColonyStage.Waiting && s.Second >= e.DepartureSecond ||
            f.Stage == ColonyStage.InFlight && (s.Second < e.DepartureSecond || s.Second >= e.ArrivalSecond) ||
            f.Stage == ColonyStage.Founded && (s.Second < e.ArrivalSecond || colony!.RadiusKm != f.Site.RadiusKm ||
                colony.EpochAngle != f.Site.EpochAngle || colony.Industry == null ||
                colony.Governance == null || colony.Research == null || (colony.Demographics == null ? colony.Industry.Population != e.Settlers :
                    colony.Demographics.InitialPopulation != e.Settlers || (e.Migrants != null && colony.Demographics.EnabledSecond != e.ArrivalSecond))))
            throw new InvalidDataException("Invalid colony expedition schedule or resources.");
    }
}
