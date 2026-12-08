using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum Cargo { Food, Water, Propellant, Precursors, Material, Parts }
public sealed record CargoStock(long Food, long Water, long Propellant, long Precursors, long Material, long Parts)
{
    public long Get(Cargo cargo) => cargo switch
    {
        Cargo.Food => Food, Cargo.Water => Water, Cargo.Propellant => Propellant,
        Cargo.Precursors => Precursors, Cargo.Material => Material, Cargo.Parts => Parts,
        _ => throw new ArgumentOutOfRangeException(nameof(cargo))
    };
    public CargoStock Set(Cargo cargo, long quantity) => cargo switch
    {
        Cargo.Food => this with { Food = quantity }, Cargo.Water => this with { Water = quantity },
        Cargo.Propellant => this with { Propellant = quantity }, Cargo.Precursors => this with { Precursors = quantity },
        Cargo.Material => this with { Material = quantity }, Cargo.Parts => this with { Parts = quantity },
        _ => throw new ArgumentOutOfRangeException(nameof(cargo))
    };
}

// Station quantities are whole grams; ship quantities retain fractional gram-seconds.
public sealed record Settlement(string Id, string Name, double RadiusKm, double EpochAngle,
    CargoStock Stock, CargoStock CreditsPerKg, long Credits, SettlementIndustry? Industry = null, SettlementGovernance? Governance = null, SettlementResearch? Research = null, SettlementDemographics? Demographics = null, SettlementWorks? Works = null);
public sealed record CampaignState(string PortId, bool Docked, long Credits, long DryMassGrams,
    long FuelCapacityGrams, long MaximumWetMassGrams, double SpecificImpulseSeconds,
    Settlement[] Settlements, DeliveryContract[]? Contracts = null, DiplomaticRelation[]? Relations = null, TechnologyLicense[]? Licenses = null, FreightVessel[]? Freight = null, FreightEnterprise[]? Enterprises = null, FrontierState? Frontier = null);
public sealed partial class SimulationCore
{
    public const double SolarMu = 132712440018.0;

    private static CampaignState? CloneCampaign(CampaignState? campaign) =>
        campaign == null ? null : campaign with { Settlements = campaign.Settlements.Select(CloneSettlement).ToArray(), Licenses = campaign.Licenses?.ToArray(), Freight = campaign.Freight?.ToArray(), Enterprises = campaign.Enterprises?.ToArray(), Contracts = campaign.Contracts?.ToArray(), Relations = campaign.Relations?.ToArray(), Frontier = CloneFrontier(campaign.Frontier) };

    public void EnableCampaign(string startPort, long credits, long dryMassGrams, long fuelCapacityGrams,
        long maximumWetMassGrams, double specificImpulseSeconds, Settlement[] settlements)
    {
        if (state.Campaign != null || state.Economy == null || state.Voyage != null)
            throw new InvalidOperationException("Start a campaign from a fresh economy with no scheduled voyage.");
        ArgumentNullException.ThrowIfNull(settlements);
        var campaign = new CampaignState(startPort, true, credits, dryMassGrams, fuelCapacityGrams,
            maximumWetMassGrams, specificImpulseSeconds, settlements.Select(CloneSettlement).ToArray());
        var candidate = state with { Campaign = campaign };
        ValidateCampaign(candidate);
        state = candidate;
        Record(HistoryKind.CampaignStarted, startPort);
    }

    public static decimal CampaignWetMass(WorldState s)
    {
        var c = s.Campaign ?? throw new InvalidOperationException("No campaign.");
        var e = s.Economy!;
        return c.DryMassGrams + (decimal)s.FuelGrams +
            ((decimal)s.FoodUnits + s.WaterUnits + e.PrecursorUnits + e.MaterialUnits +
            e.PartsUnits + e.ConstructionUsedUnits) / SecondsPerDay;
    }

    private void ValidateCampaignDeparture(string destination, TransferParameters? transfer)
    {
        if (state.Campaign is not { } c) return;
        if (!c.Docked) throw new InvalidOperationException("Dock at the arrival settlement before plotting another leg.");
        if (destination == c.PortId) throw new InvalidOperationException("Choose another settlement.");
        var origin = c.Settlements.Single(s => s.Id == c.PortId);
        var target = c.Settlements.SingleOrDefault(s => s.Id == destination)
            ?? throw new ArgumentException("Unknown destination.");
        if (transfer == null || transfer.OriginRadiusKm != origin.RadiusKm ||
            transfer.DestinationRadiusKm != target.RadiusKm || transfer.CentralMu != SolarMu ||
            transfer.SpecificImpulseSeconds != c.SpecificImpulseSeconds ||
            transfer.WetMassGrams != (long)Math.Ceiling(CampaignWetMass(state)))
            throw new ArgumentException("Transfer does not match campaign location, propulsion or mass.");
    }

    public void DockAtArrival()
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (c.Docked || state.Stage != VoyageStage.Arrived || state.Voyage == null)
            throw new InvalidOperationException("Complete the transfer before docking.");
        state = state with { Campaign = c with { PortId = state.Voyage.Destination, Docked = true } };
        Record(HistoryKind.SettlementDocked, state.Voyage.Destination);
    }

    // Positive kilograms buy from the docked port; negative kilograms sell.
    // Both inventories and both credit balances update in one validated command.
    public void TradeCargo(Cargo cargo, long kilograms) => ExchangeCargo(cargo, kilograms, null);

    private void ExchangeCargo(Cargo cargo, long kilograms, DeliveryContract? delivery)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        if (!c.Docked) throw new InvalidOperationException("Trade requires docking.");
        if (!Enum.IsDefined(cargo) || kilograms == 0) throw new ArgumentException("Choose a cargo and nonzero quantity.");
        long grams = checked(kilograms * 1000);
        int i = Array.FindIndex(c.Settlements, s => s.Id == c.PortId);
        var port = c.Settlements[i];
        if (delivery == null && kilograms > 0 && (c.Contracts ?? Array.Empty<DeliveryContract>()).Any(x =>
            x.Status == ContractStatus.Accepted && x.PortId == port.Id && x.Cargo == cargo))
            throw new InvalidOperationException("Cannot buy contracted cargo at its delivery port while the contract is active.");
        long unitPrice = MarketUnitPrice(state, port, cargo, kilograms > 0);
        long price = delivery == null ? checked(kilograms * unitPrice) : -delivery.RewardCredits;
        long stock = checked(port.Stock.Get(cargo) - grams);
        long shipCredits = checked(c.Credits - price);
        long stationCredits = delivery == null ? checked(port.Credits + price) : port.Credits;
        if (stock < 0 || shipCredits < 0 || stationCredits < 0)
            throw new InvalidOperationException("Insufficient inventory or credits.");
        var e = state.Economy!;
        long units = checked(grams * SecondsPerDay);
        var candidate = cargo switch
        {
            Cargo.Food => state with { FoodUnits = checked(state.FoodUnits + units) },
            Cargo.Water => state with { WaterUnits = checked(state.WaterUnits + units) },
            Cargo.Propellant => state with { FuelGrams = checked(state.FuelGrams + grams) },
            Cargo.Precursors => state with { Economy = e with { PrecursorUnits = checked(e.PrecursorUnits + units) } },
            Cargo.Material => state with { Economy = e with { MaterialUnits = checked(e.MaterialUnits + units) } },
            Cargo.Parts => state with { Economy = e with { PartsUnits = checked(e.PartsUnits + units) } },
            _ => throw new ArgumentOutOfRangeException(nameof(cargo))
        };
        if (candidate.FoodUnits < 0 || candidate.WaterUnits < 0 || candidate.FuelGrams < 0)
            throw new InvalidOperationException("Insufficient ship cargo.");
        var ports = c.Settlements.ToArray();
        ports[i] = port with { Stock = port.Stock.Set(cargo, stock), Credits = stationCredits };
        var contracts = delivery == null ? c.Contracts : c.Contracts!.Select(x => x.Id == delivery.Id
            ? x with { Status = ContractStatus.Delivered, ResolvedSecond = state.Second } : x).ToArray();
        candidate = candidate with { Campaign = c with { Credits = shipCredits, Settlements = ports, Contracts = contracts } };
        if (delivery != null) candidate = ChangeShipReputation(candidate, port.Id, 10);
        ValidateEconomy(candidate);
        ValidateCampaign(candidate);
        state = candidate;
        RecheckEconomyShortage();
        Record(delivery == null ? HistoryKind.CargoTraded : HistoryKind.ContractDelivered,
            $"{port.Id}: {cargo} {kilograms:+0;-0} kg, credits {(-price):+0;-0;0}" +
            (delivery == null ? "" : $"; contract={delivery.Id}"),
            new HistorySubjects(PortId: port.Id, ContractId: delivery?.Id));
        if (delivery != null && port.Governance is { } prior)
        {
            int updated = state.Campaign!.Settlements[i].Governance!.ShipReputation;
            if (updated != prior.ShipReputation)
                Record(HistoryKind.ShipReputationChanged, $"{port.Id}: {prior.ShipReputation} -> {updated}");
        }
    }

    private static void ValidateCampaign(WorldState s)
    {
        if (s.Campaign is not { } c) return;
        if (s.Economy == null || c.Credits < 0 || c.DryMassGrams <= 0 ||
            c.FuelCapacityGrams <= 0 || c.MaximumWetMassGrams <= c.DryMassGrams ||
            !double.IsFinite(c.SpecificImpulseSeconds) || c.SpecificImpulseSeconds <= 0 ||
            s.FuelGrams > c.FuelCapacityGrams || c.Settlements == null || c.Settlements.Length < 2 ||
            c.Settlements.Length > 32)
            throw new InvalidDataException("Invalid campaign configuration.");
        foreach (var p in c.Settlements)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name) ||
                !double.IsFinite(p.RadiusKm) || p.RadiusKm <= 0 || !double.IsFinite(p.EpochAngle) ||
                p.Stock == null || p.CreditsPerKg == null || p.Credits < 0 ||
                Enum.GetValues<Cargo>().Any(k => p.Stock.Get(k) < 0 || p.CreditsPerKg.Get(k) <= 0))
                throw new InvalidDataException("Invalid settlement.");
            ValidateIndustry(p, s.Second);
            ValidateDemographics(p, s.Second);
            ValidateWorks(p, s.Second);
            ValidateStationResearch(p, s.Second);
        }
        if (c.Settlements.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != c.Settlements.Length ||
            c.Settlements.Select(p => p.RadiusKm).Distinct().Count() != c.Settlements.Length ||
            !c.Settlements.Any(p => p.Id == c.PortId) || CampaignWetMass(s) > c.MaximumWetMassGrams)
            throw new InvalidDataException("Invalid campaign port or cargo mass.");
        ValidateContracts(c, s.Second);
        ValidateGovernance(c, s.Second);
        ValidateTechnologyLicenses(s);
        ValidateFreight(s);
        ValidateEnterprises(s);
        ValidateFrontier(s);
        if (s.Voyage == null)
        {
            if (!c.Docked || s.Stage != VoyageStage.Idle) throw new InvalidDataException("Invalid initial docking state.");
        }
        else
        {
            var target = c.Settlements.SingleOrDefault(p => p.Id == s.Voyage.Destination);
            var transfer = s.Voyage.Transfer;
            if (target == null || transfer == null || transfer.DestinationRadiusKm != target.RadiusKm ||
                transfer.CentralMu != SolarMu || transfer.SpecificImpulseSeconds != c.SpecificImpulseSeconds ||
                !c.Settlements.Any(p => p.RadiusKm == transfer.OriginRadiusKm && p.Id != target.Id))
                throw new InvalidDataException("Invalid campaign transfer.");
            if (c.Docked && (s.Stage != VoyageStage.Arrived || c.PortId != target.Id) ||
                !c.Docked && c.Settlements.Single(p => p.Id == c.PortId).RadiusKm != transfer.OriginRadiusKm)
                throw new InvalidDataException("Campaign docking disagrees with voyage.");
        }
    }
}
