using System;
using System.Linq;

using Godot;

using SpaceRpg.Simulation;

public partial class HabitatEconomyConsole : Control
{
    private SimulationCore core = null!;
    private Label dashboard = null!, chronicle = null!, error = null!;
    private LineEdit childName = null!;
    private OptionButton parentChoice = null!;
    private string[] parentIds = Array.Empty<string>();
    private string SavePath => ProjectSettings.GlobalizePath("user://habitat-economy.json");

    public override void _Ready()
    {
        var scroll = new ScrollContainer();
        AddChild(scroll);
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(content);
        var title = new Label { Text = "TBD SPACE RPG / HABITAT ECONOMY" };
        title.AddThemeFontSizeOverride("font_size", 24);
        content.AddChild(title);
        content.AddChild(new Label
        {
            Text = "Finite feedstocks | Regenerative water system | Shared power and labor",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
        var time = new HBoxContainer();
        content.AddChild(time);
        AddButton(time, "Advance 1 day", () => Advance(1));
        AddButton(time, "Advance 30 days", () => Advance(30));
        AddButton(time, "Advance 1 year", () => Advance(365));
        var power = new HBoxContainer();
        content.AddChild(power);
        AddButton(power, "Water first", () => core.SetPowerPolicy(PowerPolicy.WaterFirst));
        AddButton(power, "Food first", () => core.SetPowerPolicy(PowerPolicy.FoodFirst));
        AddButton(power, "Workshop first", () => core.SetPowerPolicy(PowerPolicy.ManufacturingFirst));
        content.AddChild(new Label { Text = "CONSTRUCTION / MATERIAL COST" });
        var builds = new GridContainer { Columns = 2 };
        content.AddChild(builds);
        AddButton(builds, "Solar +500 W / 50 kg", () => core.BuildInfrastructure(Infrastructure.SolarArray));
        AddButton(builds, "Hydroponics +1 kg/day / 40 kg", () => core.BuildInfrastructure(Infrastructure.Hydroponics));
        AddButton(builds, "Recycler +5 points / 30 kg", () => core.BuildInfrastructure(Infrastructure.Recycler));
        AddButton(builds, "Workshop +100 g/day / 40 kg", () => core.BuildInfrastructure(Infrastructure.Workshop));
        AddButton(builds, "Storage expansion / 20 kg", () => core.BuildInfrastructure(Infrastructure.Storage));
        AddButton(builds, "Housing +2 / 80 kg", () => core.BuildInfrastructure(Infrastructure.Housing));
        AddButton(content, "Delegate maintenance", () => core.DelegateMaintenance());
        AddButton(content, "Reserve one engineer for maintenance", AssignEngineer);
        content.AddChild(new Label { Text = "POPULATION / REGISTER BIRTH" });
        parentChoice = new OptionButton();
        content.AddChild(parentChoice);
        childName = new LineEdit { PlaceholderText = "New resident name" };
        content.AddChild(childName);
        AddButton(content, "Register child", Birth);
        var saves = new HBoxContainer();
        content.AddChild(saves);
        AddButton(saves, "Save economy", () => core.Save(SavePath));
        AddButton(saves, "Load economy", Load);
        AddButton(saves, "Reset scenario", Start);
        AddButton(content, "Return to crew history", () => GetTree().ChangeSceneToFile("res://Scenes/CrewHistoryLab.tscn"));
        error = Output(content);
        dashboard = Output(content);
        chronicle = Output(content);
        Start();
        Refresh();
        if (OS.GetCmdlineUserArgs().Contains("--habitat-economy-smoke"))
            Callable.From(RunSmoke).CallDeferred();
    }

    private static Label Output(VBoxContainer parent)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        parent.AddChild(label);
        return label;
    }

    private void AddButton(Container parent, string title, Action action)
    {
        var button = new Button { Text = title };
        parent.AddChild(button);
        button.Pressed += () =>
        {
            try
            {
                action();
                error.Text = "";
                Refresh();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
    }

    private void Start()
    {
        const long year = SimulationCore.SecondsPerYear;
        var next = SimulationCore.Create(new[]
        {
            new CrewMember("a", "Morgan", "Engineer", -30 * year, EngineeringSkill: 90),
            new CrewMember("b", "Sana", "Grower", -25 * year, EngineeringSkill: 10),
            new CrewMember("c", "Ilya", "Technician", -25 * year, EngineeringSkill: 10),
            new CrewMember("d", "Rhea", "Medic", -25 * year, EngineeringSkill: 10)
        }, new ConsumptionRates(1000, 2000), 10000, 5000000, 0);
        next.EnableLifeCycles(populationCapacity: 4);
        next.AssignMaintenance("a");
        next.EnableEconomy(new EconomyDesign(2300, 500, 1000, 800, 500, 6000, 90, 200,
            100000, 10000000, 10000), 30000000, 1000000, 1000);
        core = next;
    }

    private void Load()
    {
        var candidate = SimulationCore.Load(SavePath);
        if (candidate.Snapshot().Economy == null)
            throw new InvalidOperationException("This save has no economy.");
        core = candidate;
    }

    private void Advance(int days) =>
        core.AdvanceTo(checked(core.Snapshot().Second + days * SimulationCore.SecondsPerDay));

    private void AssignEngineer()
    {
        var engineer = core.Snapshot().Crew.Where(c => c.LifeStage == LifeStage.Adult)
            .OrderByDescending(c => c.EngineeringSkill).ThenBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault();
        core.OrderMaintenance(engineer?.Id);
    }

    private void Birth()
    {
        if (parentChoice.Selected < 1 || parentChoice.Selected > parentIds.Length)
            throw new InvalidOperationException("Choose a parent.");
        core.RegisterBirth("resident-" + (core.Snapshot().History.Length + 1),
            childName.Text.Trim(), parentIds[parentChoice.Selected - 1]);
        childName.Text = "";
    }

    private void Refresh()
    {
        var s = core.Snapshot();
        var e = s.Economy!;
        var f = core.EconomyForecast();
        var forecast = core.Forecast();
        const double unitsPerKg = SimulationCore.SecondsPerDay * 1000.0;
        string runway = forecast.SecondsUntilShortage == long.MaxValue ? "unlimited at current rates" :
            FormattableString.Invariant($"{forecast.SecondsUntilShortage / 86400.0:F1} days ({forecast.LimitingSupply})");
        dashboard.Text = FormattableString.Invariant(
            $"YEAR {s.Second / (double)SimulationCore.SecondsPerYear:F2} | Population {s.Crew.Count(c => c.IsAlive)}/{s.LifeCycles!.PopulationCapacity} | Operators {f.AdultOperators} | Shortage {s.Blocked}\nPower {f.GenerationWatts} W | {e.Policy} | Essential {f.EssentialWatts}/{e.Design.EssentialWatts} W | Food {f.FoodWatts}/{e.Design.FoodWatts} W | Water {f.RecyclerWatts}/{e.Design.RecyclerWatts} W | Workshop {f.WorkshopWatts}/{e.Design.WorkshopWatts} W\nFood {s.FoodGrams / 1000m:F2}/{e.Design.FoodCapacityGrams / 1000.0:F1} kg | Nominal production {f.FoodProduction / 1000.0:F2} kg/day | Demand {f.FoodDemand / 1000.0:F2} kg/day\nWater {s.WaterGrams / 1000m:F2}/{e.Design.WaterCapacityGrams / 1000.0:F1} kg | Recovered {f.WaterRecovery / 1000.0:F2} kg/day | Net loss {(f.WaterDemand - f.WaterRecovery) / 1000.0:F2} kg/day\nPrecursors {e.PrecursorUnits / unitsPerKg:F2} kg | Construction/Workshop material {e.MaterialUnits / unitsPerKg:F2} kg | Parts {e.PartsUnits / unitsPerKg:F2} kg\nRecycler condition {s.Maintenance!.ConditionBasisPoints / 100.0:F2}% | Workshop throughput {f.PartsProduction} g/day | Parts used {e.PartsUsedUnits / (decimal)unitsPerKg:F2} kg\nSupply runway (current rates): {runway}");
        parentIds = s.Crew.Where(c => c.LifeStage == LifeStage.Adult).Select(c => c.Id).ToArray();
        parentChoice.Clear();
        parentChoice.AddItem("Select parent");
        foreach (string id in parentIds) parentChoice.AddItem(s.Crew.Single(c => c.Id == id).Name);
        parentChoice.Select(0);
        chronicle.Text = "INFRASTRUCTURE & POPULATION HISTORY\n" + string.Join("\n", s.History
            .Where(h => h.Kind is HistoryKind.InfrastructureBuilt or HistoryKind.PowerPolicyChanged or
                HistoryKind.CrewBorn or HistoryKind.SystemDegraded or HistoryKind.SystemRestored or
                HistoryKind.SuppliesExhausted or HistoryKind.EngineeringSuccession)
            .TakeLast(20).Select(h => FormattableString.Invariant(
                $"Day {h.Second / 86400.0:F1} | {h.Kind}: {h.Detail}")));
    }

    private void RunSmoke()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tbd-economy-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            core.BuildInfrastructure(Infrastructure.SolarArray);
            core.BuildInfrastructure(Infrastructure.SolarArray);
            core.BuildInfrastructure(Infrastructure.Housing);
            core.RegisterBirth("new", "Rowan", "b");
            Advance(365);
            var before = core.Snapshot();
            if (before.Second != SimulationCore.SecondsPerYear || before.Blocked != ResourceShortage.None ||
                before.Economy!.FoodProducedUnits <= 0 || before.Economy.PartsProducedUnits <= 0)
                throw new InvalidOperationException("Habitat production failed.");
            core.Save(path);
            core = SimulationCore.Load(path);
            Advance(365);
            if (core.Snapshot().Second != 2 * SimulationCore.SecondsPerYear || core.Snapshot().Crew.Length != 5)
                throw new InvalidOperationException("Habitat save/reload failed.");
            Refresh();
            GD.Print("HABITAT_ECONOMY_SMOKE_PASSED");
            GetTree().Quit(0);
        }
        catch (Exception ex)
        {
            GD.PrintErr(ex);
            GetTree().Quit(1);
        }
        finally
        {
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        }
    }
}
