using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum Technology { PrecisionFabrication, AdvancedRecycling }
public sealed record TechnologyRecord(Technology Technology, long ResearchSeconds = 0,
    long? DiscoveredSecond = null, long? InstalledSecond = null, string? LicensedFrom = null);
public sealed record ResearchState(bool LaboratoryBuilt, TechnologyRecord[] Knowledge,
    Technology? ActiveProject = null, string? ResearcherId = null);
public sealed record TechnologySpec(Technology Technology, int RequiredDays, int MaterialGramsPerDay,
    int Watts, long InstallationGrams, Technology? Prerequisite);
public sealed record ResearchReport(Technology? Project, string? ResearcherId, int AllocatedWatts,
    string Status, long ProgressSeconds, long RequiredSeconds);

public sealed partial class SimulationCore
{
    public static TechnologySpec ResearchSpecification(Technology technology) => technology switch
    {
        Technology.PrecisionFabrication => new(technology, 30, 500, 200, 20000, null),
        Technology.AdvancedRecycling => new(technology, 60, 750, 200, 30000, Technology.PrecisionFabrication),
        _ => throw new ArgumentOutOfRangeException(nameof(technology))
    };

    private static ResearchState? CloneResearch(ResearchState? r) =>
        r == null ? null : r with { Knowledge = r.Knowledge.ToArray() };

    public void EnableResearch()
    {
        if (state.Economy == null || state.Research != null)
            throw new InvalidOperationException("Research requires a habitat economy and can only be enabled once.");
        state = state with { Research = new ResearchState(false, Enum.GetValues<Technology>()
            .Select(t => new TechnologyRecord(t)).ToArray()) };
        Record(HistoryKind.ResearchEnabled, "Technology archive established.");
    }

    private void SpendResearchConstruction(long grams)
    {
        var e = state.Economy!;
        long cost = ToUnits(grams);
        if (e.MaterialUnits < cost) throw new InvalidOperationException("Insufficient construction material.");
        state = state with { Economy = e with { MaterialUnits = e.MaterialUnits - cost,
            ConstructionUsedUnits = e.ConstructionUsedUnits + cost } };
    }

    public void BuildLaboratory()
    {
        var r = state.Research ?? throw new InvalidOperationException("Research is disabled.");
        if (r.LaboratoryBuilt) throw new InvalidOperationException("Laboratory already built.");
        SpendResearchConstruction(50000);
        state = state with { Research = r with { LaboratoryBuilt = true } };
        Record(HistoryKind.LaboratoryBuilt, "Laboratory constructed from 50 kg material.");
    }

    private static bool QualifiedResearcher(CrewMember p) =>
        p.LifeStage == LifeStage.Adult && p.EngineeringSkill >= 60 && !Protected(p) && p.Fatigue < 40;

    // A qualified assigned researcher is reserved from other labor. A captain's
    // explicit maintenance order takes precedence; autonomous staffing respects
    // the research reservation. No free second production operator.
    private static bool ResearchReserved(WorldState s, CrewMember p) =>
        s.Research is { LaboratoryBuilt: true, ActiveProject: not null } r &&
        r.ResearcherId == p.Id && QualifiedResearcher(p) &&
        !(s.Maintenance?.Mode != CrewManagementMode.Autonomous &&
          (s.Maintenance?.LeadId == p.Id || s.Maintenance?.AssistantId == p.Id));

    private static bool ResearchReady(WorldState s) =>
        s.Research is { ActiveProject: not null } &&
        s.Maintenance!.ConditionBasisPoints >= DegradedThreshold &&
        s.Crew.Any(p => ResearchReserved(s, p));

    public void StartResearch(Technology technology, string researcherId)
    {
        var r = state.Research ?? throw new InvalidOperationException("Research is disabled.");
        var spec = ResearchSpecification(technology);
        var project = r.Knowledge.Single(x => x.Technology == technology);
        if (!r.LaboratoryBuilt || project.DiscoveredSecond != null ||
            spec.Prerequisite is Technology prerequisite && !r.Knowledge.Any(x => x.Technology == prerequisite && x.DiscoveredSecond != null) ||
            !state.Crew.Any(p => p.Id == researcherId && QualifiedResearcher(p)))
            throw new InvalidOperationException("Research requires a laboratory, prerequisite knowledge and a qualified available adult.");
        if (r.ActiveProject == technology && r.ResearcherId == researcherId) return;
        state = state with { Research = r with { ActiveProject = technology, ResearcherId = researcherId } };
        RecheckEconomyShortage();
        Record(HistoryKind.ResearchAssigned, $"{technology}: {researcherId} assigned.", new HistorySubjects(CrewId: researcherId, TechnologyId: technology));
    }

    public void PauseResearch()
    {
        var r = state.Research ?? throw new InvalidOperationException("Research is disabled.");
        if (r.ActiveProject == null) return;
        state = state with { Research = r with { ActiveProject = null, ResearcherId = null } };
        RecheckEconomyShortage();
        Record(HistoryKind.ResearchPaused, r.ActiveProject.ToString()!, new HistorySubjects(TechnologyId: r.ActiveProject));
    }

    private void AdvanceResearch(long seconds, EconomyFlow flow)
    {
        if (state.Research is not { ActiveProject: Technology tech } r) return;
        var spec = ResearchSpecification(tech);
        if (flow.ResearchWatts < spec.Watts) return;
        var e = state.Economy!;
        var record = r.Knowledge.Single(x => x.Technology == tech);
        long progress = Math.Min(seconds, Math.Min(spec.RequiredDays * SecondsPerDay - record.ResearchSeconds,
            e.MaterialUnits / spec.MaterialGramsPerDay));
        long cost = progress * spec.MaterialGramsPerDay;
        // Prototype material remains part of installed ship mass. Workshop
        // and construction compete for the same finite material stock.
        state = state with
        {
            Economy = e with { MaterialUnits = e.MaterialUnits - cost,
                ConstructionUsedUnits = e.ConstructionUsedUnits + cost },
            Research = r with { Knowledge = r.Knowledge.Select(x => x.Technology == tech
                ? x with { ResearchSeconds = x.ResearchSeconds + progress } : x).ToArray() }
        };
    }

    private long WorkshopMaterialAvailable(EconomyFlow flow)
    {
        long stock = state.Economy!.MaterialUnits;
        if (state.Research is not { ActiveProject: Technology tech } r) return stock;
        var spec = ResearchSpecification(tech);
        if (flow.ResearchWatts < spec.Watts) return stock;
        long remaining = spec.RequiredDays * SecondsPerDay - r.Knowledge.Single(x => x.Technology == tech).ResearchSeconds;
        return Math.Max(0, stock - remaining * spec.MaterialGramsPerDay);
    }

    private void ResolveResearch()
    {
        if (state.Research is not { } r) return;
        var complete = r.Knowledge.Where(x => x.DiscoveredSecond == null &&
            x.ResearchSeconds == ResearchSpecification(x.Technology).RequiredDays * SecondsPerDay).ToArray();
        if (complete.Length == 0) return;
        var finished = complete.Select(x => x.Technology).ToHashSet();
        bool release = r.ActiveProject is Technology active && finished.Contains(active);
        state = state with { Research = r with { ActiveProject = release ? null : r.ActiveProject,
            ResearcherId = release ? null : r.ResearcherId,
            Knowledge = r.Knowledge.Select(x => finished.Contains(x.Technology)
                ? x with { DiscoveredSecond = state.Second } : x).ToArray() } };
        foreach (var tech in complete)
            Record(HistoryKind.TechnologyDiscovered, $"{tech.Technology}: validated knowledge archived.", new HistorySubjects(TechnologyId: tech.Technology));
    }

    public void InstallTechnology(Technology technology)
    {
        var r = state.Research ?? throw new InvalidOperationException("Research is disabled.");
        var spec = ResearchSpecification(technology);
        var record = r.Knowledge.Single(x => x.Technology == technology);
        if (record.DiscoveredSecond == null || record.InstalledSecond != null ||
            state.Maintenance!.ConditionBasisPoints < DegradedThreshold ||
            !state.Crew.Any(QualifiedResearcher))
            throw new InvalidOperationException("Installation requires discovered knowledge, functioning equipment and a qualified adult.");
        SpendResearchConstruction(spec.InstallationGrams);
        state = state with { Research = r with { Knowledge = r.Knowledge.Select(x => x.Technology == technology
            ? x with { InstalledSecond = state.Second } : x).ToArray() } };
        RecheckEconomyShortage();
        Record(HistoryKind.TechnologyInstalled, $"{technology}: installed for {spec.InstallationGrams / 1000} kg material.", new HistorySubjects(TechnologyId: technology));
    }

    public static bool TechnologyOperational(WorldState s, Technology technology) =>
        s.Research?.Knowledge.Any(x => x.Technology == technology && x.InstalledSecond != null) == true &&
        s.Maintenance!.ConditionBasisPoints >= DegradedThreshold &&
        s.Crew.Any(p => p.LifeStage == LifeStage.Adult && p.EngineeringSkill >= 60 && !Protected(p));

    public ResearchReport ResearchForecast()
    {
        var r = state.Research ?? throw new InvalidOperationException("Research is disabled.");
        if (r.ActiveProject is not Technology tech)
            return new(null, null, 0, r.LaboratoryBuilt ? "No active project" : "Laboratory required", 0, 0);
        var spec = ResearchSpecification(tech);
        var f = CalculateEconomy(state);
        var record = r.Knowledge.Single(x => x.Technology == tech);
        string status = !ResearchReady(state) ? "Researcher unavailable or equipment degraded" :
            f.ResearchWatts < spec.Watts ? "Insufficient surplus power" :
            state.Economy!.MaterialUnits < spec.MaterialGramsPerDay ? "Insufficient material" : "Research allocated";
        return new(tech, r.ResearcherId, f.ResearchWatts, status, record.ResearchSeconds, spec.RequiredDays * SecondsPerDay);
    }

    private static void ValidateResearch(WorldState s)
    {
        if (s.Research is not { } r) return;
        if (s.Economy == null || r.Knowledge == null ||
            !r.Knowledge.Select(x => x?.Technology).SequenceEqual(Enum.GetValues<Technology>().Select(t => (Technology?)t)) ||
            (r.ActiveProject == null) != (r.ResearcherId == null) ||
            r.ActiveProject is Technology active && (!r.LaboratoryBuilt || !Enum.IsDefined(active) ||
                !s.Crew.Any(p => p.Id == r.ResearcherId) || r.Knowledge.Single(x => x.Technology == active).DiscoveredSecond != null))
            throw new InvalidDataException("Invalid research archive.");
        foreach (var record in r.Knowledge)
        {
            var spec = ResearchSpecification(record.Technology);
            if (record.ResearchSeconds < 0 || record.ResearchSeconds > spec.RequiredDays * SecondsPerDay ||
                record.ResearchSeconds > s.Second || !r.LaboratoryBuilt && record.ResearchSeconds != 0 ||
                record.DiscoveredSecond is long discovered && (discovered < record.ResearchSeconds || discovered > s.Second ||
                    record.LicensedFrom == null && (discovered % SecondsPerDay != 0 || record.ResearchSeconds != spec.RequiredDays * SecondsPerDay)) ||
                record.InstalledSecond is long installed && (record.DiscoveredSecond == null || installed < record.DiscoveredSecond || installed > s.Second) ||
                (record.LicensedFrom != null && (record.DiscoveredSecond == null || s.Campaign == null)) ||
                (record.ResearchSeconds > 0 || record.DiscoveredSecond != null) && spec.Prerequisite is Technology prerequisite &&
                    !r.Knowledge.Any(x => x.Technology == prerequisite && x.DiscoveredSecond != null &&
                        (record.DiscoveredSecond == null || x.DiscoveredSecond <= record.DiscoveredSecond)))
                throw new InvalidDataException("Invalid technology record.");
        }
    }
}
