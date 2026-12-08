using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public sealed record SettlementIndustry(int Population, CargoStock ProductionPerDay,
    CargoStock ConsumptionPerDay, CargoStock Capacity, CargoStock TargetStock,
    CargoStock BasePrices, CargoStock UnmetDemand, long DaysOperated = 0,
    int ShortageMask = 0);
public enum ContractStatus { Accepted, Delivered, Expired }
public sealed record DeliveryOffer(string PortId, Cargo Cargo, long Kilograms, long RewardCredits);
public sealed record DeliveryContract(string Id, string PortId, Cargo Cargo, long Kilograms,
    long RewardCredits, long AcceptedSecond, long DeadlineSecond,
    ContractStatus Status = ContractStatus.Accepted, long? ResolvedSecond = null);

public sealed partial class SimulationCore
{
    private const long StationLimit = 1000000000000L;
    private const int ContractDays = 730;
    private static readonly Cargo[] Commodities = Enum.GetValues<Cargo>();
    private static CargoStock EmptyCargo => new(0, 0, 0, 0, 0, 0);

    // Industry is an aggregate external economy: extraction and production
    // enter stock; resident/industrial consumption and overflow leave it.
    public void EnableSettlementIndustry(string portId, int population,
        CargoStock production, CargoStock industrialConsumption, CargoStock capacity,
        CargoStock target)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        int index = Array.FindIndex(c.Settlements, x => x.Id == portId);
        if (index < 0) throw new ArgumentException("Unknown settlement.");
        var p = c.Settlements[index];
        if (p.Industry != null) throw new InvalidOperationException("Industry already enabled.");
        var industry = new SettlementIndustry(population, production, industrialConsumption,
            capacity, target, p.CreditsPerKg, EmptyCargo);
        var next = p with { Industry = industry };
        ValidateIndustry(next, state.Second);
        next = Reprice(next);
        var ports = c.Settlements.ToArray();
        ports[index] = next;
        state = state with { Campaign = c with { Settlements = ports } };
        Record(HistoryKind.SettlementIndustryEnabled, portId);
    }

    private static long DailyDemand(Settlement p, Cargo cargo)
    {
        var i = p.Industry!;
        if (i.Population == 0) return 0;
        long resident = cargo switch
        {
            Cargo.Food => i.Population * 1000L,
            Cargo.Water => i.Population * 2000L,
            _ => 0L
        };
        if (p.Governance?.Policy == CivicPolicy.EmergencyConservation) resident = resident * 4 / 5;
        if (cargo == Cargo.Water && StationTechnologyOperational(p, Technology.AdvancedRecycling)) resident = resident * 97 / 100;
        return checked(i.ConsumptionPerDay.Get(cargo) + resident);
    }

    private static Settlement Reprice(Settlement p)
    {
        var i = p.Industry!;
        var prices = i.BasePrices;
        foreach (var cargo in Commodities)
        {
            long stock = p.Stock.Get(cargo), target = i.TargetStock.Get(cargo);
            long basis = i.BasePrices.Get(cargo);
            long price = stock < target / 2 ? basis * 2 :
                stock >= target * 2 ? Math.Max(1, basis / 2) : basis;
            prices = prices.Set(cargo, price);
        }
        return p with { CreditsPerKg = prices };
    }

    private void ResolveSettlements()
    {
        var c = state.Campaign!;
        var ports = c.Settlements.ToArray();
        for (int index = 0; index < ports.Length; index++)
        {
            var p = ports[index];
            if (p.Industry is not { } i) continue;
            var stock = p.Stock;
            var unmet = i.UnmetDemand;
            int mask = 0;
            foreach (var cargo in Commodities)
            {
                // Production can satisfy same-day demand even if storage is full.
                long available = checked(stock.Get(cargo) + StationProduction(p, cargo));
                long demand = DailyDemand(p, cargo);
                long consumed = Math.Min(available, demand);
                long missing = demand - consumed;
                stock = stock.Set(cargo, Math.Min(i.Capacity.Get(cargo), available - consumed));
                unmet = unmet.Set(cargo, checked(unmet.Get(cargo) + missing));
                int bit = 1 << (int)cargo;
                if (missing > 0) mask |= bit;
                if (missing > 0 && (i.ShortageMask & bit) == 0)
                    Record(HistoryKind.SettlementShortage, $"{p.Id}: {cargo}", new HistorySubjects(PortId: p.Id));
                else if (missing == 0 && (i.ShortageMask & bit) != 0)
                    Record(HistoryKind.SettlementRecovery, $"{p.Id}: {cargo}", new HistorySubjects(PortId: p.Id));
            }
            ports[index] = Reprice(PlanPublicWork(ResolveDemographics(AdvancePublicWork(ResolveStationResearch(p with { Stock = stock, Industry = i with
            {
                UnmetDemand = unmet, ShortageMask = mask, DaysOperated = checked(i.DaysOperated + 1)
            }})))));
        }
        var contracts = c.Contracts?.ToArray();
        if (contracts != null)
            for (int index = 0; index < contracts.Length; index++)
            {
                var contract = contracts[index];
                if (contract.Status != ContractStatus.Accepted || contract.DeadlineSecond > state.Second) continue;
                int port = Array.FindIndex(ports, p => p.Id == contract.PortId);
                ports[port] = ports[port] with { Credits = checked(ports[port].Credits + contract.RewardCredits) };
                int? reputation = ports[port].Governance?.ShipReputation;
                ports[port] = AdjustReputation(ports[port], -8);
                contracts[index] = contract with { Status = ContractStatus.Expired, ResolvedSecond = state.Second };
                Record(HistoryKind.ContractExpired, contract.Id, new HistorySubjects(PortId: contract.PortId, ContractId: contract.Id));
                if (reputation.HasValue && ports[port].Governance!.ShipReputation != reputation.Value)
                    Record(HistoryKind.ShipReputationChanged, $"{contract.PortId}: {reputation} -> {ports[port].Governance!.ShipReputation}");
            }
        state = state with { Campaign = c with { Settlements = ports, Contracts = contracts } };
        ResolveGovernance();
    }

    public DeliveryOffer[] DeliveryOffers()
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (!c.Docked) return Array.Empty<DeliveryOffer>();
        var offers = new List<DeliveryOffer>();
        foreach (var p in c.Settlements.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            if (p.Id == c.PortId || p.Industry is not { Population: > 0 } i) continue;
            foreach (var cargo in Commodities)
            {
                if ((c.Contracts ?? Array.Empty<DeliveryContract>()).Any(x =>
                    x.Status == ContractStatus.Accepted && x.PortId == p.Id && x.Cargo == cargo)) continue;
                long stock = p.Stock.Get(cargo) + IncomingFreight(c, p.Id, cargo), target = i.TargetStock.Get(cargo);
                if (stock >= target / 2) continue;
                var design = state.Economy!.Design;
                long ratedCapacity = cargo switch
                {
                    Cargo.Food => design.FoodCapacityGrams,
                    Cargo.Water => design.WaterCapacityGrams,
                    Cargo.Propellant => c.FuelCapacityGrams,
                    Cargo.Parts => design.PartsCapacityGrams,
                    _ => c.MaximumWetMassGrams - c.DryMassGrams
                };
                long maximumCargo = Math.Min(ratedCapacity, c.MaximumWetMassGrams - c.DryMassGrams);
                long kg = Math.Min(1000, Math.Min(maximumCargo,
                    Math.Min(target - stock, i.Capacity.Get(cargo) - stock)) / 1000);
                if (kg <= 0) continue;
                long unit = p.CreditsPerKg.Get(cargo);
                long reward = checked(kg * (unit + Math.Max(1, unit / 4)));
                if (reward <= p.Credits) offers.Add(new DeliveryOffer(p.Id, cargo, kg, reward));
            }
        }
        return offers.ToArray();
    }

    public string AcceptDelivery(string portId, Cargo cargo)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        var existing = c.Contracts ?? Array.Empty<DeliveryContract>();
        if (existing.Count(x => x.Status == ContractStatus.Accepted) >= 8)
            throw new InvalidOperationException("Active contract limit reached.");
        var offer = DeliveryOffers().SingleOrDefault(o => o.PortId == portId && o.Cargo == cargo)
            ?? throw new InvalidOperationException("Delivery offer is unavailable.");
        var ports = c.Settlements.ToArray();
        int index = Array.FindIndex(ports, p => p.Id == portId);
        long deadline = checked((state.Second / SecondsPerDay + ContractDays) * SecondsPerDay);
        string id = "delivery-" + (history.Count + 1L);
        var contract = new DeliveryContract(id, portId, cargo, offer.Kilograms,
            offer.RewardCredits, state.Second, deadline);
        ports[index] = ports[index] with { Credits = ports[index].Credits - offer.RewardCredits };
        state = state with { Campaign = c with { Settlements = ports, Contracts = existing.Append(contract).ToArray() } };
        Record(HistoryKind.ContractAccepted, $"{id}: {cargo} {offer.Kilograms} kg to {portId}; reward={offer.RewardCredits}", new HistorySubjects(PortId: portId, ContractId: id));
        return id;
    }

    public void DeliverContract(string id)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        var contract = (c.Contracts ?? Array.Empty<DeliveryContract>()).SingleOrDefault(x => x.Id == id);
        if (contract == null || contract.Status != ContractStatus.Accepted || state.Second >= contract.DeadlineSecond ||
            !c.Docked || c.PortId != contract.PortId)
            throw new InvalidOperationException("Deliver an active contract at its requesting settlement before the deadline.");
        ExchangeCargo(contract.Cargo, -contract.Kilograms, contract);
    }

    private static void ValidateIndustry(Settlement p, long second)
    {
        if (p.Industry is not { } i) return;
        if (i.Population < (p.Demographics == null ? 1 : 0) || i.Population > 1000000 ||
            i.ProductionPerDay == null || i.ConsumptionPerDay == null || i.Capacity == null ||
            i.TargetStock == null || i.BasePrices == null || i.UnmetDemand == null ||
            i.DaysOperated < 0 || i.DaysOperated > second / SecondsPerDay ||
            i.ShortageMask < 0 || i.ShortageMask >= 1 << Commodities.Length)
            throw new InvalidDataException("Invalid settlement industry.");
        foreach (var k in Commodities)
            if (i.ProductionPerDay.Get(k) < 0 || i.ProductionPerDay.Get(k) > StationLimit ||
                i.ConsumptionPerDay.Get(k) < 0 || i.ConsumptionPerDay.Get(k) > StationLimit ||
                i.Capacity.Get(k) <= 0 || i.Capacity.Get(k) > StationLimit ||
                i.TargetStock.Get(k) <= 0 || i.TargetStock.Get(k) > i.Capacity.Get(k) ||
                i.BasePrices.Get(k) <= 0 || i.BasePrices.Get(k) > 1000000 ||
                i.UnmetDemand.Get(k) < 0 || p.Stock.Get(k) > i.Capacity.Get(k))
                throw new InvalidDataException("Invalid settlement commodity ledger.");
    }

    private static void ValidateContracts(CampaignState c, long second)
    {
        if (c.Contracts == null) return;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<(string, Cargo)>();
        foreach (var x in c.Contracts)
        {
            if (x == null || string.IsNullOrWhiteSpace(x.Id) || !ids.Add(x.Id) ||
                !c.Settlements.Any(p => p.Id == x.PortId && p.Industry != null) ||
                !Enum.IsDefined(x.Cargo) || !Enum.IsDefined(x.Status) ||
                x.Kilograms <= 0 || x.Kilograms > 1000 || x.RewardCredits <= 0 ||
                x.AcceptedSecond < 0 || x.AcceptedSecond > second ||
                x.DeadlineSecond <= x.AcceptedSecond || x.DeadlineSecond % SecondsPerDay != 0 ||
                (x.Status == ContractStatus.Accepted && (x.ResolvedSecond != null || x.DeadlineSecond <= second ||
                    !active.Add((x.PortId, x.Cargo)))) ||
                (x.Status != ContractStatus.Accepted && (x.ResolvedSecond == null ||
                    x.ResolvedSecond < x.AcceptedSecond || x.ResolvedSecond > second)) ||
                (x.Status == ContractStatus.Delivered && x.ResolvedSecond >= x.DeadlineSecond) ||
                (x.Status == ContractStatus.Expired && x.ResolvedSecond != x.DeadlineSecond))
                throw new InvalidDataException("Invalid delivery contract.");
        }
        if (active.Count > 8) throw new InvalidDataException("Too many active contracts.");
        foreach (var port in c.Settlements)
            if (port.Credits + c.Contracts.Where(x => x.Status == ContractStatus.Accepted && x.PortId == port.Id)
                .Sum(x => (decimal)x.RewardCredits) > long.MaxValue)
                throw new InvalidDataException("Station treasury plus escrow exceeds supported range.");
    }
}
