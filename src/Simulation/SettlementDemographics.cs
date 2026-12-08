using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

// Annual age cohorts; counts and training are conserved, not random draws.
public sealed record PopulationCohort(int Age, int Count, int Skilled = 0);
public sealed record SettlementDemographics(long EnabledSecond, int InitialPopulation, int HousingCapacity,
    int ReferenceWorkers, PopulationCohort[] Cohorts, long Births = 0, long Deaths = 0,
    long Emigrants = 0, int BirthRemainder = 0, long ScarcityExposure = 0, int ShortageDays = 0,
    long LastReviewSecond = 0);

public sealed partial class SimulationCore
{
    public static int WorkingPopulation(Settlement p) => p.Demographics == null ? p.Industry?.Population ?? 0 :
        p.Demographics.Cohorts.Where(c => c.Age >= 18 && c.Age < 65).Sum(c => c.Count);
    public static int SkilledPopulation(Settlement p) => p.Demographics == null ? p.Industry?.Population ?? 0 :
        p.Demographics.Cohorts.Where(c => c.Age >= 18 && c.Age < 65).Sum(c => c.Skilled);
    private static int Population(PopulationCohort[] cohorts) => cohorts.Sum(c => c.Count);

    public void EnableSettlementDemographics(string portId, int housing, PopulationCohort[] cohorts)
    {
        var c = state.Campaign ?? throw new InvalidOperationException("No campaign.");
        var p = c.Settlements.SingleOrDefault(x => x.Id == portId);
        if (p?.Industry == null || p.Demographics != null || !ValidCohorts(cohorts))
            throw new InvalidOperationException("Select an industrial settlement without demographics.");
        var copy = cohorts!.ToArray();
        var next = p with { Demographics = new SettlementDemographics(state.Second, p.Industry.Population,
            housing, Math.Max(1, copy.Where(x => x.Age >= 18 && x.Age < 65).Sum(x => x.Count)), copy,
            LastReviewSecond: state.Second) };
        ValidateDemographics(next, state.Second);
        state = state with { Campaign = c with { Settlements = c.Settlements.Select(x => x.Id == portId ? next : x).ToArray() } };
        Record(HistoryKind.DemographicsEnabled, portId, new HistorySubjects(PortId: portId));
    }

    // Preserve existing installed production capacity. Loss of working adults
    // reduces throughput; population growth cannot create new machines.
    private static long DemographicOutput(Settlement p, long rated) => p.Demographics is not { } d ? rated :
        (long)((decimal)rated * Math.Min(Math.Max(0, WorkingPopulation(p) - ConstructionWorkers(p)), d.ReferenceWorkers) / d.ReferenceWorkers);

    private Settlement ResolveDemographics(Settlement p)
    {
        if (p.Demographics is not { } d || p.Industry is not { } i || i.Population == 0) return p;
        var cohorts = d.Cohorts.ToList();
        bool shortage = (i.ShortageMask & 3) != 0;
        long exposure = d.ScarcityExposure + (shortage ? i.Population : 0);
        int shortageDays = d.ShortageDays + (shortage ? 1 : 0);
        int deaths = 0, births = 0, trained = 0;
        int remainder = d.BirthRemainder;
        long lastReview = d.LastReviewSecond;
        // One death per 120 person-days of actual essential shortage.
        // Remainder is carried, so small populations are not immune.
        while (exposure >= 120 && cohorts.Count > 0)
        {
            int n = cohorts.Count - 1;
            var old = cohorts[n];
            int skillLoss = old.Count == old.Skilled ? 1 : 0;
            if (old.Count == 1) cohorts.RemoveAt(n);
            else cohorts[n] = old with { Count = old.Count - 1, Skilled = old.Skilled - skillLoss };
            exposure -= 120;
            deaths++;
        }
        var stock = p.Stock;
        if (state.Second - lastReview >= SecondsPerYear)
        {
            lastReview += SecondsPerYear;
            int elderlyDeaths = cohorts.Where(x => x.Age == 84).Sum(x => x.Count);
            deaths += elderlyDeaths;
            cohorts = cohorts.Where(x => x.Age < 84).Select(x => x with { Age = x.Age + 1 }).ToList();
            int fertile = cohorts.Where(x => x.Age >= 18 && x.Age <= 45).Sum(x => x.Count);
            int potential = remainder + (shortageDays == 0 && HealthyReserves(p) ? fertile * 4 : 0);
            births = Math.Min(potential / 100, Math.Max(0, d.HousingCapacity - cohorts.Sum(x => x.Count)));
            remainder = potential % 100;
            if (births > 0) cohorts.Insert(0, new PopulationCohort(0, births));
            // One additional trained worker per annual review, if a qualified
            // mentor and a genuine material reserve are available.
            int availableMentors = cohorts.Where(x => x.Age >= 18 && x.Age < 65).Sum(x => x.Skilled);
            int seats = Math.Min(AnnualTrainingCapacity(p), Math.Max(0, availableMentors - ConstructionWorkers(p)) * 4);
            if (shortageDays == 0 && availableMentors > ConstructionWorkers(p))
                while (trained < seats && stock.Material - 1000 >= i.TargetStock.Material / 4)
                {
                    int candidates = cohorts.FindIndex(x => x.Age >= 18 && x.Age < 65 && x.Count > x.Skilled);
                    if (candidates < 0) break;
                    var x = cohorts[candidates];
                    cohorts[candidates] = x with { Skilled = x.Skilled + 1 };
                    stock = stock with { Material = stock.Material - 1000 };
                    trained++;
                }
            shortageDays = 0;
        }
        var next = cohorts.ToArray();
        int count = Population(next);
        if (births > 0) Record(HistoryKind.SettlementBirths, $"{p.Id}: {births} births", new HistorySubjects(PortId: p.Id));
        if (deaths > 0) Record(HistoryKind.SettlementDeaths, $"{p.Id}: {deaths} deaths", new HistorySubjects(PortId: p.Id));
        if (trained > 0) Record(HistoryKind.SettlementTraining, $"{p.Id}: {trained} residents qualified", new HistorySubjects(PortId: p.Id));
        if (count == 0) Record(HistoryKind.SettlementDepopulated, $"{p.Id}: no residents remain", new HistorySubjects(PortId: p.Id));
        return p with { Stock = stock, Industry = i with { Population = count },
            Demographics = d with { Cohorts = next, Births = d.Births + births, Deaths = d.Deaths + deaths,
                BirthRemainder = remainder, ScarcityExposure = count == 0 ? 0 : exposure,
                ShortageDays = shortageDays, LastReviewSecond = lastReview } };
    }

    // The sponsor sends actual working-age people, including a trained adult.
    // Select deterministically, retain age and skill counts in expedition custody.
    private static PopulationCohort[] SelectColonists(Settlement p)
    {
        if (p.Demographics == null) return Array.Empty<PopulationCohort>();
        var available = p.Demographics.Cohorts.Where(x => x.Age >= 18 && x.Age < 65).ToArray();
        if (available.Sum(x => x.Count) < ColonySettlers || available.Sum(x => x.Skilled) < 2) return Array.Empty<PopulationCohort>();
        var skilled = available.First(x => x.Skilled > 0);
        var migrants = new System.Collections.Generic.List<PopulationCohort> { new(skilled.Age, 1, 1) };
        int remaining = ColonySettlers - 1;
        foreach (var x in available)
        {
            int n = Math.Min(remaining, x.Count - x.Skilled);
            if (n > 0) migrants.Add(new(x.Age, n));
            remaining -= n;
        }
        if (remaining > 0) return Array.Empty<PopulationCohort>();
        return migrants.GroupBy(x => x.Age).Select(g => new PopulationCohort(g.Key, g.Sum(x => x.Count), g.Sum(x => x.Skilled)))
            .OrderBy(x => x.Age).ToArray();
    }

    private static Settlement TransferColonists(Settlement p, PopulationCohort[] migrants)
    {
        if (p.Demographics is not { } d) return p;
        var next = d.Cohorts.Select(x =>
        {
            var m = migrants.SingleOrDefault(y => y.Age == x.Age);
            return m == null ? x : x with { Count = x.Count - m.Count, Skilled = x.Skilled - m.Skilled };
        }).Where(x => x.Count > 0).ToArray();
        return p with { Demographics = d with { Cohorts = next, Emigrants = d.Emigrants + Population(migrants) } };
    }

    private static bool ValidCohorts(PopulationCohort[]? cohorts) => cohorts != null &&
        cohorts.All(x => x != null && x.Age >= 0 && x.Age <= 84 && x.Count > 0 && x.Count <= 1000000 &&
            x.Skilled >= 0 && x.Skilled <= x.Count && (x.Age >= 18 || x.Skilled == 0)) &&
        cohorts.Select(x => x.Age).SequenceEqual(cohorts.Select(x => x.Age).Distinct().OrderBy(x => x));

    private static void ValidateDemographics(Settlement p, long second)
    {
        if (p.Demographics is not { } d) return;
        if (p.Industry == null || !ValidCohorts(d.Cohorts) || d.InitialPopulation < 1 ||
            d.HousingCapacity < d.InitialPopulation || d.HousingCapacity > 1000000 ||
            d.ReferenceWorkers < 1 || d.ReferenceWorkers > d.InitialPopulation ||
            d.EnabledSecond < 0 || d.EnabledSecond > second ||
            d.LastReviewSecond < d.EnabledSecond || d.LastReviewSecond > second ||
            (d.LastReviewSecond - d.EnabledSecond) % SecondsPerYear != 0 ||
            d.Births < 0 || d.Deaths < 0 || d.Emigrants < 0 ||
            d.BirthRemainder < 0 || d.BirthRemainder >= 100 ||
            d.ScarcityExposure < 0 || d.ScarcityExposure >= 120 || d.ShortageDays < 0 || d.ShortageDays > 366 ||
            Population(d.Cohorts) != p.Industry.Population || p.Industry.Population > d.HousingCapacity ||
            (decimal)d.InitialPopulation + d.Births - d.Deaths - d.Emigrants != p.Industry.Population)
            throw new InvalidDataException("Invalid settlement demographics.");
    }
}
