using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public sealed record FreightEnterprise(string HomePort, long FoundedSecond, long CapitalCredits,
    long Credits, decimal Revenue = 0, decimal Procurement = 0, decimal Construction = 0,
    decimal BerthFees = 0, decimal LiquidationProceeds = 0);

public sealed partial class SimulationCore
{
    public const long EnterpriseBerthFee = 100;
    public const long EnterpriseServiceFee = 100;
    public const int EnterpriseFleetLimit = 2;

    // Public capitalization is an explicit one-time treasury transfer.
    // Existing public fleets are not silently privatized.
    public void EnableEnterprises(long capitalPerPort = 100000)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (capitalPerPort <= 0 || c.Freight == null || c.Freight.Length != 0 || c.Enterprises != null)
            throw new InvalidOperationException("Enterprise founding requires a fresh enabled freight network and positive capital.");
        var ports = c.Settlements.ToArray();
        var companies = new System.Collections.Generic.List<FreightEnterprise>();
        for (int i = 0; i < ports.Length; i++)
        {
            var p = ports[i];
            if (p.Industry == null || p.Credits < capitalPerPort) continue;
            ports[i] = p with { Credits = p.Credits - capitalPerPort };
            companies.Add(new FreightEnterprise(p.Id, state.Second, capitalPerPort, capitalPerPort));
            Record(HistoryKind.EnterpriseFounded, $"{p.Id}: {capitalPerPort} credits of founding capital.", new HistorySubjects(PortId: p.Id));
        }
        state = state with { Campaign = c with { Settlements = ports, Enterprises = companies.ToArray() } };
    }

    private static long FreightPrice(long grams, long unitPrice) =>
        checked((long)Math.Ceiling(grams * (decimal)unitPrice / 1000m));

    private static decimal ContractEscrow(CampaignState c, string port) =>
        (c.Contracts ?? Array.Empty<DeliveryContract>()).Where(x =>
            x.PortId == port && x.Status == ContractStatus.Accepted).Sum(x => (decimal)x.RewardCredits);

    private static bool TreasuryCanReceive(CampaignState c, Settlement p, long credits) =>
        p.Credits + ContractEscrow(c, p.Id) + credits <= long.MaxValue;

    // All booked commercial shipment proceeds are held outside both
    // treasuries until full unloading. A company cannot reinvest escrow.
    private static void SettleEnterpriseTrip(FreightEnterprise[]? firms, FreightVessel v)
    {
        if (firms == null) return;
        int i = Array.FindIndex(firms, f => f.HomePort == v.OwnerPort);
        var f = firms[i];
        long payment = v.Trip!.PaidCredits;
        firms[i] = f with { Credits = checked(f.Credits + payment), Revenue = f.Revenue + payment };
    }

    // At 30-day review a docked commercial vessel owes its host a berth fee.
    // If unable to pay, liquidate into local salvage only if the host can
    // purchase and store it. Otherwise retain a mothballed, non-dispatchable hull.
    private FreightVessel ReviewEnterpriseBerth(CampaignState c, Settlement[] ports,
        FreightEnterprise[] firms, FreightVessel v)
    {
        if (state.Second / SecondsPerDay % 30 != 0 || v.Stage is not (FreightStage.Docked or FreightStage.Mothballed))
            return v;
        int fi = Array.FindIndex(firms, f => f.HomePort == v.OwnerPort);
        int pi = Array.FindIndex(ports, p => p.Id == v.PortId);
        var f = firms[fi];
        var p = ports[pi];
        if (f.Credits >= EnterpriseBerthFee && TreasuryCanReceive(c, p, EnterpriseBerthFee))
        {
            firms[fi] = f with { Credits = f.Credits - EnterpriseBerthFee, BerthFees = f.BerthFees + EnterpriseBerthFee };
            ports[pi] = p with { Credits = p.Credits + EnterpriseBerthFee };
            return v with { Stage = FreightStage.Docked };
        }
        if (f.Credits >= EnterpriseBerthFee) return v;
        const long material = FreightBuildMaterialGrams / 2;
        const long parts = FreightBuildPartsGrams / 2;
        var capacity = p.Industry!.Capacity;
        long salvage = FreightPrice(material, p.CreditsPerKg.Material) / 2 +
            FreightPrice(parts, p.CreditsPerKg.Parts) / 2;
        decimal pending = (c.Freight ?? Array.Empty<FreightVessel>()).Where(x => x.OwnerPort == f.HomePort && x.Trip != null)
            .Sum(x => (decimal)x.Trip!.PaidCredits);
        if (p.Credits >= salvage && f.Credits + pending + salvage <= long.MaxValue &&
            p.Stock.Material <= capacity.Material - material && p.Stock.Parts <= capacity.Parts - parts)
        {
            firms[fi] = f with { Credits = f.Credits + salvage, LiquidationProceeds = f.LiquidationProceeds + salvage };
            ports[pi] = Reprice(p with { Credits = p.Credits - salvage, Stock = p.Stock with {
                Material = p.Stock.Material + material, Parts = p.Stock.Parts + parts } });
            Record(HistoryKind.FreighterLiquidated, $"{v.Id}: sold for {salvage} credits and dismantled at {p.Id}.",
                new HistorySubjects(FreightId: v.Id));
            return v with { Stage = FreightStage.Retired };
        }
        if (v.Stage != FreightStage.Mothballed)
            Record(HistoryKind.FreighterMothballed, $"{v.Id}: berth fee unfunded; no feasible salvage sale.",
                new HistorySubjects(FreightId: v.Id));
        return v with { Stage = FreightStage.Mothballed };
    }

    private static void ValidateEnterprises(WorldState s)
    {
        var c = s.Campaign!;
        if (c.Enterprises == null) return;
        if (c.Freight == null) throw new InvalidDataException("Enterprises require a freight network.");
        var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var f in c.Enterprises)
        {
            if (f == null || !seen.Add(f.HomePort) || !c.Settlements.Any(p => p.Id == f.HomePort && p.Industry != null) ||
                f.FoundedSecond < 0 || f.FoundedSecond > s.Second || f.CapitalCredits <= 0 || f.Credits < 0 ||
                f.Revenue < 0 || f.Procurement < 0 || f.Construction < 0 || f.BerthFees < 0 || f.LiquidationProceeds < 0 ||
                f.Credits != f.CapitalCredits + f.Revenue + f.LiquidationProceeds - f.Procurement - f.Construction - f.BerthFees ||
                c.Freight.Count(v => v.OwnerPort == f.HomePort && v.Stage != FreightStage.Retired) > EnterpriseFleetLimit ||
                f.Credits + c.Freight.Where(v => v.OwnerPort == f.HomePort && v.Trip != null)
                    .Sum(v => (decimal)v.Trip!.PaidCredits) > long.MaxValue)
                throw new InvalidDataException("Invalid enterprise capital or cash ledger.");
        }
        if (c.Freight.Any(v => !seen.Contains(v.OwnerPort)))
            throw new InvalidDataException("Freighter has no commercial owner.");
    }
}
