using System;
using System.Linq;

using Godot;

using SpaceRpg.Simulation;

public partial class CrewHistoryConsole : Control
{
    private SimulationCore core = null!;
    private Label overview = null!, roster = null!, chronicle = null!, error = null!;
    private LineEdit childName = null!;
    private OptionButton parentOne = null!, parentTwo = null!;
    private string[] parentIds = Array.Empty<string>();
    private string SavePath => ProjectSettings.GlobalizePath("user://crew-history.json");

    public override void _Ready()
    {
        var scroll = new ScrollContainer();
        AddChild(scroll);
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var content = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(content);
        var title = new Label { Text = "TBD SPACE RPG / CREW HISTORY" };
        title.AddThemeFontSizeOverride("font_size", 24);
        content.AddChild(title);
        content.AddChild(new Label
        {
            Text = "Long-duration habitat test | Finite supplies | 365-day years",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
        var time = new HBoxContainer();
        content.AddChild(time);
        AddButton(time, "Advance 30 days", () => Advance(30));
        AddButton(time, "Advance 1 year", () => Advance(365));
        AddButton(time, "Advance 5 years", () => Advance(5 * 365));
        var saves = new HBoxContainer();
        content.AddChild(saves);
        AddButton(saves, "Save habitat", () => core.Save(SavePath));
        AddButton(saves, "Load habitat", () => core = SimulationCore.Load(SavePath));
        AddButton(saves, "Reset scenario", Start);
        AddButton(content, "Open habitat economy scenario", () => GetTree().ChangeSceneToFile("res://Scenes/HabitatEconomyLab.tscn"));
        AddButton(content, "Return to voyage console", () => GetTree().ChangeSceneToFile("res://Scenes/VoyageLab.tscn"));
        content.AddChild(new Label { Text = "REGISTER A BIRTH / SCENARIO COMMAND" });
        childName = new LineEdit { PlaceholderText = "Child name" };
        content.AddChild(childName);
        parentOne = new OptionButton();
        parentTwo = new OptionButton();
        content.AddChild(parentOne);
        content.AddChild(parentTwo);
        AddButton(content, "Register named child", Birth);
        error = Output(content);
        overview = Output(content);
        roster = Output(content);
        chronicle = Output(content);
        Start();
        Refresh();
        if (OS.GetCmdlineUserArgs().Contains("--crew-history-smoke"))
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
            new CrewMember("founder", "Morgan", "Engineer", -47 * year, EngineeringSkill: 95),
            new CrewMember("parent", "Sana", "Scientist", -30 * year, EngineeringSkill: 10)
        }, new ConsumptionRates(1000, 2000), 1000000000, 1000000000, 0);
        next.EnableLifeCycles(populationCapacity: 8);
        next.DelegateMaintenance();
        next.RegisterBirth("child", "Rowan", "parent", "founder");
        core = next;
    }

    private void Advance(int days)
    {
        core.AdvanceTo(checked(core.Snapshot().Second + days * SimulationCore.SecondsPerDay));
    }

    private void Birth()
    {
        string? Parent(OptionButton option) =>
            option.Selected > 0 && option.Selected <= parentIds.Length ? parentIds[option.Selected - 1] : null;
        string first = Parent(parentOne) ?? throw new InvalidOperationException("Select a first parent.");
        string name = childName.Text.Trim();
        core.RegisterBirth("resident-" + (core.Snapshot().History.Length + 1), name, first, Parent(parentTwo));
        childName.Text = "";
    }

    private void Refresh()
    {
        var s = core.Snapshot();
        var rules = s.LifeCycles ?? throw new InvalidOperationException("This save has no life-cycle rules.");
        string Name(string? id) => s.Crew.FirstOrDefault(c => c.Id == id)?.Name ?? "—";
        overview.Text = FormattableString.Invariant(
            $"YEAR {s.Second / (double)SimulationCore.SecondsPerYear:F2} | Living population {s.Crew.Count(c => c.IsAlive)}/{rules.PopulationCapacity} | Engineering lead: {Name(rules.ChiefEngineerId)}\nFood: {s.FoodGrams / 1000000m:F1} t | Water: {s.WaterGrams / 1000000m:F1} t | Shortage: {s.Blocked}\nRecycler: {(s.Maintenance?.ConditionBasisPoints ?? 10000) / 100.0:F1}%");
        roster.Text = "FAMILY AND CREW RECORDS\n" + string.Join("\n\n", s.Crew.OrderBy(c => c.Generation)
            .ThenBy(c => c.BirthSecond).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c =>
            $"Generation {c.Generation + 1} | {c.Name} — {c.Role} | {c.LifeStage}, age {c.AgeYearsAt(s.Second)}\n" +
            $"Engineering {c.EngineeringSkill}/100 | Parents: {Name(c.ParentOneId)}, {Name(c.ParentTwoId)} | Mentor: {Name(c.MentorId)} ({c.MentoredDays} days)"));
        parentIds = s.Crew.Where(c => c.LifeStage == LifeStage.Adult).Select(c => c.Id).ToArray();
        foreach (var option in new[] { parentOne, parentTwo })
        {
            option.Clear();
            option.AddItem(option == parentOne ? "Choose first parent" : "No second parent recorded");
            foreach (string id in parentIds) option.AddItem(Name(id));
            option.Select(0);
        }
        chronicle.Text = "GENERATIONAL CHRONICLE\n" + string.Join("\n", s.History
            .Where(e => e.Kind is HistoryKind.LifeCyclesEnabled or HistoryKind.CrewBorn or HistoryKind.CrewMatured
                or HistoryKind.CrewRetired or HistoryKind.CrewDied or HistoryKind.MentorAssigned or HistoryKind.EngineeringSuccession)
            .TakeLast(24).Select(e => FormattableString.Invariant(
                $"Year {e.Second / (double)SimulationCore.SecondsPerYear:F2} | {e.Kind}: {e.Detail}")));
    }

    private void RunSmoke()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tbd-crew-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Advance(12 * 365);
            if (core.Snapshot().Crew.Single(c => c.Id == "child").MentoredDays == 0)
                throw new InvalidOperationException("Missing childhood mentorship.");
            core.Save(path);
            core = SimulationCore.Load(path);
            Advance(6 * 365);
            if (core.Snapshot().LifeCycles!.ChiefEngineerId != "child")
                throw new InvalidOperationException("Missing succession.");
            core.RegisterBirth("grandchild", "Ari", "child");
            Advance(20 * 365);
            var snapshot = core.Snapshot();
            if (snapshot.Crew.Single(c => c.Id == "founder").LifeStage != LifeStage.Deceased ||
                snapshot.Crew.Single(c => c.Id == "grandchild").LifeStage != LifeStage.Adult)
                throw new InvalidOperationException("Missing multigenerational progression.");
            Refresh();
            GD.Print("CREW_HISTORY_SMOKE_PASSED");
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
