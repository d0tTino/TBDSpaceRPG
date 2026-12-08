using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpaceRpg.Simulation;

public enum DirectorActionKind { ReducedRations, WaterFirst, FoodFirst, DelegateMaintenance, AcceptDelivery, DeliverContract, GrantCrewRest, RestoreNormalRations, AcceptAssociationPetition, DeclineAssociationPetition, BuyTechnologyLicense, SellTechnologyLicense }
public sealed record DirectorFact(string Id, string Text);
public sealed record DirectorChoice(string Id, string Label, DirectorActionKind Kind, string? Target = null, Cargo? Cargo = null,
    string? Preview = null);
public sealed record DirectorEncounter(string Id, int Priority, string Title, string Summary, string[] EvidenceIds, DirectorChoice[] Choices, string[]? RelatedArcIds = null);
public sealed record DirectorArcReference(string Id, NarrativeArcKind Kind, NarrativeArcStatus Status, string Title, string Summary);
public sealed record DirectorBrief(string Revision, long Second, DirectorFact[] Facts, DirectorEncounter[] Encounters, DirectorArcReference[]? ArcReferences = null);
public sealed record DirectorPresentation(string Revision, string[] RankedIds);

public sealed partial class SimulationCore
{
    private static string DirectorRevision(WorldState snapshot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot))));

    // Read-only, deterministic, no network dependency and no invented events.
    public DirectorBrief GetDirectorBrief()
    {
        var s = Snapshot();
        var facts = new List<DirectorFact>();
        var encounters = new List<DirectorEncounter>();
        var forecast = Forecast();
        string Fact(string id, string value)
        {
            facts.Add(new DirectorFact(id, value));
            return id;
        }
        void Add(string id, int priority, string title, string summary, IEnumerable<string> evidence,
            params DirectorChoice[] choices)
        {
            // Choices are capabilities, not arbitrary generated commands. Dry-run
            // against a fresh snapshot to avoid advertising presently invalid ones.
            var valid = new List<DirectorChoice>();
            foreach (var choice in choices)
            {
                try
                {
                    var trial = Restore(s);
                    trial.ApplyDirectorChoice(choice);
                    var after = trial.Snapshot();
                    var projected = trial.Forecast();
                    var effects = new List<string>();
                    if (s.Campaign != null && after.Campaign!.Credits != s.Campaign.Credits)
                        effects.Add(FormattableString.Invariant($"Ship credits {s.Campaign.Credits} -> {after.Campaign.Credits}."));
                    if (s.FoodUnits != after.FoodUnits)
                        effects.Add(FormattableString.Invariant($"Food {s.FoodGrams / 1000m:F2} -> {after.FoodGrams / 1000m:F2} kg."));
                    if (s.WaterUnits != after.WaterUnits)
                        effects.Add(FormattableString.Invariant($"Water {s.WaterGrams / 1000m:F2} -> {after.WaterGrams / 1000m:F2} kg."));
                    string RunwayText(long seconds) => seconds == long.MaxValue ? "no modeled limit" :
                        FormattableString.Invariant($"{seconds / 86400.0:F1} days");
                    if (forecast.SecondsUntilShortage != projected.SecondsUntilShortage)
                        effects.Add($"Current-rate supply runway: {RunwayText(forecast.SecondsUntilShortage)} -> {RunwayText(projected.SecondsUntilShortage)}.");
                    if (s.Blocked != after.Blocked) effects.Add($"Shortage: {s.Blocked} -> {after.Blocked}.");
                    if (choice.Kind == DirectorActionKind.AcceptDelivery)
                    {
                        var contract = after.Campaign!.Contracts!.Last();
                        effects.Add(FormattableString.Invariant($"Reserve {contract.RewardCredits} station credits; delivery due day {contract.DeadlineSecond / 86400}."));
                    }
                    if (choice.Kind == DirectorActionKind.DeliverContract)
                        effects.Add("Completes the active contract and transfers its cargo.");
                    if (choice.Kind == DirectorActionKind.GrantCrewRest)
                        effects.Add("Reserves seven rest shifts and releases incompatible maintenance orders. Trust changes only after rest occurs.");
                    if (choice.Kind == DirectorActionKind.AcceptAssociationPetition)
                        effects.Add("Applies collective relief to the current signatories; the petition remains under review until recovery or failure.");
                    if (choice.Kind == DirectorActionKind.DeclineAssociationPetition)
                        effects.Add("Each signatory loses five captain-trust points (bounded at -100). No material relief is provided.");
                    if (effects.Count == 0) effects.Add("Changes policy or staffing; future outcomes depend on simulation conditions.");
                    valid.Add(choice with { Preview = string.Join(" ", effects) });
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.IO.InvalidDataException or OverflowException)
                { /* Unavailable commands do not become player choices. */ }
            }
            encounters.Add(new DirectorEncounter(id, priority, title, summary, evidence.ToArray(), valid.ToArray()));
        }
        string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
        var resources = Fact("ship:supplies", Invariant($"Food {s.FoodGrams / 1000m:F2} kg; water {s.WaterGrams / 1000m:F2} kg; blocked {s.Blocked}; rations {s.Rations}."));
        if (s.Blocked != ResourceShortage.None || forecast.SecondsUntilShortage < 30 * SecondsPerDay)
        {
            var runway = Fact("ship:runway", Invariant($"Supply runway at current rates: {forecast.SecondsUntilShortage / 86400.0:F2} days; limiting supply {forecast.LimitingSupply}."));
            var choices = new List<DirectorChoice>();
            if (s.Rations == RationPolicy.Normal && forecast.LimitingSupply.HasFlag(ResourceShortage.Food))
                choices.Add(new("ration", "Adopt reduced food rations (may lower morale)", DirectorActionKind.ReducedRations));
            if (s.Economy != null && forecast.LimitingSupply.HasFlag(ResourceShortage.Water) && s.Economy.Policy != PowerPolicy.WaterFirst)
                choices.Add(new("water", "Prioritize water recovery", DirectorActionKind.WaterFirst));
            if (s.Economy != null && forecast.LimitingSupply.HasFlag(ResourceShortage.Food) && s.Economy.Policy != PowerPolicy.FoodFirst)
                choices.Add(new("food", "Prioritize food production", DirectorActionKind.FoodFirst));
            Add("ship:supply-risk", s.Blocked == ResourceShortage.None ? 95 : 100, "The limits of survival",
                "The ship's available supplies constrain further travel. Review production, rationing and local trade. Current-rate forecasts are not guarantees.",
                new[] { resources, runway }, choices.ToArray());
        }
        if (s.Maintenance is { } m && m.ConditionBasisPoints < 8000)
        {
            var condition = Fact("ship:recycler", Invariant($"Recycler condition {m.ConditionBasisPoints / 100.0:F2}%; management {m.Mode}."));
            var choices = m.Mode != CrewManagementMode.Autonomous
                ? new[] { new DirectorChoice("delegate", "Delegate maintenance to the crew", DirectorActionKind.DelegateMaintenance) }
                : Array.Empty<DirectorChoice>();
            Add("ship:maintenance", 85, "The cost of deferred repairs",
                "Recycler deterioration threatens water efficiency. Review staffing, fatigue and repair-part reserves.",
                new[] { condition }, choices);
        }
        if (s.LifeCycles is { } life)
        {
            var chief = s.Crew.FirstOrDefault(c => c.Id == life.ChiefEngineerId);
            if (chief != null && chief.AgeYearsAt(s.Second) >= life.RetirementAge - 5)
            {
                var age = Fact("crew:chief", Invariant($"{chief.Name} ({chief.Id}), age {chief.AgeYearsAt(s.Second)}, engineering {chief.EngineeringSkill}; retirement age {life.RetirementAge}."));
                var students = s.Crew.Where(c => c.IsAlive && c.MentorId == chief.Id).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
                var lineage = Fact("crew:successors", students.Length == 0 ? "No living residents record this chief as mentor." :
                    string.Join("; ", students.Select(c => $"{c.Name} ({c.Id}), {c.LifeStage}, engineering {c.EngineeringSkill}.")));
                Add("crew:succession", 65, "Who inherits the ship?",
                    "The chief engineer is approaching retirement. Review the current generation's educational and succession records.",
                    new[] { age, lineage });
            }
        }
        foreach (var person in s.Crew.Where(c => c.IsAlive && c.Agency is { Concern: not CrewConcern.None })
            .OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            var agency = person.Agency!;
            string id = "concern:" + person.Id;
            var proof = Fact(id, Invariant($"{person.Name} ({person.Id}): {agency.Concern}; captain trust {agency.CaptainTrust}; fatigue {person.Fatigue}/100; raised day {agency.ConcernSinceSecond / 86400}; protected rest {agency.ProtectedRestDays} shifts; recorded overwork days {agency.OverworkedDays}; reduced-ration days {agency.ReducedRationDays}."));
            var choices = new List<DirectorChoice>();
            if (agency.Concern == CrewConcern.Overwork && agency.ProtectedRestDays == 0 && person.LifeStage == LifeStage.Adult)
                choices.Add(new("rest", "Grant seven protected rest shifts", DirectorActionKind.GrantCrewRest, person.Id));
            if (agency.Concern == CrewConcern.Rations && s.Rations == RationPolicy.Reduced)
                choices.Add(new("normal", "Restore normal rations", DirectorActionKind.RestoreNormalRations));
            Add(id, 88, person.Name + " raises a concern",
                agency.Concern == CrewConcern.Overwork
                    ? "Repeated exhausting captain-ordered work has raised a personal concern. Protected rest releases the resident from maintenance and mentorship; recovery takes time."
                    : "Sustained reduced rations have raised a personal concern. Restoring normal rations may help, but review the ship's supply runway.",
                new[] { proof, resources }, choices.ToArray());
        }
        foreach (var a in (s.Associations ?? Array.Empty<CrewAssociation>()).Where(a => a.EndedSecond == null)
            .OrderBy(a => a.Id, StringComparer.Ordinal))
        {
            string id = "association:" + a.Id;
            var members = s.Crew.Where(p => a.Supporters.Contains(p.Id)).OrderBy(p => p.Id, StringComparer.Ordinal);
            var proof = Fact(id, $"{a.Issue} association; petition {a.Petition}; supporters: " +
                string.Join("; ", members.Select(p => $"{p.Name} ({p.Id}), trust {p.Agency!.CaptainTrust}")) +
                $"; original founders {a.Founders.Length}; historical participants {a.Participants.Length}.");
            var choices = a.Petition == PetitionStatus.Open
                ? new[] {
                    new DirectorChoice("accept", a.Issue == CrewConcern.Rations ? "Accept: restore normal rations" :
                        "Accept: grant protected rest to eligible signatories", DirectorActionKind.AcceptAssociationPetition, a.Id),
                    new DirectorChoice("decline", "Decline collective petition", DirectorActionKind.DeclineAssociationPetition, a.Id)
                } : Array.Empty<DirectorChoice>();
            Add(id, 92, "Crew members organize around " + a.Issue,
                "An association formed from actual shared concerns. A response affects its signatories; acceptance is evaluated against subsequent recovery. " +
                "Review the ship's resource and labor constraints before committing.", new[] { proof, resources }, choices);
        }
        foreach (var ballot in (s.Constitution?.Ballots ?? Array.Empty<CharterBallot>()).Where(b => b.Status == BallotStatus.Open))
        {
            string id = "charter:" + ballot.Id;
            var proof = Fact(id, $"{ballot.Amendment}; sponsor {ballot.AssociationId}; closes day {ballot.ClosesSecond / SecondsPerDay}. Adult residents vote from recorded experience.");
            Add(id, 93, "A binding constitutional vote",
                ballot.Amendment == CharterAmendment.CompulsoryRest
                    ? "If ratified, compulsory maintenance orders cannot assign residents at fatigue 75 or above. Existing exhausting orders are released."
                    : "If ratified, reduced rations are allowed only while normal-ration food runway is below 30 days. Daily review restores normal rations when the exception ends.",
                new[] { proof });
        }
        foreach (var entry in s.Research?.Knowledge ?? Array.Empty<TechnologyRecord>())
        {
            if (entry.InstalledSecond == null || TechnologyOperational(s, entry.Technology)) continue;
            string id = "technology:" + entry.Technology;
            var proof = Fact(id, $"{entry.Technology} is installed; recycler condition {s.Maintenance!.ConditionBasisPoints / 100m:F1}%; qualified available adults {s.Crew.Count(p => p.LifeStage == LifeStage.Adult && p.EngineeringSkill >= 60 && !Protected(p))}.");
            Add(id, 84, "Knowledge without capability",
                "The discovery is preserved, but the installed equipment no longer provides its benefit. Restore system condition and retain qualified adult expertise.",
                new[] { proof });
        }
        foreach (var offer in TechnologyLicenseOffers())
        {
            string id = "license:" + offer.PortId + ":" + offer.Technology + ":" + (offer.ShipPurchases ? "buy" : "sell");
            var proof = Fact(id, $"{offer.PortId}: {(offer.ShipPurchases ? "ship may purchase" : "station may purchase")} {offer.Technology} knowledge for {offer.Credits} credits.");
            Add(id, 62, "Knowledge across civilizations",
                "The local settlement offers a funded technology exchange. Knowledge transfers without transferring equipment; the recipient must still manufacture and operate the installation.",
                new[] { proof }, new DirectorChoice("license", offer.ShipPurchases ? "Purchase knowledge" : "Sell knowledge",
                    offer.ShipPurchases ? DirectorActionKind.BuyTechnologyLicense : DirectorActionKind.SellTechnologyLicense,
                    offer.Technology.ToString()));
        }
        foreach (var v in (s.Campaign?.Freight ?? Array.Empty<FreightVessel>()).Where(v => v.Trip != null))
        {
            var trip = v.Trip!;
            string id = "fleet:" + v.Id;
            var proof = Fact(id, Invariant($"{v.Id}: {v.Stage}; {v.CargoGrams / 1000.0:F1} kg {trip.Cargo} aboard; destination {trip.Destination}; arrival day {trip.ArrivalSecond / 86400.0:F2}."));
            Add(id, 52, "Independent freight traffic",
                "Another vessel is carrying actual supplies. Its shipment is not yet in destination stock; expected incoming cargo reduces new delivery offers.",
                new[] { proof });
        }
        foreach (var firm in s.Campaign?.Enterprises ?? Array.Empty<FreightEnterprise>())
        {
            var ships = s.Campaign!.Freight!.Where(v => v.OwnerPort == firm.HomePort).ToArray();
            if (!ships.Any(v => v.Stage is FreightStage.Mothballed or FreightStage.Retired) &&
                !(ships.Any(v => v.Stage == FreightStage.Docked) && firm.Credits < EnterpriseBerthFee)) continue;
            string id = "enterprise:" + firm.HomePort;
            var proof = Fact(id, Invariant($"{firm.HomePort}: cash {firm.Credits} CR; mothballed hulls {ships.Count(v => v.Stage == FreightStage.Mothballed)}; liquidated hulls {ships.Count(v => v.Stage == FreightStage.Retired)}; delivered revenue {firm.Revenue} CR."));
            Add(id, 58, "Commercial fleet distress",
                "The enterprise has experienced an unfunded berth obligation or hull disposal. Review its current cash, fleet status and historical records; previous liquidations do not establish current insolvency.",
                new[] { proof });
        }
        if (s.Campaign?.Frontier is { Expedition: not null, Stage: not ColonyStage.Founded } frontier)
        {
            var e = frontier.Expedition;
            string id = "colony:" + frontier.Site.Id;
            var remaining = ExpeditionRemaining(e, s.Second);
            var proof = Fact(id, Invariant($"{frontier.Stage}; {e.Settlers} settlers from {e.SponsorPort}; {remaining.Food / 1000.0:F1} kg food, {remaining.Water / 1000.0:F1} kg water; arrival day {e.ArrivalSecond / 86400.0:F2}."));
            Add(id, 80, "A new frontier expedition", "The expedition has been funded and provisioned. The destination will become a market and political settlement only at physical arrival.", new[] { proof });
        }
        foreach (var port in s.Campaign?.Settlements ?? Array.Empty<Settlement>())
        {
            if (port.Demographics is not { } d || (port.Industry!.Population > 0 && SkilledPopulation(port) > 0 &&
                WorkingPopulation(port) >= d.ReferenceWorkers / 2 && d.ShortageDays == 0)) continue;
            string id = "population:" + port.Id;
            var proof = Fact(id, $"{port.Name}: {port.Industry!.Population}/{d.HousingCapacity} residents; {WorkingPopulation(port)} working adults; {SkilledPopulation(port)} skilled; {d.Deaths} deaths; {d.ShortageDays} essential shortage days this review period.");
            Add(id, port.Industry.Population == 0 ? 95 : 81, port.Industry.Population == 0 ? "An abandoned settlement" : "Demographic pressure",
                "Population and skills constrain actual output and research. A depopulated port retains its historical registry and stocks, but no longer generates new commercial demands.", new[] { proof });
        }
        foreach (var port in s.Campaign?.Settlements ?? Array.Empty<Settlement>())
        {
            if (ActiveWork(port) is not { } project) continue;
            string id = "works:" + port.Id;
            var spec = PublicWorkSpecification(project.Kind);
            var proof = Fact(id, $"{port.Name}: {project.Kind}; {project.DaysWorked}/{spec.Days} staffed days; {ConstructionWorkers(port)} construction workers; {spec.MaterialGrams / 1000} kg material and {spec.PartsGrams / 1000} kg parts committed.");
            Add(id, WorkStaffed(port) ? 54 : 79, WorkStaffed(port) ? "A settlement invests in its future" : "Infrastructure project stalled",
                "The project reserves actual construction stock and labor. Its benefit becomes available only at completion; missing qualified workers can delay it.", new[] { proof });
        }
        if (s.Campaign is { } campaign)
        {
            foreach (var port in campaign.Settlements.OrderBy(p => p.Id, StringComparer.Ordinal))
            {
                if (port.Governance is not { } g || port.Industry is not { } i) continue;
                if (g.ConfidenceEmergency || g.Policy == CivicPolicy.EmergencyConservation)
                {
                    var civic = Fact("civic:" + port.Id, $"{port.Name}: {g.Charter}; {g.Policy}; confidence {g.Confidence}/100; crisis {g.ConfidenceEmergency}.");
                    var stock = Fact("reserves:" + port.Id, Invariant($"Food {port.Stock.Food / 1000m:F1}/{i.TargetStock.Food / 1000m:F1} kg target; water {port.Stock.Water / 1000m:F1}/{i.TargetStock.Water / 1000m:F1} kg target."));
                    Add("civic:" + port.Id, g.ConfidenceEmergency ? 80 : 60, "A settlement under pressure",
                        port.Name + " is operating under political or material stress. Inspect its reserves and funded requests; relief may help, but recovery requires time.",
                        new[] { civic, stock });
                }
            }
            foreach (var offer in DeliveryOffers())
            {
                var port = campaign.Settlements.Single(p => p.Id == offer.PortId);
                string id = "offer:" + offer.PortId + ":" + offer.Cargo;
                var proof = Fact(id, Invariant($"{port.Name} requests {offer.Kilograms} kg {offer.Cargo}; funded reward {offer.RewardCredits} credits."));
                var evidence = new List<string> { proof };
                bool civicPressure = facts.Any(f => f.Id == "civic:" + port.Id);
                if (civicPressure) evidence.Add("civic:" + port.Id);
                if (offer.Cargo is Cargo.Food or Cargo.Water) evidence.Add(resources);
                Add(id, civicPressure ? 82 : offer.Cargo is Cargo.Food or Cargo.Water ? 75 : 45, "A request from " + port.Name,
                    (civicPressure ? "The requesting settlement is under civic pressure. " : "") +
                    "A shortage-generated delivery offer is available. Acceptance reserves the reward, not the cargo or a feasible flight. Check storage, supplies and navigation before committing.",
                    evidence, new DirectorChoice("accept", "Accept funded delivery", DirectorActionKind.AcceptDelivery, offer.PortId, offer.Cargo));
            }
            foreach (var contract in (campaign.Contracts ?? Array.Empty<DeliveryContract>()).Where(c => c.Status == ContractStatus.Accepted))
            {
                var port = campaign.Settlements.Single(p => p.Id == contract.PortId);
                string id = "contract:" + contract.Id;
                long remaining = contract.DeadlineSecond - s.Second;
                var proof = Fact(id, Invariant($"{contract.Kilograms} kg {contract.Cargo} to {port.Name}; due day {contract.DeadlineSecond / 86400}; reward {contract.RewardCredits} credits; {remaining / 86400.0:F1} days remaining."));
                decimal availableGrams = contract.Cargo switch
                {
                    Cargo.Food => s.FoodGrams,
                    Cargo.Water => s.WaterGrams,
                    Cargo.Propellant => s.FuelGrams,
                    Cargo.Precursors => s.Economy!.PrecursorUnits / (decimal)SecondsPerDay,
                    Cargo.Material => s.Economy!.MaterialUnits / (decimal)SecondsPerDay,
                    Cargo.Parts => s.Economy!.PartsUnits / (decimal)SecondsPerDay,
                    _ => 0
                };
                var cargoFact = Fact(id + ":cargo", Invariant($"Ship holds {availableGrams / 1000m:F2} kg {contract.Cargo}; docked at requesting port: {campaign.Docked && campaign.PortId == port.Id}."));
                var evidence = new List<string> { proof, cargoFact };
                if (facts.Any(f => f.Id == "civic:" + port.Id)) evidence.Add("civic:" + port.Id);
                bool survivalCargo = contract.Cargo is Cargo.Food or Cargo.Water;
                if (survivalCargo) evidence.Add(resources);
                bool tight = survivalCargo && forecast.SecondsUntilShortage < 30 * SecondsPerDay;
                Add(id, remaining <= 30 * SecondsPerDay || tight ? 90 : 70,
                    tight ? "Relief abroad, survival aboard" : "An outstanding commitment",
                    "The contract is active. Delivery requires sufficient cargo and docking at the requesting port before the deadline; expiry affects reputation." +
                    (tight ? " The ship also has a short supply runway at current rates. Giving up survival cargo may worsen it." : ""),
                    evidence, new DirectorChoice("deliver", "Deliver contracted cargo", DirectorActionKind.DeliverContract, contract.Id));
            }
            foreach (var relation in (campaign.Relations ?? Array.Empty<DiplomaticRelation>()).Where(r => RelationStatus(r.Standing) == DiplomaticStatus.Strained))
            {
                string id = "diplomacy:" + relation.FirstPortId + ":" + relation.SecondPortId;
                var proof = Fact(id, $"{relation.FirstPortId}/{relation.SecondPortId}: strained, standing {relation.Standing}.");
                Add(id, 55, "Fractures between settlements",
                    "Strained bilateral relations can increase purchase costs for vessels arriving from the other settlement.",
                    new[] { proof });
            }
        }
        // Historical evidence stays historical; no claim that an old condition
        // still holds. Avoid flooding the brief with routine daily staffing.
        foreach (var entry in s.History.Where(h => h.Kind is HistoryKind.CrewBorn or HistoryKind.CrewDied or
            HistoryKind.CrewRetired or HistoryKind.EngineeringSuccession or HistoryKind.CrewBondFormed or
            HistoryKind.CrewConflict or HistoryKind.ConfidenceCrisis or HistoryKind.ConfidenceRecovered or
            HistoryKind.ContractDelivered or HistoryKind.ContractExpired or HistoryKind.CrewConcernRaised or
            HistoryKind.CrewConcernResolved or HistoryKind.CrewProjectCompleted or HistoryKind.CrewAmbitionChanged or HistoryKind.CharterBallotResolved or HistoryKind.TechnologyDiscovered or HistoryKind.TechnologyInstalled or HistoryKind.SettlementTechnologyDiscovered or HistoryKind.SettlementTechnologyInstalled or HistoryKind.TechnologyLicensed).TakeLast(5).Reverse())
        {
            string id = "history:" + entry.Sequence.ToString(CultureInfo.InvariantCulture);
            var proof = Fact(id, Invariant($"Recorded day {entry.Second / 86400.0:F2}: {entry.Kind}: {entry.Detail}"));
            Add(id, 20, "From the chronicle: " + entry.Kind,
                "A recorded historical event. Its consequences remain in the campaign record.",
                new[] { proof });
        }
        var arcs = GetNarrativeArcs();
        var arcById = arcs.ToDictionary(a => a.Id, StringComparer.Ordinal);
        // Match only structured subjects or exact persistent IDs, never text.
        string[] Related(DirectorEncounter e)
        {
            if (e.Id == "crew:succession" && s.LifeCycles?.ChiefEngineerId is string chief)
                return new[] { CrewArcId(chief) }.Where(arcById.ContainsKey).ToArray();
            if (e.Id.StartsWith("works:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("population:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("colony:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("enterprise:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("fleet:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("technology:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("charter:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("association:", StringComparison.Ordinal))
                return arcById.ContainsKey(e.Id) ? new[] { e.Id } : Array.Empty<string>();
            if (e.Id.StartsWith("concern:", StringComparison.Ordinal))
            {
                string id = CrewArcId(e.Id["concern:".Length..]);
                return arcById.ContainsKey(id) ? new[] { id } : Array.Empty<string>();
            }
            if (e.Id.StartsWith("contract:", StringComparison.Ordinal))
            {
                string id = ContractArcId(e.Id["contract:".Length..]);
                return arcById.ContainsKey(id) ? new[] { id } : Array.Empty<string>();
            }
            if (e.Id.StartsWith("civic:", StringComparison.Ordinal))
            {
                string port = e.Id["civic:".Length..];
                return arcs.Where(a => a.Kind == NarrativeArcKind.CivicCrisis && a.Status == NarrativeArcStatus.Developing &&
                    a.Milestones.Any(m => m.Sequence is long seq && s.History[(int)seq - 1].Subjects?.PortId == port))
                    .Select(a => a.Id).ToArray();
            }
            if (e.Id.StartsWith("history:", StringComparison.Ordinal) &&
                long.TryParse(e.Id["history:".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out long sequence))
                return arcs.Where(a => a.Milestones.Any(m => m.Sequence == sequence)).Select(a => a.Id).ToArray();
            return Array.Empty<string>();
        }
        var ordered = encounters.OrderByDescending(e => e.Priority).ThenBy(e => e.Id, StringComparer.Ordinal)
            .Select(e => e with { RelatedArcIds = Related(e) }).ToArray();
        var references = ordered.SelectMany(e => e.RelatedArcIds!).Distinct(StringComparer.Ordinal)
            .Select(id => arcById[id]).Select(a => new DirectorArcReference(a.Id, a.Kind, a.Status, a.Title, a.Summary)).ToArray();
        return new DirectorBrief(DirectorRevision(s), s.Second, facts.ToArray(), ordered, references);
    }

    public string ExportDirectorBrief() => JsonSerializer.Serialize(GetDirectorBrief(), new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    });

    private void ApplyDirectorChoice(DirectorChoice choice)
    {
        switch (choice.Kind)
        {
            case DirectorActionKind.ReducedRations: SetRations(RationPolicy.Reduced); break;
            case DirectorActionKind.RestoreNormalRations: SetRations(RationPolicy.Normal); break;
            case DirectorActionKind.GrantCrewRest: GrantCrewRest(choice.Target!); break;
            case DirectorActionKind.BuyTechnologyLicense: LicenseTechnology(Enum.Parse<Technology>(choice.Target!), true); break;
            case DirectorActionKind.SellTechnologyLicense: LicenseTechnology(Enum.Parse<Technology>(choice.Target!), false); break;
            case DirectorActionKind.AcceptAssociationPetition: RespondToAssociation(choice.Target!, true); break;
            case DirectorActionKind.DeclineAssociationPetition: RespondToAssociation(choice.Target!, false); break;
            case DirectorActionKind.WaterFirst: SetPowerPolicy(PowerPolicy.WaterFirst); break;
            case DirectorActionKind.FoodFirst: SetPowerPolicy(PowerPolicy.FoodFirst); break;
            case DirectorActionKind.DelegateMaintenance: DelegateMaintenance(); break;
            case DirectorActionKind.AcceptDelivery: AcceptDelivery(choice.Target!, choice.Cargo!.Value); break;
            case DirectorActionKind.DeliverContract: DeliverContract(choice.Target!); break;
            default: throw new ArgumentException("Unsupported narrative capability.");
        }
    }

    // A model or UI can only return IDs from the current brief. Never accept
    // supplied action payloads, quantities, prose or direct state mutations.
    public void ExecuteDirectorChoice(string revision, string encounterId, string choiceId)
    {
        var brief = GetDirectorBrief();
        if (!string.Equals(revision, brief.Revision, StringComparison.Ordinal))
            throw new InvalidOperationException("The world changed. Refresh the narrative briefing.");
        var encounter = brief.Encounters.SingleOrDefault(e => e.Id == encounterId);
        var choice = encounter?.Choices.SingleOrDefault(c => c.Id == choiceId)
            ?? throw new InvalidOperationException("This narrative choice is not currently available.");
        ApplyDirectorChoice(choice);
        Record(HistoryKind.DirectorDecision, $"{encounterId}: {choiceId}");
    }

    public static DirectorEncounter[] ReadDirectorPresentation(DirectorBrief brief, string json)
    {
        if (json == null || json.Length > 2 * 1024 * 1024) throw new ArgumentException("Invalid presentation size.");
        var presentation = JsonSerializer.Deserialize<DirectorPresentation>(json, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        if (presentation == null || presentation.Revision != brief.Revision || presentation.RankedIds == null)
            throw new InvalidOperationException("Presentation does not match the current briefing.");
        return RankDirectorEncounters(brief, presentation.RankedIds);
    }

    // Optional presenter boundary: external ranking can reorder existing IDs
    // only. All original content and evidence are still taken from this core.
    public static DirectorEncounter[] RankDirectorEncounters(DirectorBrief brief, string[] rankedIds)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(rankedIds);
        var byId = brief.Encounters.ToDictionary(e => e.Id, StringComparer.Ordinal);
        if (rankedIds.Length > byId.Count || rankedIds.Any(id => id == null || !byId.ContainsKey(id)) ||
            rankedIds.Distinct(StringComparer.Ordinal).Count() != rankedIds.Length)
            throw new ArgumentException("Presenter returned unknown or duplicate encounter IDs.");
        var included = rankedIds.ToHashSet(StringComparer.Ordinal);
        // Critical survival warnings cannot be hidden or demoted by a presenter.
        return brief.Encounters.Where(e => e.Priority >= 95)
            .Concat(rankedIds.Select(id => byId[id]).Where(e => e.Priority < 95))
            .Concat(brief.Encounters.Where(e => e.Priority < 95 && !included.Contains(e.Id))).ToArray();
    }
}
