using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public sealed record StationTechnology(Technology Technology, int ResearchDays = 0,
    long? KnownSecond = null, long? InstalledSecond = null, bool Licensed = false);
public sealed record SettlementResearch(int ResearchScale, long DailyMaterialGrams, StationTechnology[] Knowledge);
public sealed record TechnologyLicense(string PortId, Technology Technology, bool ShipPurchases, long Second, long Credits);
public sealed record LicenseOffer(string PortId, Technology Technology, bool ShipPurchases, long Credits);

public sealed partial class SimulationCore
{
    private static Settlement CloneSettlement(Settlement p) => p with {
        Research = p.Research == null ? null : p.Research with { Knowledge = p.Research.Knowledge.ToArray() },
        Demographics = p.Demographics == null ? null : p.Demographics with { Cohorts = p.Demographics.Cohorts.ToArray() },
        Works = p.Works == null ? null : p.Works with { Projects = p.Works.Projects.ToArray() } };

    public void EnableSettlementResearch(string portId, int researchScale, long dailyMaterialGrams)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        int index = Array.FindIndex(c.Settlements, p => p.Id == portId);
        if (index < 0 || c.Settlements[index].Industry == null || c.Settlements[index].Research != null ||
            researchScale < 1 || researchScale > 100 || dailyMaterialGrams < 1 || dailyMaterialGrams > 1000000)
            throw new InvalidOperationException("Select an industrial settlement and valid research budget.");
        var ports = c.Settlements.ToArray();
        ports[index] = ports[index] with { Research = new SettlementResearch(researchScale, dailyMaterialGrams,
            Enum.GetValues<Technology>().Select(t => new StationTechnology(t)).ToArray()) };
        state = state with { Campaign = c with { Settlements = ports } };
        Record(HistoryKind.SettlementResearchEnabled, portId);
    }

    public static bool StationTechnologyOperational(Settlement p, Technology technology) =>
        p.Research?.Knowledge.Any(k => k.Technology == technology && k.InstalledSecond != null) == true &&
        p.Industry != null && p.Industry.Population > 0 && SkilledPopulation(p) > 0;

    private static long StationProduction(Settlement p, Cargo cargo)
    {
        long nominal = DemographicOutput(p, p.Industry!.ProductionPerDay.Get(cargo));
        return cargo == Cargo.Parts && StationTechnologyOperational(p, Technology.PrecisionFabrication)
            ? nominal * 5 / 4 : nominal;
    }

    // Each daily review funds at most one research or installation activity.
    // Civilian reserves take priority. Industrial output is still aggregate.
    private Settlement ResolveStationResearch(Settlement p)
    {
        if (p.Research is not { } r || p.Industry is not { } i || SkilledPopulation(p) == 0 || WorkStaffed(p)) return p;
        if (p.Governance is { ConfidenceEmergency: true } ||
            (i.ShortageMask & ((1 << (int)Cargo.Food) | (1 << (int)Cargo.Water))) != 0) return p;
        var knowledge = r.Knowledge.ToArray();
        long material = p.Stock.Material, parts = p.Stock.Parts;
        for (int n = 0; n < knowledge.Length; n++)
        {
            var k = knowledge[n];
            var spec = ResearchSpecification(k.Technology);
            if (k.KnownSecond != null && k.InstalledSecond == null)
            {
                long materialCost = spec.InstallationGrams * 5;
                long partsCost = spec.InstallationGrams / 4;
                if (material - materialCost < i.TargetStock.Material / 4 ||
                    parts - partsCost < i.TargetStock.Parts / 4) continue;
                knowledge[n] = k with { InstalledSecond = state.Second };
                Record(HistoryKind.SettlementTechnologyInstalled, $"{p.Id}: {k.Technology}",
                    new HistorySubjects(PortId: p.Id, TechnologyId: k.Technology));
                return p with { Stock = p.Stock with { Material = material - materialCost, Parts = parts - partsCost },
                    Research = r with { Knowledge = knowledge } };
            }
        }
        for (int n = 0; n < knowledge.Length; n++)
        {
            var k = knowledge[n];
            var spec = ResearchSpecification(k.Technology);
            if (k.KnownSecond != null || spec.Prerequisite is Technology pre &&
                !knowledge.Any(x => x.Technology == pre && x.KnownSecond != null)) continue;
            if (material - r.DailyMaterialGrams < i.TargetStock.Material / 4) break;
            int days = k.ResearchDays + 1;
            bool discovered = days == spec.RequiredDays * r.ResearchScale;
            knowledge[n] = k with { ResearchDays = days, KnownSecond = discovered ? state.Second : null };
            if (discovered)
                Record(HistoryKind.SettlementTechnologyDiscovered, $"{p.Id}: {k.Technology}",
                    new HistorySubjects(PortId: p.Id, TechnologyId: k.Technology));
            return p with { Stock = p.Stock with { Material = material - r.DailyMaterialGrams },
                Research = r with { Knowledge = knowledge } };
        }
        return p;
    }

    private static bool ShipKnows(WorldState s, Technology t) =>
        s.Research?.Knowledge.Any(k => k.Technology == t && k.DiscoveredSecond != null) == true;
    private static bool StationKnows(Settlement p, Technology t) =>
        p.Research?.Knowledge.Any(k => k.Technology == t && k.KnownSecond != null) == true;

    public LicenseOffer[] TechnologyLicenseOffers()
    {
        var c = state.Campaign;
        if (c == null || !c.Docked || state.Research == null) return Array.Empty<LicenseOffer>();
        var p = c.Settlements.Single(x => x.Id == c.PortId);
        if (p.Research == null || p.Industry?.Population == 0 || p.Governance is { ConfidenceEmergency: true } ||
            p.Governance?.ShipReputation <= -20) return Array.Empty<LicenseOffer>();
        var offers = new System.Collections.Generic.List<LicenseOffer>();
        foreach (var t in Enum.GetValues<Technology>())
        {
            var pre = ResearchSpecification(t).Prerequisite;
            long price = t == Technology.PrecisionFabrication ? 15000 : 30000;
            if (StationKnows(p, t) && !ShipKnows(state, t) && (pre == null || ShipKnows(state, pre.Value)) &&
                c.Credits >= price)
                offers.Add(new LicenseOffer(p.Id, t, true, price));
            long reward = price * 2 / 3;
            if (ShipKnows(state, t) && !StationKnows(p, t) && (pre == null || StationKnows(p, pre.Value)) &&
                p.Credits >= reward && (p.Governance == null || p.Governance.ShipReputation >= 0))
                offers.Add(new LicenseOffer(p.Id, t, false, reward));
        }
        return offers.ToArray();
    }

    public void LicenseTechnology(Technology technology, bool shipPurchases)
    {
        var offer = TechnologyLicenseOffers().SingleOrDefault(o => o.Technology == technology && o.ShipPurchases == shipPurchases)
            ?? throw new InvalidOperationException("No eligible funded local technology license.");
        var c = state.Campaign!;
        var r = state.Research!;
        int index = Array.FindIndex(c.Settlements, p => p.Id == c.PortId);
        var p = c.Settlements[index];
        long delta = shipPurchases ? -offer.Credits : offer.Credits;
        var ports = c.Settlements.ToArray();
        p = p with { Credits = checked(p.Credits - delta) };
        if (shipPurchases)
        {
            bool release = r.ActiveProject == technology;
            r = r with { ActiveProject = release ? null : r.ActiveProject, ResearcherId = release ? null : r.ResearcherId,
                Knowledge = r.Knowledge.Select(k => k.Technology == technology
                    ? k with { DiscoveredSecond = state.Second, LicensedFrom = p.Id } : k).ToArray() };
        }
        else
            p = p with { Research = p.Research! with { Knowledge = p.Research!.Knowledge.Select(k => k.Technology == technology
                ? k with { KnownSecond = state.Second, Licensed = true } : k).ToArray() } };
        ports[index] = p;
        var license = new TechnologyLicense(p.Id, technology, shipPurchases, state.Second, offer.Credits);
        var candidate = state with { Research = r, Campaign = c with {
            Credits = checked(c.Credits + delta), Settlements = ports,
            Licenses = (c.Licenses ?? Array.Empty<TechnologyLicense>()).Append(license).ToArray()
        }};
        ValidateCampaign(candidate);
        ValidateResearch(candidate);
        state = candidate;
        RecheckEconomyShortage();
        Record(HistoryKind.TechnologyLicensed, $"{p.Id}: {technology}; {(shipPurchases ? "ship bought" : "ship sold")} knowledge; {offer.Credits} credits",
            new HistorySubjects(PortId: p.Id, TechnologyId: technology));
    }

    private static void ValidateStationResearch(Settlement p, long second)
    {
        if (p.Research is not { } r) return;
        if (p.Industry == null || r.ResearchScale < 1 || r.ResearchScale > 100 ||
            r.DailyMaterialGrams < 1 || r.DailyMaterialGrams > 1000000 || r.Knowledge == null ||
            !r.Knowledge.Select(k => k?.Technology).SequenceEqual(Enum.GetValues<Technology>().Select(t => (Technology?)t)))
            throw new InvalidDataException("Invalid settlement research archive.");
        foreach (var k in r.Knowledge)
        {
            var spec = ResearchSpecification(k.Technology);
            int required = spec.RequiredDays * r.ResearchScale;
            if (k.ResearchDays < 0 || k.ResearchDays > required || k.ResearchDays > p.Industry.DaysOperated ||
                (k.KnownSecond == null && (k.Licensed || k.ResearchDays == required)) ||
                k.KnownSecond is long known && (known < k.ResearchDays * SecondsPerDay || known > second ||
                    !k.Licensed && (known % SecondsPerDay != 0 || k.ResearchDays != required)) ||
                k.InstalledSecond is long installed && (k.KnownSecond == null || installed <= k.KnownSecond ||
                    installed > second || installed % SecondsPerDay != 0) ||
                (k.ResearchDays > 0 || k.KnownSecond != null) && spec.Prerequisite is Technology pre &&
                    !r.Knowledge.Any(x => x.Technology == pre && x.KnownSecond != null &&
                        (k.KnownSecond == null || x.KnownSecond <= k.KnownSecond)))
                throw new InvalidDataException("Invalid settlement technology record.");
        }
    }

    private static void ValidateTechnologyLicenses(WorldState s)
    {
        var c = s.Campaign!;
        var licenses = c.Licenses ?? Array.Empty<TechnologyLicense>();
        var targets = new System.Collections.Generic.HashSet<(string, Technology)>();
        long previous = -1;
        foreach (var l in licenses)
        {
            if (l == null || !Enum.IsDefined(l.Technology) || l.Second < previous || l.Second > s.Second ||
                l.Second < 0 || l.Credits != (l.Technology == Technology.PrecisionFabrication
                    ? (l.ShipPurchases ? 15000 : 10000) : (l.ShipPurchases ? 30000 : 20000)) ||
                !targets.Add((l.ShipPurchases ? "ship" : "port:" + l.PortId, l.Technology)))
                throw new InvalidDataException("Invalid technology license.");
            var p = c.Settlements.SingleOrDefault(x => x.Id == l.PortId);
            var station = p?.Research?.Knowledge.SingleOrDefault(k => k.Technology == l.Technology);
            var ship = s.Research?.Knowledge.SingleOrDefault(k => k.Technology == l.Technology);
            if (station == null || ship == null || station.KnownSecond == null || ship.DiscoveredSecond == null ||
                (l.ShipPurchases ? station.Licensed || ship.LicensedFrom != l.PortId || ship.DiscoveredSecond != l.Second || station.KnownSecond > l.Second :
                    !station.Licensed || station.KnownSecond != l.Second || ship.DiscoveredSecond > l.Second))
                throw new InvalidDataException("License does not match knowledge provenance.");
            previous = l.Second;
        }
        foreach (var p in c.Settlements)
            foreach (var k in p.Research?.Knowledge ?? Array.Empty<StationTechnology>())
                if (k.Licensed && !licenses.Any(l => !l.ShipPurchases && l.PortId == p.Id && l.Technology == k.Technology))
                    throw new InvalidDataException("Missing station license provenance.");
        foreach (var k in s.Research?.Knowledge ?? Array.Empty<TechnologyRecord>())
            if (k.LicensedFrom != null && !licenses.Any(l => l.ShipPurchases && l.PortId == k.LicensedFrom && l.Technology == k.Technology))
                throw new InvalidDataException("Missing ship license provenance.");
    }
}
