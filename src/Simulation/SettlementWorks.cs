using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum PublicWorkKind { Agriculture, WaterPlant, Housing, Academy }
public sealed record PublicWorkSpec(int Days, long MaterialGrams, long PartsGrams, long AddedCapacity);
public sealed record PublicWork(PublicWorkKind Kind, long StartedSecond, int DaysWorked = 0, long? CompletedSecond = null);
public sealed record SettlementWorks(long EnabledSecond, int InitialHousing, CargoStock InitialProduction, PublicWork[] Projects);

public sealed partial class SimulationCore
{
    public static PublicWorkSpec PublicWorkSpecification(PublicWorkKind kind) => kind switch
    {
        PublicWorkKind.Agriculture => new(30, 100000, 20000, 10000),
        PublicWorkKind.WaterPlant => new(30, 150000, 30000, 20000),
        PublicWorkKind.Housing => new(60, 200000, 10000, 8),
        PublicWorkKind.Academy => new(60, 80000, 10000, 3),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public void EnableSettlementWorks(string portId)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        var p = c.Settlements.SingleOrDefault(x => x.Id == portId);
        if (p?.Demographics == null || p.Industry == null || p.Works != null)
            throw new InvalidOperationException("Public works require settlement demographics and may be enabled once.");
        var next = p with { Works = new SettlementWorks(state.Second, p.Demographics.HousingCapacity,
            p.Industry.ProductionPerDay, Array.Empty<PublicWork>()) };
        state = state with { Campaign = c with { Settlements = c.Settlements.Select(x => x.Id == portId ? next : x).ToArray() } };
        Record(HistoryKind.PublicWorksEnabled, portId, new HistorySubjects(PortId: portId));
    }

    private static PublicWork? ActiveWork(Settlement p) =>
        p.Works?.Projects.LastOrDefault(x => x.CompletedSecond == null);
    private static bool WorkStaffed(Settlement p) =>
        ActiveWork(p) != null && WorkingPopulation(p) >= 2 && SkilledPopulation(p) >= 1;
    public static int ConstructionWorkers(Settlement p) => WorkStaffed(p) ? 1 : 0;
    public static int AnnualTrainingCapacity(Settlement p) =>
        1 + (p.Works?.Projects.Count(x => x.Kind == PublicWorkKind.Academy && x.CompletedSecond != null) ?? 0) *
        (int)PublicWorkSpecification(PublicWorkKind.Academy).AddedCapacity;

    // The project occupies one worker and the skilled construction supervisor
    // is unavailable to research. The ordinary worker is the supervisor.
    // All material is committed at start, not repeatedly consumed on resume.
    private Settlement AdvancePublicWork(Settlement p)
    {
        if (p.Works is not { } w || ActiveWork(p) is not { } active || !WorkStaffed(p)) return p;
        var spec = PublicWorkSpecification(active.Kind);
        var projects = w.Projects.ToArray();
        int days = active.DaysWorked + 1;
        var finished = days == spec.Days;
        projects[^1] = active with { DaysWorked = days, CompletedSecond = finished ? state.Second : null };
        p = p with { Works = w with { Projects = projects } };
        if (!finished) return p;
        var i = p.Industry!;
        var d = p.Demographics!;
        p = active.Kind switch
        {
            PublicWorkKind.Agriculture => p with { Industry = i with {
                ProductionPerDay = i.ProductionPerDay with { Food = i.ProductionPerDay.Food + spec.AddedCapacity } } },
            PublicWorkKind.WaterPlant => p with { Industry = i with {
                ProductionPerDay = i.ProductionPerDay with { Water = i.ProductionPerDay.Water + spec.AddedCapacity } } },
            PublicWorkKind.Housing => p with { Demographics = d with { HousingCapacity = d.HousingCapacity + (int)spec.AddedCapacity } },
            _ => p
        };
        Record(HistoryKind.PublicWorkCompleted, $"{p.Id}: {active.Kind} completed after {days} staffed days.",
            new HistorySubjects(PortId: p.Id));
        return p;
    }

    private Settlement PlanPublicWork(Settlement p)
    {
        if (p.Works is not { } w || p.Demographics is not { } d || p.Industry is not { Population: > 0 } i ||
            ActiveWork(p) != null || w.Projects.Length >= 64 || state.Second / SecondsPerDay % 30 != 0 ||
            WorkingPopulation(p) < 2 || SkilledPopulation(p) == 0) return p;
        // Compare normal-ration demand, not emergency-reduced demand.
        var normal = p.Governance == null ? p : p with { Governance = p.Governance with { Policy = CivicPolicy.Normal } };
        var needs = new System.Collections.Generic.List<PublicWorkKind>();
        if (i.ProductionPerDay.Food < DailyDemand(normal, Cargo.Food)) needs.Add(PublicWorkKind.Agriculture);
        if (i.ProductionPerDay.Water < DailyDemand(normal, Cargo.Water)) needs.Add(PublicWorkKind.WaterPlant);
        // Essential supply projects may proceed even under actual shortages.
        // Discretionary projects require healthy food/water reserves.
        if (HealthyReserves(p))
        {
            if ((long)i.Population * 10 >= (long)d.HousingCapacity * 9 && d.HousingCapacity <= 999992)
                needs.Add(PublicWorkKind.Housing);
            if (SkilledPopulation(p) * 10 < WorkingPopulation(p) &&
                !w.Projects.Any(x => x.Kind == PublicWorkKind.Academy))
                needs.Add(PublicWorkKind.Academy);
        }
        foreach (var kind in needs)
        {
            var spec = PublicWorkSpecification(kind);
            if (p.Stock.Material - spec.MaterialGrams < i.TargetStock.Material * 3 / 4 ||
                p.Stock.Parts - spec.PartsGrams < i.TargetStock.Parts * 3 / 4 ||
                kind == PublicWorkKind.Agriculture && i.ProductionPerDay.Food > StationLimit - spec.AddedCapacity ||
                kind == PublicWorkKind.WaterPlant && i.ProductionPerDay.Water > StationLimit - spec.AddedCapacity) continue;
            Record(HistoryKind.PublicWorkStarted, $"{p.Id}: {kind}; {spec.MaterialGrams / 1000} kg material, {spec.PartsGrams / 1000} kg parts committed.",
                new HistorySubjects(PortId: p.Id));
            return p with { Stock = p.Stock with { Material = p.Stock.Material - spec.MaterialGrams,
                Parts = p.Stock.Parts - spec.PartsGrams }, Works = w with { Projects = w.Projects.Append(
                    new PublicWork(kind, state.Second)).ToArray() } };
        }
        return p;
    }

    private static void ValidateWorks(Settlement p, long second)
    {
        if (p.Works is not { } w) return;
        if (p.Industry == null || p.Demographics == null || w.InitialProduction == null ||
            w.EnabledSecond < p.Demographics.EnabledSecond || w.EnabledSecond > second ||
            w.InitialHousing < p.Demographics.InitialPopulation || w.InitialHousing > 1000000 ||
            w.Projects == null || w.Projects.Length > 64 ||
            Commodities.Any(k => w.InitialProduction.Get(k) < 0 || w.InitialProduction.Get(k) > StationLimit))
            throw new InvalidDataException("Invalid public works archive.");
        long previous = w.EnabledSecond, housing = w.InitialHousing;
        var production = w.InitialProduction;
        int academies = 0;
        for (int n = 0; n < w.Projects.Length; n++)
        {
            var project = w.Projects[n];
            if (project == null || !Enum.IsDefined(project.Kind) ||
                project.StartedSecond < previous || project.StartedSecond > second ||
                project.StartedSecond % (30 * SecondsPerDay) != 0)
                throw new InvalidDataException("Invalid public work schedule.");
            var spec = PublicWorkSpecification(project.Kind);
            if (project.DaysWorked < 0 || project.DaysWorked > spec.Days ||
                project.DaysWorked > (second - project.StartedSecond) / SecondsPerDay ||
                (project.CompletedSecond == null) != (project.DaysWorked < spec.Days) ||
                (project.CompletedSecond == null && n != w.Projects.Length - 1) ||
                project.CompletedSecond is long completed && (completed > second ||
                    completed % SecondsPerDay != 0 || completed - project.StartedSecond < spec.Days * SecondsPerDay))
                throw new InvalidDataException("Invalid public work progress.");
            if (project.Kind == PublicWorkKind.Academy && ++academies > 1)
                throw new InvalidDataException("Duplicate academy.");
            if (project.CompletedSecond is not long end) continue;
            previous = end;
            switch (project.Kind)
            {
                case PublicWorkKind.Agriculture: production = production with { Food = production.Food + spec.AddedCapacity }; break;
                case PublicWorkKind.WaterPlant: production = production with { Water = production.Water + spec.AddedCapacity }; break;
                case PublicWorkKind.Housing: housing += spec.AddedCapacity; break;
            }
        }
        if (production != p.Industry.ProductionPerDay || housing != p.Demographics.HousingCapacity)
            throw new InvalidDataException("Installed capacity does not reconcile with public works.");
    }
}
