using System;
using System.Linq;

using Godot;

using SpaceRpg.Simulation;

public partial class CampaignConsole : Control
{
    private CampaignNavigation navigation = null!;
    private SimulationCore Core => navigation.Core;
    private Label overview = null!, market = null!, route = null!, history = null!, error = null!, crew = null!;
    private OptionButton destination = null!, commodity = null!, parent = null!;
    private SpinBox quantity = null!;
    private OptionButton researchChoice = null!, researcherChoice = null!;
    private Label researchStatus = null!;
    private OptionButton licenseChoice = null!;
    private LicenseOffer[] licenseOffers = Array.Empty<LicenseOffer>();
    private string[] researchers = Array.Empty<string>();
    private VBoxContainer directorPanel = null!;
    private OptionButton arcChoice = null!;
    private Label arcDetail = null!;
    private NarrativeArc[] narrativeArcs = Array.Empty<NarrativeArc>();
    private string? directorPresentation;
    private string? directorPresentationRevision;
    private const int VisibleDirectorEncounters = 12;
    private OptionButton offerChoice = null!, contractChoice = null!;
    private Label settlements = null!, deliveries = null!;
    private DeliveryOffer[] offers = Array.Empty<DeliveryOffer>();
    private DeliveryContract[] activeContracts = Array.Empty<DeliveryContract>();
    private VoyagePlot plot = null!;
    private LineEdit childName = null!;
    private string[] destinations = Array.Empty<string>(), parents = Array.Empty<string>();
    private string SavePath => ProjectSettings.GlobalizePath("user://campaign.json");

    public override void _Ready()
    {
        var scroll = new ScrollContainer();
        AddChild(scroll);
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(content);
        var title = new Label { Text = "TBD SPACE RPG / CAMPAIGN" };
        title.AddThemeFontSizeOverride("font_size", 24);
        content.AddChild(title);
        overview = Output(content);
        error = Output(content);
        content.AddChild(new Label { Text = "NARRATIVE DIRECTOR / CURRENT SITUATION" });
        Button(content, "Export grounded briefing JSON", () => System.IO.File.WriteAllText(
            ProjectSettings.GlobalizePath("user://director-brief.json"), Core.ExportDirectorBrief()));
        Button(content, "Import presentation ranking", ImportDirectorPresentation);
        directorPanel = new VBoxContainer();
        content.AddChild(directorPanel);
        content.AddChild(new Label { Text = "NARRATIVE ARCHIVE / LIVES, COMMITMENTS AND CIVIC HISTORY" });
        arcChoice = new OptionButton();
        content.AddChild(arcChoice);
        arcChoice.ItemSelected += _ => ShowArc();
        arcDetail = Output(content);
        Button(content, "Export full narrative archive JSON", () => System.IO.File.WriteAllText(
            ProjectSettings.GlobalizePath("user://narrative-arcs.json"), Core.ExportNarrativeArcs()));
        content.AddChild(new Label { Text = "NAVIGATION" });
        destination = new OptionButton();
        content.AddChild(destination);
        var travel = new HBoxContainer();
        content.AddChild(travel);
        Button(travel, "Preview route", Preview);
        Button(travel, "Commit transfer", () => navigation.Depart(SelectedDestination()));
        Button(travel, "Dock at arrival", () => Core.DockAtArrival());
        route = Output(content);
        plot = new VoyagePlot { CustomMinimumSize = new Vector2(320, 280), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        content.AddChild(plot);
        var time = new HBoxContainer();
        content.AddChild(time);
        Button(time, "Advance 1 day", () => Advance(1));
        Button(time, "Advance 30 days", () => Advance(30));
        Button(time, "Next voyage milestone", Milestone);
        content.AddChild(new Label { Text = "SETTLEMENT MARKET / WHOLE KILOGRAMS" });
        commodity = new OptionButton();
        foreach (var cargo in Enum.GetValues<Cargo>()) commodity.AddItem(cargo.ToString(), (int)cargo);
        content.AddChild(commodity);
        quantity = new SpinBox { MinValue = 1, MaxValue = 100000, Step = 1, Value = 100 };
        content.AddChild(quantity);
        var trade = new HBoxContainer();
        content.AddChild(trade);
        Button(trade, "Buy", () => Trade(1));
        Button(trade, "Sell", () => Trade(-1));
        market = Output(content);
        content.AddChild(new Label { Text = "INDEPENDENT SETTLEMENTS / ECONOMIC REPORTS" });
        settlements = Output(content);
        content.AddChild(new Label { Text = "DELIVERY CONTRACTS / FUNDED REQUESTS" });
        offerChoice = new OptionButton();
        content.AddChild(offerChoice);
        Button(content, "Accept selected delivery", AcceptDelivery);
        contractChoice = new OptionButton();
        content.AddChild(contractChoice);
        Button(content, "Deliver selected contract", Deliver);
        deliveries = Output(content);
        content.AddChild(new Label { Text = "HABITAT OPERATIONS" });
        var power = new HBoxContainer();
        content.AddChild(power);
        Button(power, "Water first", () => Core.SetPowerPolicy(PowerPolicy.WaterFirst));
        Button(power, "Food first", () => Core.SetPowerPolicy(PowerPolicy.FoodFirst));
        Button(power, "Workshop first", () => Core.SetPowerPolicy(PowerPolicy.ManufacturingFirst));
        var rations = new HBoxContainer();
        content.AddChild(rations);
        Button(rations, "Normal rations", () => Core.SetRations(RationPolicy.Normal));
        Button(rations, "Reduced rations", () => Core.SetRations(RationPolicy.Reduced));
        Button(content, "Delegate maintenance", () => Core.DelegateMaintenance());
        Button(content, "Assign best engineer alone", AssignEngineer);
        var modules = new GridContainer { Columns = 2 };
        content.AddChild(modules);
        foreach (var module in Enum.GetValues<Infrastructure>())
            Button(modules, "Build " + module, () => Core.BuildInfrastructure(module));
        content.AddChild(new Label { Text = "RESEARCH AND TECHNOLOGY" });
        Button(content, "Build laboratory / 50 kg material", () => Core.BuildLaboratory());
        researchChoice = new OptionButton();
        foreach (var tech in Enum.GetValues<Technology>()) researchChoice.AddItem(tech.ToString(), (int)tech);
        content.AddChild(researchChoice);
        researcherChoice = new OptionButton();
        content.AddChild(researcherChoice);
        Button(content, "Assign research project", AssignResearch);
        Button(content, "Pause research", () => Core.PauseResearch());
        Button(content, "Install selected discovery", () => Core.InstallTechnology((Technology)researchChoice.GetSelectedId()));
        researchStatus = Output(content);
        content.AddChild(new Label { Text = "LOCAL TECHNOLOGY LICENSING" });
        licenseChoice = new OptionButton();
        content.AddChild(licenseChoice);
        Button(content, "Execute selected knowledge license", ExecuteLicense);
        content.AddChild(new Label { Text = "CREW / FAMILY" });
        crew = Output(content);
        parent = new OptionButton();
        content.AddChild(parent);
        childName = new LineEdit { PlaceholderText = "New resident name" };
        content.AddChild(childName);
        Button(content, "Register child", Birth);
        var saves = new HBoxContainer();
        content.AddChild(saves);
        Button(saves, "Save campaign", () => Core.Save(SavePath));
        Button(saves, "Load campaign", () => navigation = new CampaignNavigation(SimulationCore.Load(SavePath)));
        Button(saves, "Reset campaign", Start);
        history = Output(content);
        Start();
        Refresh();
        if (OS.GetCmdlineUserArgs().Contains("--campaign-smoke"))
            Callable.From(RunSmoke).CallDeferred();
    }

    private static Label Output(Container parent)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        parent.AddChild(label);
        return label;
    }

    private void Button(Container container, string title, Action action)
    {
        var button = new Button { Text = title };
        container.AddChild(button);
        button.Pressed += () =>
        {
            try { action(); error.Text = ""; Refresh(); }
            catch (Exception ex) { error.Text = ex.Message; }
        };
    }

    private void Start()
    {
        navigation = CampaignScenario.Create();
        route.Text = "";
    }

    private string SelectedDestination() => destination.Selected >= 0 && destination.Selected < destinations.Length
        ? destinations[destination.Selected] : throw new InvalidOperationException("Select a destination.");

    private void Preview()
    {
        var plan = navigation.Preview(SelectedDestination());
        var s = Core.Snapshot();
        string warning = plan.FuelGrams > s.FuelGrams ? " | INSUFFICIENT FUEL" : "";
        double runway = Core.Forecast().SecondsUntilShortage / 86400.0;
        if (runway < plan.WaitDays + plan.FlightDays) warning += " | SUPPLY RISK AT CURRENT RATES";
        route.Text = FormattableString.Invariant(
            $"{plan.Origin} -> {plan.Destination} | Wait {plan.WaitDays:F2} d | Flight {plan.FlightDays:F2} d | Delta-v {plan.DeltaV:F3} km/s | Required propellant {plan.FuelGrams / 1000.0:F1} kg{warning}");
    }

    private void Advance(int days) => Core.AdvanceTo(checked(Core.Snapshot().Second + days * SimulationCore.SecondsPerDay));
    private void Milestone()
    {
        var s = Core.Snapshot();
        if (s.Voyage == null || s.Stage == VoyageStage.Arrived) throw new InvalidOperationException("No active transfer.");
        Core.AdvanceTo(s.Stage == VoyageStage.Waiting ? s.Voyage.DepartureSecond : s.Voyage.ArrivalSecond);
    }

    private void Trade(int sign) => Core.TradeCargo((Cargo)commodity.GetSelectedId(), sign * (long)quantity.Value);

    private void AcceptDelivery()
    {
        int selected = offerChoice.Selected;
        if (selected < 0 || selected >= offers.Length) throw new InvalidOperationException("Choose an available offer.");
        var offer = offers[selected];
        Core.AcceptDelivery(offer.PortId, offer.Cargo);
    }

    private void Deliver()
    {
        int selected = contractChoice.Selected;
        if (selected < 0 || selected >= activeContracts.Length) throw new InvalidOperationException("Choose an active contract.");
        Core.DeliverContract(activeContracts[selected].Id);
    }

    private void ImportDirectorPresentation()
    {
        var path = ProjectSettings.GlobalizePath("user://director-ranking.json");
        if (new System.IO.FileInfo(path).Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("Presentation file is too large.");
        string json = System.IO.File.ReadAllText(path);
        var brief = Core.GetDirectorBrief();
        _ = SimulationCore.ReadDirectorPresentation(brief, json);
        directorPresentation = json;
        directorPresentationRevision = brief.Revision;
    }

    private void RefreshArcs()
    {
        string? selected = arcChoice.Selected >= 0 && arcChoice.Selected < narrativeArcs.Length
            ? narrativeArcs[arcChoice.Selected].Id : null;
        narrativeArcs = Core.GetNarrativeArcs();
        arcChoice.Clear();
        foreach (var arc in narrativeArcs)
            arcChoice.AddItem($"{arc.Title} | {arc.Status} | {arc.Id}");
        if (narrativeArcs.Length > 0)
            arcChoice.Select(Math.Max(0, Array.FindIndex(narrativeArcs, a => a.Id == selected)));
        ShowArc();
    }

    private void ShowArc()
    {
        if (arcChoice.Selected < 0 || arcChoice.Selected >= narrativeArcs.Length)
        {
            arcDetail.Text = "No narrative arcs yet.";
            return;
        }
        var arc = narrativeArcs[arcChoice.Selected];
        arcDetail.Text = arc.Title + "\n" + arc.Summary + "\n" +
            string.Join("\n", arc.Milestones.Select(m =>
                FormattableString.Invariant($"Day {m.Second / 86400.0:F2} | {m.Text}"))) +
            (arc.RelatedArcIds.Length == 0 ? "" : "\nRelated archives: " + string.Join(", ",
                arc.RelatedArcIds.Select(id => narrativeArcs.Single(a => a.Id == id).Title + " (" + id + ")")));
    }

    private void RefreshDirector()
    {
        foreach (Node child in directorPanel.GetChildren())
        {
            directorPanel.RemoveChild(child);
            child.QueueFree();
        }
        var brief = Core.GetDirectorBrief();
        var facts = brief.Facts.ToDictionary(f => f.Id, StringComparer.Ordinal);
        if (brief.Encounters.Length == 0)
        {
            Output(directorPanel).Text = "No significant current encounters.";
            return;
        }
        if (directorPresentationRevision != brief.Revision)
        {
            directorPresentation = null;
            directorPresentationRevision = null;
        }
        var ordered = directorPresentation == null ? brief.Encounters :
            SimulationCore.ReadDirectorPresentation(brief, directorPresentation);
        foreach (var encounter in ordered.Take(VisibleDirectorEncounters))
        {
            var title = Output(directorPanel);
            title.Text = encounter.Title;
            title.AddThemeFontSizeOverride("font_size", 18);
            Output(directorPanel).Text = encounter.Summary + "\nEvidence: " +
                string.Join("\n", encounter.EvidenceIds.Select(id => facts[id].Text));
            foreach (var choice in encounter.Choices)
            {
                if (choice.Preview != null) Output(directorPanel).Text = "Projected immediate effect: " + choice.Preview;
                Button(directorPanel, choice.Label, () =>
                    Core.ExecuteDirectorChoice(brief.Revision, encounter.Id, choice.Id));
            }
            foreach (string arcId in encounter.RelatedArcIds ?? Array.Empty<string>())
            {
                var arc = brief.ArcReferences!.Single(a => a.Id == arcId);
                Button(directorPanel, "Open history: " + arc.Title, () =>
                {
                    int index = Array.FindIndex(narrativeArcs, a => a.Id == arcId);
                    if (index < 0) throw new InvalidOperationException("Archive changed; refresh the briefing.");
                    arcChoice.Select(index);
                    ShowArc();
                });
            }
            directorPanel.AddChild(new HSeparator());
        }
        if (brief.Encounters.Length > VisibleDirectorEncounters)
            Output(directorPanel).Text = $"Showing {VisibleDirectorEncounters} of {brief.Encounters.Length} prioritized encounters. All records remain in the simulation and chronicle.";
    }

    private void RefreshSettlements(WorldState s)
    {
        var c = s.Campaign!;
        settlements.Text = string.Join("\n\n", c.Settlements.Select(p =>
        {
            if (p.Industry is not { } i) return p.Name + " | Static market";
            string shortages = string.Join(", ", Enum.GetValues<Cargo>().Where(k => (i.ShortageMask & (1 << (int)k)) != 0));
            string stock = string.Join(" | ", Enum.GetValues<Cargo>().Select(k =>
                $"{k} {p.Stock.Get(k) / 1000.0:F0} kg"));
            string civic = p.Governance is { } g
                ? $"\n{g.Charter} | {g.Policy} | Public confidence {g.Confidence}/100{(g.ConfidenceEmergency ? " (crisis)" : "")} | Ship reputation {g.ShipReputation:+0;-0;0}"
                : "";
            if (p.Demographics is { } demo)
                civic += $"\nDemographics: housing {i.Population}/{demo.HousingCapacity} | Working adults {SimulationCore.WorkingPopulation(p)} | Skilled {SimulationCore.SkilledPopulation(p)} | Births {demo.Births} | Deaths {demo.Deaths} | Emigrants {demo.Emigrants}" +
                    $" | Age cohorts: {string.Join(", ", demo.Cohorts.Select(x => $"{x.Age}: {x.Count}"))}";
            if (p.Works is { } works)
            {
                civic += $"\nPublic works: {works.Projects.Count(x => x.CompletedSecond != null)} completed | Training seats/year {SimulationCore.AnnualTrainingCapacity(p)}";
                foreach (var project in works.Projects.TakeLast(4))
                    civic += $" | {project.Kind}: {project.DaysWorked}/{SimulationCore.PublicWorkSpecification(project.Kind).Days} days" +
                        (project.CompletedSecond != null ? " (complete)" : SimulationCore.ConstructionWorkers(p) == 0 ? " (stalled)" : " (building)");
            }
            if (p.Research is { } research)
                civic += "\nTechnology: " + string.Join(" | ", research.Knowledge.Select(k =>
                    $"{k.Technology}: {(k.InstalledSecond != null ? "Installed" : k.KnownSecond != null ? "Known" : k.ResearchDays + "/" + SimulationCore.ResearchSpecification(k.Technology).RequiredDays * research.ResearchScale + " days")}"));
            return $"{p.Name} | Population {i.Population} | {i.DaysOperated} operating days | Treasury {p.Credits}\n" +
                $"Unmet demand today: {(shortages.Length == 0 ? "none" : shortages)}\n{stock}{civic}";
        }));
        if (c.Relations is { Length: > 0 })
            settlements.Text += "\n\nDIPLOMATIC RELATIONS\n" + string.Join("\n", c.Relations.Select(r =>
                $"{r.FirstPortId} / {r.SecondPortId}: {SimulationCore.RelationStatus(r.Standing)} ({r.Standing:+0;-0;0})"));
        if (c.Freight != null)
            settlements.Text += "\n\nINDEPENDENT FREIGHT\n" + (c.Freight.Length == 0 ? "No vessels constructed yet." :
                string.Join("\n", c.Freight.Select(v => $"{v.Id} | Owner {v.OwnerPort} | {v.Stage} | Port {v.PortId} | Completed trips {v.CompletedTrips}" +
                    (v.Trip is { } trip ? $" | {v.CargoGrams / 1000.0:F1} kg {trip.Cargo} to {trip.Destination} | Fuel {v.FuelGrams / 1000.0:F1} kg | Departure day {trip.DepartureSecond / 86400.0:F2} | Arrival day {trip.ArrivalSecond / 86400.0:F2}" : ""))));
        if (c.Enterprises != null)
            settlements.Text += "\n\nCOMMERCIAL ENTERPRISES\n" + string.Join("\n", c.Enterprises.Select(f =>
                $"{f.HomePort} freight company | Cash {f.Credits} CR | Capital {f.CapitalCredits} | Revenue {f.Revenue} | Procurement {f.Procurement} | Construction {f.Construction} | Berth fees {f.BerthFees} | Salvage {f.LiquidationProceeds} | Escrow {(c.Freight ?? Array.Empty<FreightVessel>()).Where(v => v.OwnerPort == f.HomePort && v.Trip != null).Sum(v => (decimal)v.Trip!.PaidCredits)}"));
        if (c.Frontier is { } frontier)
        {
            settlements.Text += $"\n\nFRONTIER / {frontier.Site.Name}: {frontier.Stage}";
            if (frontier.Expedition is { } expedition)
                settlements.Text += $" | Sponsor {expedition.SponsorPort} | Settlers {expedition.Settlers} | Capital {expedition.Credits} CR | Reserved burn fuel {SimulationCore.ExpeditionFuelRemaining(frontier) / 1000.0:F1} kg | Departure day {expedition.DepartureSecond / 86400.0:F2} | Arrival day {expedition.ArrivalSecond / 86400.0:F2}";
        }
        offers = Core.DeliveryOffers();
        offerChoice.Clear();
        foreach (var o in offers)
            offerChoice.AddItem($"{o.PortId}: {o.Kilograms} kg {o.Cargo} | {o.RewardCredits} credits");
        if (offers.Length == 0) offerChoice.AddItem("No available remote requests");
        activeContracts = (c.Contracts ?? Array.Empty<DeliveryContract>()).Where(x => x.Status == ContractStatus.Accepted).ToArray();
        contractChoice.Clear();
        foreach (var x in activeContracts)
            contractChoice.AddItem($"{x.PortId}: {x.Kilograms} kg {x.Cargo} | {x.RewardCredits} credits");
        if (activeContracts.Length == 0) contractChoice.AddItem("No active contracts");
        deliveries.Text = string.Join("\n", activeContracts.Select(x =>
            $"{x.Id} | Deliver to {x.PortId} | {x.Kilograms} kg {x.Cargo} | Due day {x.DeadlineSecond / 86400} | Reward {x.RewardCredits} credits"));
    }

    private void AssignEngineer()
    {
        var engineer = Core.Snapshot().Crew.Where(c => c.LifeStage == LifeStage.Adult)
            .OrderByDescending(c => c.EngineeringSkill).ThenBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault();
        Core.OrderMaintenance(engineer?.Id);
    }

    private void Birth()
    {
        if (parent.Selected < 0 || parent.Selected >= parents.Length)
            throw new InvalidOperationException("Choose an adult parent.");
        Core.RegisterBirth("resident-" + (Core.Snapshot().History.Length + 1), childName.Text.Trim(), parents[parent.Selected]);
        childName.Text = "";
    }

    private void ExecuteLicense()
    {
        if (licenseChoice.Selected < 0 || licenseChoice.Selected >= licenseOffers.Length)
            throw new InvalidOperationException("Choose an eligible local license.");
        var offer = licenseOffers[licenseChoice.Selected];
        Core.LicenseTechnology(offer.Technology, offer.ShipPurchases);
    }

    private void AssignResearch()
    {
        if (researcherChoice.Selected < 0 || researcherChoice.Selected >= researchers.Length)
            throw new InvalidOperationException("Choose a qualified adult researcher.");
        Core.StartResearch((Technology)researchChoice.GetSelectedId(), researchers[researcherChoice.Selected]);
    }

    private void RefreshResearch(WorldState s)
    {
        string? previous = researcherChoice.Selected >= 0 && researcherChoice.Selected < researchers.Length
            ? researchers[researcherChoice.Selected] : null;
        researchers = s.Crew.Where(p => p.LifeStage == LifeStage.Adult && p.EngineeringSkill >= 60)
            .Select(p => p.Id).ToArray();
        researcherChoice.Clear();
        foreach (var id in researchers)
        {
            var p = s.Crew.Single(p => p.Id == id);
            researcherChoice.AddItem($"{p.Name} | Skill {p.EngineeringSkill} | Fatigue {p.Fatigue}");
        }
        if (researchers.Length > 0)
            researcherChoice.Select(Math.Max(0, Array.IndexOf(researchers, previous)));
        if (s.Research is not { } r)
        {
            researchStatus.Text = "Research unavailable in this legacy campaign.";
            return;
        }
        licenseOffers = Core.TechnologyLicenseOffers();
        licenseChoice.Clear();
        foreach (var offer in licenseOffers)
            licenseChoice.AddItem($"{(offer.ShipPurchases ? "Buy" : "Sell")} {offer.Technology} | {offer.Credits} CR");
        if (licenseOffers.Length == 0) licenseChoice.AddItem("No eligible local license");
        var report = Core.ResearchForecast();
        researchStatus.Text = $"Laboratory: {(r.LaboratoryBuilt ? "Built" : "Required")} | {report.Status} | Assigned: {report.ResearcherId ?? "none"} | Research power {report.AllocatedWatts} W";
        foreach (var entry in r.Knowledge)
        {
            var spec = SimulationCore.ResearchSpecification(entry.Technology);
            researchStatus.Text += FormattableString.Invariant(
                $"\n{entry.Technology}: {entry.ResearchSeconds / 86400.0:F1}/{spec.RequiredDays} research days | {spec.MaterialGramsPerDay} g/day | Install {spec.InstallationGrams / 1000} kg");
            if (spec.Prerequisite is Technology prerequisite) researchStatus.Text += $" | Requires {prerequisite}";
            if (entry.DiscoveredSecond != null) researchStatus.Text += entry.LicensedFrom == null ? " | Discovered" : " | Licensed from " + entry.LicensedFrom;
            if (entry.InstalledSecond != null) researchStatus.Text += SimulationCore.TechnologyOperational(s, entry.Technology)
                ? " | Operational" : " | Installed / capability suspended";
        }
    }

    private void Refresh()
    {
        var s = Core.Snapshot();
        var c = s.Campaign!;
        var e = s.Economy!;
        var f = Core.EconomyForecast();
        var port = c.Settlements.Single(p => p.Id == c.PortId);
        const decimal unitsPerKg = SimulationCore.SecondsPerDay * 1000m;
        var forecast = Core.Forecast();
        string status = c.Docked ? "Docked: " + port.Name :
            $"{s.Stage}: {port.Name} -> {c.Settlements.Single(p => p.Id == s.Voyage!.Destination).Name}";
        overview.Text = FormattableString.Invariant(
            $"Day {s.Second / 86400.0:F2} | {status} | Credits {c.Credits}\nWet mass {SimulationCore.CampaignWetMass(s) / 1000m:F1}/{c.MaximumWetMassGrams / 1000.0:F1} kg | Fuel {s.FuelGrams / 1000.0:F1}/{c.FuelCapacityGrams / 1000.0:F1} kg\nFood {s.FoodGrams / 1000m:F1} kg | Water {s.WaterGrams / 1000m:F1} kg | Precursors {e.PrecursorUnits / unitsPerKg:F1} kg | Materials {e.MaterialUnits / unitsPerKg:F1} kg | Parts {e.PartsUnits / unitsPerKg:F1} kg\nPower {f.GenerationWatts} W | {e.Policy} | Food {f.FoodProduction / 1000.0:F1} kg/day | Water loss {(f.WaterDemand - f.WaterRecovery) / 1000.0:F2} kg/day | Recycler {s.Maintenance!.ConditionBasisPoints / 100.0:F1}%\nSupply runway {forecast.SecondsUntilShortage / 86400.0:F1} days at current rates | Shortage {s.Blocked}");
        string? selected = destination.Selected >= 0 && destination.Selected < destinations.Length ? destinations[destination.Selected] : null;
        destinations = c.Settlements.Where(p => p.Id != c.PortId).Select(p => p.Id).ToArray();
        destination.Clear();
        foreach (string id in destinations) destination.AddItem(c.Settlements.Single(p => p.Id == id).Name);
        destination.Select(Math.Max(0, Array.IndexOf(destinations, selected)));
        plot.UpdateVoyage(new MissionSimulation(Core));
        if (c.Docked) Preview();
        else if (s.Voyage is { } leg)
            route.Text = FormattableString.Invariant($"Committed transfer: departure day {leg.DepartureSecond / 86400.0:F2} | arrival day {leg.ArrivalSecond / 86400.0:F2} | Planned burn {(leg.DepartureFuelGrams + leg.ArrivalFuelGrams) / 1000.0:F1} kg");
        market.Text = c.Docked ? $"Treasury: {port.Credits} credits\n" + string.Join("\n", Enum.GetValues<Cargo>().Select(k =>
            $"{k}: {port.Stock.Get(k) / 1000.0:F1} kg available | Buy {Core.QuoteMarket(k, true)} / Sell {Core.QuoteMarket(k, false)} CR/kg")) : "Market unavailable until docking.";
        RefreshSettlements(s);
        RefreshResearch(s);
        RefreshDirector();
        RefreshArcs();
        crew.Text = $"Residents {s.Crew.Count(p => p.IsAlive)}/{s.LifeCycles!.PopulationCapacity}\n" +
            string.Join("\n", s.Crew.Select(p => $"{p.Name} | Generation {p.Generation + 1} | {p.LifeStage} | Age {p.AgeYearsAt(s.Second)} | Engineering {p.EngineeringSkill}/100 | {p.LastActivity}" +
                (p.Agency is { } a ? $" | Ambition {a.Ambition} | Trust {a.CaptainTrust:+0;-0;0} | Projects {a.CompletedProjects} ({a.ProjectProgress}/30 days) | Concern {a.Concern} | Protected rest {a.ProtectedRestDays} shifts" : "")));
        if (s.Associations is { Length: > 0 })
            crew.Text += "\n\nCREW ASSOCIATIONS\n" + string.Join("\n", s.Associations.Where(a => a.EndedSecond == null).Select(a =>
                $"{a.Issue}: {a.Petition} | Supporters: {string.Join(", ", a.Supporters.Select(id => s.Crew.Single(p => p.Id == id).Name))} | Historical participants {a.Participants.Length}"));
        if (s.Constitution is { } constitution)
        {
            crew.Text += $"\n\nSHIP CONSTITUTION\nCompulsory rest: {(constitution.CompulsoryRest ? "Ratified" : "Not ratified")} | Ration safeguard: {(constitution.RationSafeguard ? "Ratified" : "Not ratified")}";
            crew.Text += $"\nNormal-ration food runway: {Core.NormalRationFoodRunway() / 86400.0:F1} days";
            foreach (var ballot in constitution.Ballots!.TakeLast(5))
                crew.Text += $"\n{ballot.Amendment}: {ballot.Status} | Vote day {ballot.ClosesSecond / 86400}" +
                    (ballot.Votes == null ? "" : $" | {ballot.Votes.Count(v => v.Support)}/{ballot.Votes.Length} support");
        }
        parents = s.Crew.Where(p => p.LifeStage == LifeStage.Adult).Select(p => p.Id).ToArray();
        parent.Clear();
        foreach (string id in parents) parent.AddItem(s.Crew.Single(p => p.Id == id).Name);
        history.Text = "CAMPAIGN CHRONICLE\n" + string.Join("\n", s.History.Where(h =>
            h.Kind is HistoryKind.CampaignStarted or HistoryKind.VoyageScheduled or HistoryKind.Departed or HistoryKind.Arrived
                or HistoryKind.SettlementDocked or HistoryKind.CargoTraded or HistoryKind.InfrastructureBuilt or HistoryKind.CrewBorn
                or HistoryKind.EngineeringSuccession or HistoryKind.SuppliesExhausted or HistoryKind.SettlementShortage
                or HistoryKind.SettlementRecovery or HistoryKind.ContractAccepted or HistoryKind.ContractDelivered or HistoryKind.ContractExpired
                or HistoryKind.SettlementPolicyChanged or HistoryKind.ConfidenceCrisis or HistoryKind.ConfidenceRecovered
                or HistoryKind.DiplomaticRelationsChanged or HistoryKind.ShipReputationChanged or HistoryKind.DirectorDecision
                or HistoryKind.AssociationFormed or HistoryKind.AssociationPetitionResponded or HistoryKind.AssociationPetitionOutcome or HistoryKind.AssociationEnded or HistoryKind.CharterBallotOpened or HistoryKind.CharterBallotResolved or HistoryKind.CharterRestEnforced or HistoryKind.CharterRationsEnforced or HistoryKind.LaboratoryBuilt or HistoryKind.ResearchAssigned or HistoryKind.ResearchPaused or HistoryKind.TechnologyDiscovered or HistoryKind.TechnologyInstalled).TakeLast(24).Select(h =>
                    $"Day {h.Second / 86400.0:F1} | {h.Kind}: {h.Detail}"));
    }

    private void RunSmoke()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tbd-campaign-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var start = Core.Snapshot();
            Core.BuildInfrastructure(Infrastructure.SolarArray);
            Core.RegisterBirth("child", "Rowan", "b");
            Core.TradeCargo(Cargo.Propellant, 8000);
            var briefing = Core.GetDirectorBrief();
            Core.ExecuteDirectorChoice(briefing.Revision, "offer:mars:Water", "accept");
            string contractId = Core.Snapshot().Campaign!.Contracts!.Single().Id;
            navigation.Depart("mars");
            var outward = Core.Snapshot().Voyage!;
            Core.AdvanceTo(outward.DepartureSecond + (outward.ArrivalSecond - outward.DepartureSecond) / 2);
            Core.Save(path);
            navigation = new CampaignNavigation(SimulationCore.Load(path));
            Core.AdvanceTo(outward.ArrivalSecond);
            Core.DockAtArrival();
            var arrivalBrief = Core.GetDirectorBrief();
            Core.ExecuteDirectorChoice(arrivalBrief.Revision, "contract:" + contractId, "deliver");
            Core.TradeCargo(Cargo.Propellant, 10000);
            long materialBefore = Core.Snapshot().Campaign!.Settlements.Single(s => s.Id == "mars").Stock.Material;
            Core.TradeCargo(Cargo.Material, 100);
            if (Core.Snapshot().Campaign!.Settlements.Single(s => s.Id == "mars").Stock.Material != materialBefore - 100000)
                throw new InvalidOperationException("Market trade failed.");
            Core.TradeCargo(Cargo.Water, 1000);
            navigation.Depart("earth");
            Core.AdvanceTo(Core.Snapshot().Voyage!.ArrivalSecond);
            Core.DockAtArrival();
            var end = Core.Snapshot();
            if (end.Campaign!.PortId != "earth" || end.Crew.Length != 5 ||
                end.History.Count(h => h.Kind == HistoryKind.SettlementDocked) != 2 ||
                end.Economy!.Design.GenerationWatts != start.Economy!.Design.GenerationWatts + 500 ||
                end.Campaign.Contracts!.Single(x => x.Id == contractId).Status != ContractStatus.Delivered ||
                end.Campaign.Settlements.Any(s => s.Industry!.DaysOperated <= 0) ||
                end.Campaign.Settlements.Single(s => s.Id == "mars").Governance!.ShipReputation != 10 ||
                end.Campaign.Relations is not { Length: 1 } ||
                end.History.Count(h => h.Kind == HistoryKind.DirectorDecision) != 2)
                throw new InvalidOperationException("Campaign continuity failed.");
            Refresh();
            var deliveredArc = narrativeArcs.Single(a => a.Id == "delivery:" + contractId);
            if (deliveredArc.Status != NarrativeArcStatus.Completed || deliveredArc.Milestones.Length != 2 ||
                !narrativeArcs.Single(a => a.Id == "life:child").RelatedArcIds.Contains("life:b"))
                throw new InvalidOperationException("Narrative archive continuity failed.");
            arcChoice.Select(Array.FindIndex(narrativeArcs, a => a.Id == deliveredArc.Id));
            ShowArc();
            if (!arcDetail.Text.Contains("ContractDelivered"))
                throw new InvalidOperationException("Narrative archive presentation failed.");
            // Verify a real individual petition, its validated response and history.
            var agencyTest = CampaignScenario.Create();
            navigation = agencyTest;
            Core.OrderMaintenance("a");
            Core.AdvanceTo(5 * SimulationCore.SecondsPerDay);
            var petition = Core.GetDirectorBrief();
            Core.ExecuteDirectorChoice(petition.Revision, "concern:a", "rest");
            Core.AdvanceTo(13 * SimulationCore.SecondsPerDay);
            var recovered = Core.Snapshot().Crew.Single(p => p.Id == "a");
            if (recovered.Agency!.Concern != CrewConcern.None ||
                recovered.Agency.OverworkedDays != 3 || recovered.Agency.CaptainTrust <= 0)
                throw new InvalidOperationException("Crew agency recovery failed.");
            Refresh();
            if (!crew.Text.Contains("Ambition") ||
                !narrativeArcs.Single(a => a.Id == "life:a").Milestones.Any(m => m.Text.Contains("CrewRestGranted")))
                throw new InvalidOperationException("Crew agency presentation failed.");
            navigation = CampaignScenario.Create();
            Core.SetRations(RationPolicy.Reduced);
            Core.AdvanceTo(7 * SimulationCore.SecondsPerDay);
            var collective = Core.Snapshot().Associations!.Single(a => a.Issue == CrewConcern.Rations);
            Refresh();
            if (!crew.Text.Contains("CREW ASSOCIATIONS") || collective.Supporters.Length != 4)
                throw new InvalidOperationException("Collective agency presentation failed.");
            var groupBrief = Core.GetDirectorBrief();
            Core.ExecuteDirectorChoice(groupBrief.Revision, "association:" + collective.Id, "accept");
            Core.Save(path);
            navigation = new CampaignNavigation(SimulationCore.Load(path));
            Core.AdvanceTo(14 * SimulationCore.SecondsPerDay);
            Refresh();
            var resolvedGroup = Core.Snapshot().Associations!.Single(a => a.Id == collective.Id);
            if (resolvedGroup.Petition != PetitionStatus.Fulfilled || resolvedGroup.Participants.Length != 4 ||
                narrativeArcs.Single(a => a.Id == "association:" + collective.Id).Status != NarrativeArcStatus.Completed)
                throw new InvalidOperationException("Collective petition continuity failed.");
            var constitution = Core.Snapshot().Constitution!;
            if (!constitution.RationSafeguard || constitution.Ballots!.Single().Status != BallotStatus.Ratified ||
                !crew.Text.Contains("SHIP CONSTITUTION") ||
                !narrativeArcs.Any(a => a.Kind == NarrativeArcKind.CharterBallot && a.Status == NarrativeArcStatus.Completed))
                throw new InvalidOperationException("Constitutional evolution failed.");
            bool prohibited = false;
            try { Core.SetRations(RationPolicy.Reduced); }
            catch (InvalidOperationException) { prohibited = true; }
            if (!prohibited) throw new InvalidOperationException("Charter did not bind captain.");
            navigation = CampaignScenario.Create();
            Core.OrderMaintenance("b");
            Core.BuildLaboratory();
            Core.StartResearch(Technology.PrecisionFabrication, "a");
            Core.AdvanceTo(15 * SimulationCore.SecondsPerDay);
            Core.Save(path);
            navigation = new CampaignNavigation(SimulationCore.Load(path));
            Core.AdvanceTo(30 * SimulationCore.SecondsPerDay);
            Core.InstallTechnology(Technology.PrecisionFabrication);
            Refresh();
            if (!SimulationCore.TechnologyOperational(Core.Snapshot(), Technology.PrecisionFabrication) ||
                !researchStatus.Text.Contains("Operational"))
                throw new InvalidOperationException("Research continuity or presentation failed.");
            navigation = CampaignScenario.Create();
            Core.AdvanceTo(180 * SimulationCore.SecondsPerDay);
            var stationDiscovery = Core.Snapshot().Campaign!.Settlements.Single(p => p.Id == "earth").Research!.Knowledge[0];
            if (stationDiscovery.KnownSecond == null) throw new InvalidOperationException("Autonomous station research failed.");
            Core.LicenseTechnology(Technology.PrecisionFabrication, true);
            Core.Save(path);
            navigation = new CampaignNavigation(SimulationCore.Load(path));
            Refresh();
            if (Core.Snapshot().Research!.Knowledge[0].LicensedFrom != "earth" ||
                !researchStatus.Text.Contains("Licensed from earth") ||
                !narrativeArcs.Any(a => a.Id == "station-tech:earth:PrecisionFabrication"))
                throw new InvalidOperationException("Technology exchange presentation or persistence failed.");
            navigation = CampaignScenario.Create();
            Core.AdvanceTo(SimulationCore.SecondsPerDay);
            var freightState = Core.Snapshot();
            var vessel = freightState.Campaign!.Freight!.Single(v => v.OwnerPort == "earth");
            var trip = vessel.Trip ?? throw new InvalidOperationException("No autonomous shipment booked.");
            var origin = freightState.Campaign.Settlements.Single(p => p.Id == trip.Origin);
            var target = freightState.Campaign.Settlements.Single(p => p.Id == trip.Destination);
            double AngleAt(Settlement p, long epoch)
            {
                double rate = Math.Sqrt(SimulationCore.SolarMu / p.RadiusKm) / p.RadiusKm;
                return p.EpochAngle + rate * (epoch % (2 * Math.PI / rate));
            }
            var parameters = new TransferParameters(origin.RadiusKm, target.RadiusKm, SimulationCore.SolarMu,
                AngleAt(origin, trip.BookedSecond), AngleAt(target, trip.BookedSecond),
                SimulationCore.FreightDryGrams + trip.InitialGrams + trip.InitialFuelGrams, SimulationCore.FreightIsp);
            var analytic = OrbitalMechanics.OrbitPlanner.PlanCircularTransfer(parameters.OriginRadiusKm,
                parameters.DestinationRadiusKm, parameters.CentralMu, parameters.OriginAngle, parameters.DestinationAngle);
            var burns = MissionSimulation.Burns(parameters, analytic);
            if (trip.DepartureSecond - trip.BookedSecond != (long)Math.Ceiling(analytic.WaitSeconds) ||
                trip.ArrivalSecond - trip.DepartureSecond != (long)Math.Ceiling(analytic.FlightSeconds) ||
                trip.DepartureFuelGrams != burns.departure || trip.ArrivalFuelGrams != burns.arrival)
                throw new InvalidOperationException("Freight schedule differs from player orbital planner.");
            Core.AdvanceTo(trip.DepartureSecond + 1);
            Core.Save(path);
            navigation = new CampaignNavigation(SimulationCore.Load(path));
            Core.AdvanceTo(trip.ArrivalSecond);
            Refresh();
            if (Core.Snapshot().Campaign!.Freight!.Single(v => v.Id == vessel.Id).CompletedTrips != 1 ||
                !settlements.Text.Contains("INDEPENDENT FREIGHT") || !settlements.Text.Contains("COMMERCIAL ENTERPRISES") ||
                Core.Snapshot().Campaign!.Enterprises!.Single(f => f.HomePort == vessel.OwnerPort).Revenue != trip.PaidCredits ||
                !narrativeArcs.Single(a => a.Id == "fleet:" + vessel.Id).Milestones.Any(m => m.Text.Contains("FreightDelivered")))
                throw new InvalidOperationException("Independent freight continuity or presentation failed.");
            navigation = CampaignScenario.Create();
            // Construction competes for the same skilled labor as research.
            // Colonization need not occur by the old fixed day-600 deadline.
            for (int day = 30; day <= 1200 && Core.Snapshot().Campaign!.Frontier!.Expedition == null; day += 30)
                Core.AdvanceTo(day * SimulationCore.SecondsPerDay);
            var expedition = Core.Snapshot().Campaign!.Frontier!.Expedition ??
                throw new InvalidOperationException("No frontier expedition commissioned in production campaign.");
            if (Core.Snapshot().Campaign!.Settlements.Length != 2)
                throw new InvalidOperationException("Frontier port exists before arrival.");
            Core.AdvanceTo(expedition.DepartureSecond + 1);
            Core.Save(path);
            navigation = new CampaignNavigation(SimulationCore.Load(path));
            Core.AdvanceTo(expedition.ArrivalSecond);
            Refresh();
            if (!destinations.Contains("ceres") || Core.Snapshot().Campaign!.Settlements.Length != 3 ||
                !settlements.Text.Contains("FRONTIER") ||
                !narrativeArcs.Any(a => a.Id == "colony:ceres" && a.Status == NarrativeArcStatus.Completed))
                throw new InvalidOperationException("Frontier founding or navigation presentation failed.");
            var founded = Core.Snapshot().Campaign!;
            var residents = founded.Settlements.Single(p => p.Id == "ceres");
            var sponsor = founded.Settlements.Single(p => p.Id == expedition.SponsorPort);
            if (residents.Demographics == null || sponsor.Demographics == null ||
                residents.Industry!.Population != expedition.Settlers ||
                SimulationCore.SkilledPopulation(residents) != 1 ||
                sponsor.Demographics.Emigrants != expedition.Settlers ||
                !settlements.Text.Contains("Demographics:") || !settlements.Text.Contains("Public works:") || residents.Works == null ||
                !narrativeArcs.Any(a => a.Id == "works:ceres") ||
                !narrativeArcs.Any(a => a.Id == "population:ceres"))
                throw new InvalidOperationException("Demographic frontier integration failed.");
            var frontierRoute = navigation.Preview("ceres");
            if (frontierRoute.FlightDays <= 0)
                throw new InvalidOperationException("New settlement is not navigable.");
            GD.Print("CAMPAIGN_SMOKE_PASSED");
            GetTree().Quit(0);
        }
        catch (Exception ex) { GD.PrintErr(ex); GetTree().Quit(1); }
        finally { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
    }
}
