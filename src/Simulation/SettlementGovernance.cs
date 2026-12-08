using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum CivicCharter { CooperativeCouncil, IndustrialDirectorate }
public enum CivicPolicy { Normal, EmergencyConservation }
public sealed record SettlementGovernance(CivicCharter Charter, CivicPolicy Policy = CivicPolicy.Normal,
    int Confidence = 75, int ShipReputation = 0, int ObservedDays = 0, int PressureDays = 0,
    bool ConfidenceEmergency = false);
public sealed record DiplomaticRelation(string FirstPortId, string SecondPortId, int Standing = 0);
public enum DiplomaticStatus { Strained, Neutral, Cooperative }

public sealed partial class SimulationCore
{
    public static DiplomaticStatus RelationStatus(int standing) => standing <= -25
        ? DiplomaticStatus.Strained : standing >= 25 ? DiplomaticStatus.Cooperative : DiplomaticStatus.Neutral;

    public void EnableSettlementGovernance(string portId, CivicCharter charter)
    {
        if (!Enum.IsDefined(charter)) throw new ArgumentOutOfRangeException(nameof(charter));
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        int index = Array.FindIndex(c.Settlements, p => p.Id == portId);
        if (index < 0 || c.Settlements[index].Industry == null || c.Settlements[index].Governance != null)
            throw new InvalidOperationException("Select a settlement with industry but no governance.");
        var ports = c.Settlements.ToArray();
        ports[index] = ports[index] with { Governance = new SettlementGovernance(charter) };
        var relations = (c.Relations ?? Array.Empty<DiplomaticRelation>()).ToList();
        foreach (var p in ports.Where(p => p.Id != portId && p.Governance != null))
        {
            string first = portId, second = p.Id;
            if (string.CompareOrdinal(first, second) > 0) (first, second) = (second, first);
            relations.Add(new DiplomaticRelation(first, second));
        }
        var next = c with { Settlements = ports, Relations = relations.OrderBy(x => x.FirstPortId, StringComparer.Ordinal)
            .ThenBy(x => x.SecondPortId, StringComparer.Ordinal).ToArray() };
        ValidateGovernance(next, state.Second);
        state = state with { Campaign = next };
        Record(HistoryKind.GovernanceEnabled, $"{portId}: {charter}");
    }

    private static bool EssentialPressure(Settlement p)
    {
        var i = p.Industry!;
        int essentialMask = (1 << (int)Cargo.Food) | (1 << (int)Cargo.Water);
        return (i.ShortageMask & essentialMask) != 0 ||
            p.Stock.Food < i.TargetStock.Food / 2 || p.Stock.Water < i.TargetStock.Water / 2;
    }

    private static bool HealthyReserves(Settlement p) =>
        p.Stock.Food >= p.Industry!.TargetStock.Food * 3 / 4 &&
        p.Stock.Water >= p.Industry.TargetStock.Water * 3 / 4 &&
        !EssentialPressure(p);

    private void ResolveGovernance()
    {
        var c = state.Campaign!;
        if (c.Relations == null && !c.Settlements.Any(p => p.Governance != null)) return;
        bool review = state.Second / SecondsPerDay % 30 == 0;
        var ports = c.Settlements.ToArray();
        for (int index = 0; index < ports.Length; index++)
        {
            var p = ports[index];
            if (p.Governance is not { } g || p.Industry?.Population == 0) continue;
            int days = g.ObservedDays + 1;
            int pressure = g.PressureDays + (EssentialPressure(p) ? 1 : 0);
            if (!review)
            {
                ports[index] = p with { Governance = g with { ObservedDays = days, PressureDays = pressure } };
                continue;
            }
            // The council adopts conservation earlier; the directorate tolerates
            // more scarcity but loses more confidence when it persists.
            int threshold = g.Charter == CivicCharter.CooperativeCouncil ? 50 : 75;
            bool sustained = pressure * 100 >= days * threshold;
            var policy = g.Policy;
            if (sustained) policy = CivicPolicy.EmergencyConservation;
            else if (HealthyReserves(p) && pressure == 0) policy = CivicPolicy.Normal;
            int delta = sustained ? (g.Charter == CivicCharter.CooperativeCouncil ? -6 : -9) :
                pressure == 0 ? 4 : -2;
            if (g.Policy == CivicPolicy.EmergencyConservation) delta -= 1;
            int confidence = Math.Clamp(g.Confidence + delta, 0, 100);
            bool emergency = g.ConfidenceEmergency ? confidence < 60 : confidence <= 35;
            if (policy != g.Policy)
                Record(HistoryKind.SettlementPolicyChanged, $"{p.Id}: {g.Policy} -> {policy}", new HistorySubjects(PortId: p.Id));
            if (emergency != g.ConfidenceEmergency)
                Record(emergency ? HistoryKind.ConfidenceCrisis : HistoryKind.ConfidenceRecovered,
                    $"{p.Id}: confidence {confidence}", new HistorySubjects(PortId: p.Id));
            ports[index] = p with { Governance = g with { Policy = policy, Confidence = confidence,
                ConfidenceEmergency = emergency, ObservedDays = 0, PressureDays = 0 } };
        }
        var relations = c.Relations?.ToArray();
        if (review && relations != null)
            for (int index = 0; index < relations.Length; index++)
            {
                var r = relations[index];
                var a = ports.Single(p => p.Id == r.FirstPortId);
                var b = ports.Single(p => p.Id == r.SecondPortId);
                if (a.Industry!.Population == 0 || b.Industry!.Population == 0) continue;
                bool aPressure = EssentialPressure(a), bPressure = EssentialPressure(b);
                int delta = !aPressure && !bPressure ? 2 : aPressure != bPressure ? -3 : -1;
                int standing = Math.Clamp(r.Standing + delta, -100, 100);
                if (RelationStatus(standing) != RelationStatus(r.Standing))
                    Record(HistoryKind.DiplomaticRelationsChanged,
                        $"{a.Id}/{b.Id}: {RelationStatus(r.Standing)} -> {RelationStatus(standing)}");
                relations[index] = r with { Standing = standing };
            }
        state = state with { Campaign = c with { Settlements = ports, Relations = relations } };
    }

    private static Settlement AdjustReputation(Settlement p, int delta) =>
        p.Governance == null ? p : p with { Governance = p.Governance with
        {
            ShipReputation = Math.Clamp(p.Governance.ShipReputation + delta, -100, 100)
        } };

    private static WorldState ChangeShipReputation(WorldState s, string portId, int delta)
    {
        var c = s.Campaign!;
        return s with { Campaign = c with { Settlements = c.Settlements.Select(p =>
            p.Id == portId ? AdjustReputation(p, delta) : p).ToArray() } };
    }

    private static long MarketUnitPrice(WorldState s, Settlement port, Cargo cargo, bool buying)
    {
        long basis = port.CreditsPerKg.Get(cargo);
        if (!buying) return port.Industry == null ? basis : Math.Max(1, basis - basis / 5);
        if (port.Governance == null) return basis;
        int modifier = port.Governance.ShipReputation >= 20 ? -10 :
            port.Governance.ShipReputation <= -20 ? 10 : 0;
        var c = s.Campaign!;
        // A vessel arriving from a strained partner pays a port surcharge.
        // This uses the last completed leg, not a claim about cargo provenance.
        var origin = s.Voyage?.Transfer == null ? null :
            c.Settlements.FirstOrDefault(p => p.RadiusKm == s.Voyage.Transfer.OriginRadiusKm);
        if (origin != null && origin.Id != port.Id && (c.Relations ?? Array.Empty<DiplomaticRelation>()).Any(r =>
            RelationStatus(r.Standing) == DiplomaticStatus.Strained &&
            (r.FirstPortId == origin.Id && r.SecondPortId == port.Id ||
                r.SecondPortId == origin.Id && r.FirstPortId == port.Id)))
            modifier += 10;
        // Keep purchase prices at least equal to sale prices.
        return Math.Max(MarketUnitPrice(s, port, cargo, false),
            checked((long)Math.Ceiling(basis * (100m + modifier) / 100m)));
    }

    public long QuoteMarket(Cargo cargo, bool buying)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (!c.Docked) throw new InvalidOperationException("Trade requires docking.");
        return MarketUnitPrice(state, c.Settlements.Single(p => p.Id == c.PortId), cargo, buying);
    }

    private static void ValidateGovernance(CampaignState c, long second)
    {
        foreach (var p in c.Settlements)
            if (p.Governance is { } g && (p.Industry == null || !Enum.IsDefined(g.Charter) ||
                !Enum.IsDefined(g.Policy) || g.Confidence < 0 || g.Confidence > 100 ||
                g.ShipReputation < -100 || g.ShipReputation > 100 ||
                g.ObservedDays < 0 || g.ObservedDays > (p.Industry.Population == 0 ? 30 : second / SecondsPerDay % 30) ||
                g.PressureDays < 0 || g.PressureDays > g.ObservedDays ||
                (g.ConfidenceEmergency && g.Confidence >= 60) ||
                (!g.ConfidenceEmergency && g.Confidence <= 35)))
                throw new InvalidDataException("Invalid settlement governance.");
        var relations = c.Relations ?? Array.Empty<DiplomaticRelation>();
        var pairs = new HashSet<(string, string)>();
        foreach (var r in relations)
            if (r == null || string.CompareOrdinal(r.FirstPortId, r.SecondPortId) >= 0 ||
                !c.Settlements.Any(p => p.Id == r.FirstPortId && p.Governance != null) ||
                !c.Settlements.Any(p => p.Id == r.SecondPortId && p.Governance != null) ||
                r.Standing < -100 || r.Standing > 100 || !pairs.Add((r.FirstPortId, r.SecondPortId)))
                throw new InvalidDataException("Invalid diplomatic relation.");
        int governed = c.Settlements.Count(p => p.Governance != null);
        if (pairs.Count != governed * (governed - 1) / 2)
            throw new InvalidDataException("Missing diplomatic relations.");
    }
}
