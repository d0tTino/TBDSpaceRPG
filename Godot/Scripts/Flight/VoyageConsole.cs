using System;
using System.Linq;

using Godot;

using SpaceRpg.Simulation;

public partial class VoyageConsole : Control
{
    private const double Au = 149597870.7;
    private MissionSimulation? simulation;
    private SpinBox phase = null!, food = null!, water = null!, fuel = null!, mass = null!, isp = null!;
    private Label status = null!, history = null!, error = null!, crewStatus = null!, forecast = null!;
    private VoyagePlot plot = null!;
    private OptionButton maintenanceLead = null!, maintenanceAssistant = null!;
    private Label maintenanceStatus = null!;
    private string SavePath => ProjectSettings.GlobalizePath("user://voyage-save.json");

    public override void _Ready()
    {
        var scroll = new ScrollContainer();
        AddChild(scroll);
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(content);
        var title = new Label { Text = "TBD SPACE RPG / VOYAGE CONTROL" };
        title.AddThemeFontSizeOverride("font_size", 24);
        content.AddChild(title);
        content.AddChild(new Label { Text = "Earth to Mars | Six crew | Circular coplanar transfer" });
        AddButton(content, "Open crew history scenario", () => GetTree().ChangeSceneToFile("res://Scenes/CrewHistoryLab.tscn"));
        phase = Field(content, "Current Mars lead angle (degrees)", 0, 360, 0.01, 46);
        food = Field(content, "Food (tonnes)", 0, 100, 0.1, 4);
        water = Field(content, "Water (tonnes)", 0, 100, 0.1, 6);
        fuel = Field(content, "Propellant (tonnes)", 0, 500, 0.1, 75);
        mass = Field(content, "Initial wet mass (tonnes)", 1, 1000, 1, 100);
        isp = Field(content, "Specific impulse (seconds)", 50, 5000, 1, 450);
        AddButton(content, "Start new expedition (replaces unsaved voyage)", Start);
        var row = new HBoxContainer();
        content.AddChild(row);
        AddButton(row, "Advance 1 day", () => Advance(1));
        AddButton(row, "Advance 30 days", () => Advance(30));
        AddButton(row, "Next milestone", AdvanceMilestone);
        var rationControls = new HBoxContainer();
        content.AddChild(rationControls);
        AddButton(rationControls, "Normal food rations", () => Require().Core.SetRations(RationPolicy.Normal));
        AddButton(rationControls, "Reduced food rations", () => Require().Core.SetRations(RationPolicy.Reduced));
        content.AddChild(new Label { Text = "WATER RECYCLER / MAINTENANCE TEAM" });
        var assignment = new HBoxContainer();
        content.AddChild(assignment);
        assignment.AddChild(new Label { Text = "Lead" });
        maintenanceLead = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        assignment.AddChild(maintenanceLead);
        assignment.AddChild(new Label { Text = "Assistant" });
        maintenanceAssistant = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        assignment.AddChild(maintenanceAssistant);
        AddButton(content, "Issue captain orders", ApplyMaintenance);
        AddButton(content, "Delegate maintenance to crew", () => Require().Core.DelegateMaintenance());
        maintenanceStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(maintenanceStatus);
        var saves = new HBoxContainer();
        content.AddChild(saves);
        AddButton(saves, "Save voyage", () => Require().Core.Save(SavePath));
        AddButton(saves, "Load voyage", () => simulation = new MissionSimulation(SimulationCore.Load(SavePath)));
        AddButton(saves, "Grant test supplies (debug)", () => Require().Core.Resupply(1000000, 1000000, 0));
        error = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(error);
        status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(status);
        forecast = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(forecast);
        crewStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(crewStatus);
        plot = new VoyagePlot { CustomMinimumSize = new Vector2(320, 310), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        content.AddChild(plot);
        history = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        content.AddChild(history);
        Refresh();
        if (OS.GetCmdlineUserArgs().Contains("--voyage-smoke"))
            Callable.From(RunSmoke).CallDeferred();
    }

    private void RunSmoke()
    {
        string temporary = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "tbd-voyage-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Start();
            Advance(30);
            var before = Require().Core.Snapshot();
            if (before.Stage != VoyageStage.InFlight)
                throw new InvalidOperationException("Expected a voyage in flight.");
            Require().Core.Save(temporary);
            simulation = new MissionSimulation(SimulationCore.Load(temporary));
            if (Require().Core.Snapshot().Second != before.Second)
                throw new InvalidOperationException("Saved clock did not restore.");
            AdvanceMilestone();
            var after = Require().Core.Snapshot();
            if (after.Stage != VoyageStage.Arrived || after.Blocked != ResourceShortage.None)
                throw new InvalidOperationException("Default voyage did not arrive.");
            // A second expedition cannot arrive on normal food rations.
            food.Value = 2.4;
            Start();
            if (Require().Core.Forecast().FoodBalanceAtArrivalGrams >= 0)
                throw new InvalidOperationException("Expected a projected food shortage.");
            Require().Core.SetRations(RationPolicy.Reduced);
            if (Require().Core.Forecast().FoodBalanceAtArrivalGrams <= 0)
                throw new InvalidOperationException("Rationing should make the voyage viable.");
            Advance(30);
            var crew = Require().Core.Snapshot().Crew;
            if (crew[0].Morale <= crew[3].Morale)
                throw new InvalidOperationException("Expected distinct crew reactions to rationing.");
            Require().Core.Save(temporary);
            simulation = new MissionSimulation(SimulationCore.Load(temporary));
            if (Require().Core.Snapshot().Rations != RationPolicy.Reduced)
                throw new InvalidOperationException("Ration policy did not persist.");
            AdvanceMilestone();
            if (Require().Core.Snapshot().Stage != VoyageStage.Arrived)
                throw new InvalidOperationException("Rationed voyage did not arrive.");
            // Third expedition: deliberately neglect the recycler, then repair it.
            food.Value = 4;
            Start();
            Require().Core.AssignMaintenance(null);
            Advance(30);
            Advance(30);
            Advance(30);
            var neglected = Require().Core.Snapshot();
            if (neglected.Maintenance!.ConditionBasisPoints >= SimulationCore.DegradedThreshold)
                throw new InvalidOperationException("Expected recycler degradation.");
            Require().Core.AssignMaintenance("02", "05");
            Advance(30);
            var repaired = Require().Core.Snapshot();
            if (repaired.Maintenance!.ConditionBasisPoints < SimulationCore.DegradedThreshold ||
                repaired.Maintenance.Relationships.Single().SharedShifts != 30)
                throw new InvalidOperationException("Expected maintenance recovery and shared experience.");
            // Fourth expedition: delegate, save a working crew and override the roster.
            Start();
            Advance(30);
            var independent = Require().Core.Snapshot();
            if (independent.Maintenance!.Mode != CrewManagementMode.Autonomous ||
                independent.Crew.All(c => c.MaintenanceShifts == 0) ||
                independent.Crew.All(c => c.LastActivity == CrewActivity.Routine))
                throw new InvalidOperationException("Expected autonomous work and personal activity.");
            Require().Core.Save(temporary);
            simulation = new MissionSimulation(SimulationCore.Load(temporary));
            if (Require().Core.Snapshot().Maintenance!.Mode != CrewManagementMode.Autonomous)
                throw new InvalidOperationException("Autonomy did not survive save/load.");
            Require().Core.OrderMaintenance("06", "04");
            Advance(1);
            var orders = Require().Core.Snapshot();
            if (orders.Maintenance!.LeadId != "06" ||
                orders.Crew.Single(c => c.Id == "06").LastActivity != CrewActivity.Maintenance)
                throw new InvalidOperationException("Captain override not honored.");
            Require().Core.DelegateMaintenance();
            Advance(1);
            if (Require().Core.Snapshot().Maintenance!.Mode != CrewManagementMode.Autonomous)
                throw new InvalidOperationException("Unable to return to delegation.");
            Refresh();
            GD.Print("VOYAGE_SMOKE_PASSED");
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PrintErr(ex);
            GetTree().Quit(1);
        }
        finally
        {
            if (System.IO.File.Exists(temporary)) System.IO.File.Delete(temporary);
        }
    }

    private static SpinBox Field(VBoxContainer parent, string name, double min, double max,
        double step, double value)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = name, SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var field = new SpinBox
        {
            MinValue = min,
            MaxValue = max,
            Step = step,
            Value = value,
            CustomMinimumSize = new Vector2(120, 0)
        };
        row.AddChild(field);
        return field;
    }

    private void AddButton(Container parent, string text, Action action)
    {
        var button = new Button { Text = text };
        parent.AddChild(button);
        button.Pressed += () =>
        {
            try { action(); error.Text = ""; }
            catch (Exception ex) { error.Text = ex.Message; }
            Refresh();
        };
    }

    private MissionSimulation Require() => simulation ?? throw new InvalidOperationException("Start or load a voyage.");
    private static long Grams(double tonnes) => checked((long)Math.Round(tonnes * 1000000));

    private void Start()
    {
        const long year = 365 * SimulationCore.SecondsPerDay;
        var crew = new[]
        {
            new CrewMember("01", "Ada", "Captain", -38 * year, RationStressPerDay: 1, EngineeringSkill: 25, Priority: CrewPriority.Social),
            new CrewMember("02", "Morgan", "Engineer", -30 * year, EngineeringSkill: 85),
            new CrewMember("03", "Ilya", "Pilot", -29 * year, EngineeringSkill: 20),
            new CrewMember("04", "Rhea", "Medic", -33 * year, RationStressPerDay: 3, EngineeringSkill: 15, Priority: CrewPriority.Social),
            new CrewMember("05", "Sana", "Scientist", -27 * year, EngineeringSkill: 55, Priority: CrewPriority.Learning),
            new CrewMember("06", "Eli", "Communications", -26 * year, EngineeringSkill: 10, Priority: CrewPriority.Rest)
        };
        var next = new MissionSimulation(SimulationCore.Create(crew,
            new ConsumptionRates(1800, 3000), Grams(food.Value), Grams(water.Value), Grams(fuel.Value)));
        next.Schedule("Mars", new TransferParameters(Au, 1.523679 * Au, 132712440018, 0,
            phase.Value * Math.PI / 180, Grams(mass.Value), isp.Value));
        next.Core.DelegateMaintenance();
        simulation = next;
    }

    private void ApplyMaintenance()
    {
        var core = Require().Core;
        var crew = core.Snapshot().Crew;
        string? Selected(OptionButton choice) =>
            choice.Selected > 0 && choice.Selected <= crew.Length ? crew[choice.Selected - 1].Id : null;
        core.OrderMaintenance(Selected(maintenanceLead), Selected(maintenanceAssistant));
    }

    private void RefreshMaintenance(WorldState s)
    {
        var m = s.Maintenance;
        void Populate(OptionButton choice, string? current)
        {
            choice.Clear();
            choice.AddItem("Unassigned");
            int selected = 0;
            for (int i = 0; i < s.Crew.Length; i++)
            {
                var person = s.Crew[i];
                choice.AddItem($"{person.Name} ({person.EngineeringSkill})");
                if (person.Id == current) selected = i + 1;
            }
            choice.Select(selected);
        }
        Populate(maintenanceLead, m?.LeadId);
        Populate(maintenanceAssistant, m?.AssistantId);
        if (m == null)
        {
            maintenanceStatus.Text = "No maintenance program assigned.";
            return;
        }
        string recycler = m.ConditionBasisPoints < SimulationCore.DegradedThreshold
            ? "Degraded: +25% water consumption" : "Operational";
        string Name(string id) => s.Crew.First(c => c.Id == id).Name;
        maintenanceStatus.Text = FormattableString.Invariant(
            $"Management: {m.Mode} | Recycler condition: {m.ConditionBasisPoints / 100.0:F1}% | {recycler} | Shifts: {m.CompletedShifts}");
        if (m.Relationships.Length > 0)
            maintenanceStatus.Text += "\nWORKING RELATIONSHIPS\n" + string.Join("\n", m.Relationships.Select(pair =>
                $"{Name(pair.FirstId)} / {Name(pair.SecondId)}: trust {pair.Trust:+0;-0;0}, {pair.SharedShifts} shared shifts | affinity {pair.Affinity}, {pair.SocialDays} social days"));
    }

    private void Advance(int days)
    {
        var core = Require().Core;
        var state = core.Snapshot();
        if (state.Voyage == null) return;
        core.AdvanceTo(Math.Max(state.Second, Math.Min(state.Voyage.ArrivalSecond,
            checked(state.Second + days * SimulationCore.SecondsPerDay))));
    }

    private void AdvanceMilestone()
    {
        var core = Require().Core;
        var state = core.Snapshot();
        var voyage = state.Voyage;
        if (voyage == null || state.Stage == VoyageStage.Arrived) return;
        core.AdvanceTo(state.Stage == VoyageStage.Waiting ? voyage.DepartureSecond : voyage.ArrivalSecond);
    }

    private void Refresh()
    {
        if (simulation == null)
        {
            status.Text = "Configure supplies and start a voyage. The clock will pause if food or water runs out.";
            history.Text = "";
            return;
        }
        var s = simulation.Core.Snapshot();
        var v = s.Voyage!;
        status.Text = FormattableString.Invariant(
            $"Day {s.Second / 86400.0:F2} | {s.Stage} | Shortage: {s.Blocked}\nDeparture day {v.DepartureSecond / 86400.0:F2} | Arrival day {v.ArrivalSecond / 86400.0:F2}\nFood {s.FoodGrams / 1000000m:F3} t | Water {s.WaterGrams / 1000000m:F3} t | Fuel {s.FuelGrams / 1000000.0:F3} t\nCrew: {s.Crew.Length} | Departure burn {v.DepartureFuelGrams / 1000000.0:F3} t | Arrival burn {v.ArrivalFuelGrams / 1000000.0:F3} t");
        var projection = simulation.Core.Forecast();
        forecast.Text = FormattableString.Invariant(
            $"Rations: {s.Rations} | Supply runway: {projection.SecondsUntilShortage / 86400.0:F1} days ({projection.LimitingSupply})\nProjected arrival balance (current rates): food {projection.FoodBalanceAtArrivalGrams / 1000000:F3} t; water {projection.WaterBalanceAtArrivalGrams / 1000000:F3} t");
        crewStatus.Text = "CREW CONDITION / MORALE\n" + string.Join("\n", s.Crew.Select(member =>
            FormattableString.Invariant($"{member.Name} | {member.Role} | {member.Morale:F1}/100 morale | engineering {member.EngineeringSkill}/100 | {member.MaintenanceShifts} shifts | {member.Priority} | {member.LastActivity} | fatigue {member.Fatigue}/100")));
        RefreshMaintenance(s);
        plot.UpdateVoyage(simulation);
        history.Text = "MISSION HISTORY\n" + string.Join("\n", s.History.TakeLast(12)
            .Select(e => FormattableString.Invariant($"Day {e.Second / 86400.0:F2}  {e.Kind}: {e.Detail}")));
    }
}
