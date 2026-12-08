using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public sealed record LifeCycleState(int AdultAge, int RetirementAge, int MaximumAge,
    int PopulationCapacity, string? ChiefEngineerId = null);

public sealed partial class SimulationCore
{
    public const long SecondsPerYear = 365 * SecondsPerDay;

    // Deliberately opt-in: old short-voyage saves retain their previous behavior.
    public void EnableLifeCycles(int adultAge = 18, int retirementAge = 65,
        int maximumAge = 85, int populationCapacity = 32)
    {
        if (state.LifeCycles != null)
            throw new InvalidOperationException("Life-cycle rules are already enabled.");
        var rules = new LifeCycleState(adultAge, retirementAge, maximumAge, populationCapacity);
        ValidateRules(rules);
        if (LivingPopulation > populationCapacity)
            throw new InvalidOperationException("Existing population exceeds habitat capacity.");
        // Reserve enough numeric range for every permitted resident.
        _ = checked(state.Rates.FoodGramsPerPersonDay * populationCapacity);
        _ = checked((state.Rates.WaterGramsPerPersonDay + state.Rates.WaterGramsPerPersonDay / 4) * populationCapacity);
        state = state with { LifeCycles = rules };
        Record(HistoryKind.LifeCyclesEnabled, "Persistent demographic simulation enabled");
        ResolveLifeTransitions();
        if (state.Blocked != ResourceShortage.None)
            state = state with { Blocked = CurrentShortage() };
    }

    // A deliberate scenario/player command, not autonomous fertility or a
    // consequence of friendship. Parentage is recorded, never inferred.
    public void RegisterBirth(string id, string name, string parentOneId, string? parentTwoId = null)
    {
        var rules = state.LifeCycles ?? throw new InvalidOperationException("Enable life cycles first.");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) ||
            state.Crew.Any(c => c.Id == id) || parentOneId == parentTwoId)
            throw new ArgumentException("A unique identity and distinct parent references are required.");
        var first = state.Crew.SingleOrDefault(c => c.Id == parentOneId);
        var second = parentTwoId == null ? null : state.Crew.SingleOrDefault(c => c.Id == parentTwoId);
        if (first?.LifeStage != LifeStage.Adult || (parentTwoId != null && second?.LifeStage != LifeStage.Adult))
            throw new ArgumentException("Parents must be living adults.");
        if (LivingPopulation >= rules.PopulationCapacity)
            throw new InvalidOperationException("Habitat population capacity reached.");
        if (state.Blocked != ResourceShortage.None)
            throw new InvalidOperationException("Resolve the current shortage before registering a birth.");

        int generation = checked(Math.Max(first.Generation, second?.Generation ?? 0) + 1);
        var child = new CrewMember(id, name, "Student", state.Second, EngineeringSkill: 0,
            Priority: CrewPriority.Learning, LifeStage: LifeStage.Child,
            ParentOneId: parentOneId, ParentTwoId: parentTwoId, Generation: generation,
            Agency: state.CrewAgencyEnabled ? new CrewAgency(CrewPriority.Learning) : null);
        state = state with { Crew = state.Crew.Append(child).ToArray() };
        Record(HistoryKind.CrewBorn, $"{id}: {name}; parents={parentOneId},{parentTwoId ?? "unknown"}; generation={generation}", new HistorySubjects(CrewId: id));
    }

    private static LifeStage ExpectedStage(CrewMember member, LifeCycleState rules, long second)
    {
        if (!member.IsAlive) return LifeStage.Deceased;
        long age = member.AgeYearsAt(second);
        if (age >= rules.MaximumAge) return LifeStage.Deceased;
        if (age >= rules.RetirementAge) return LifeStage.Retired;
        if (age < rules.AdultAge) return LifeStage.Child;
        return LifeStage.Adult;
    }

    private void ResolveLifeTransitions()
    {
        var rules = state.LifeCycles!;
        var crew = state.Crew.ToArray();
        for (int i = 0; i < crew.Length; i++)
        {
            var person = crew[i];
            var next = ExpectedStage(person, rules, state.Second);
            if (person.LifeStage == next) continue;
            crew[i] = person with
            {
                LifeStage = next,
                DeathSecond = next == LifeStage.Deceased ? state.Second : null,
                Fatigue = next == LifeStage.Adult ? person.Fatigue : 0,
                LastActivity = next == LifeStage.Child ? CrewActivity.Study : CrewActivity.Routine,
                Role = next == LifeStage.Adult && person.LifeStage == LifeStage.Child
                    ? "Junior crew" : person.Role
            };
            if (next == LifeStage.Deceased)
                Record(HistoryKind.CrewDied, $"{person.Id}: {person.Name}", new HistorySubjects(CrewId: person.Id));
            else if (next == LifeStage.Retired)
                Record(HistoryKind.CrewRetired, $"{person.Id}: {person.Name}", new HistorySubjects(CrewId: person.Id));
            else if (next == LifeStage.Adult)
                Record(HistoryKind.CrewMatured, $"{person.Id}: {person.Name}", new HistorySubjects(CrewId: person.Id));
        }
        // Clear obsolete assignments; keep historical relationship records.
        var m = state.Maintenance;
        if (m != null)
        {
            bool Eligible(string? id) => id != null && crew.Any(c => c.Id == id && c.LifeStage == LifeStage.Adult);
            if (!Eligible(m.LeadId))
                m = m with { LeadId = null, AssistantId = null };
            else if (!Eligible(m.AssistantId))
                m = m with { AssistantId = null };
        }
        // A standing engineering responsibility is separate from the daily shift.
        string? chief = rules.ChiefEngineerId;
        if (!crew.Any(c => c.Id == chief && c.LifeStage == LifeStage.Adult))
        {
            string? prior = chief;
            chief = crew.Where(c => c.LifeStage == LifeStage.Adult && c.EngineeringSkill >= 40)
                .OrderByDescending(c => c.MentorId == prior && prior != null)
                .ThenByDescending(c => c.EngineeringSkill)
                .ThenBy(c => c.Id, StringComparer.Ordinal)
                .FirstOrDefault()?.Id;
            if (prior != chief)
                Record(HistoryKind.EngineeringSuccession, $"engineering responsibility: {prior ?? "vacant"} -> {chief ?? "vacant"}", new HistorySubjects(CrewId: chief, OtherCrewId: prior));
        }
        state = state with { Crew = crew, Maintenance = m, LifeCycles = rules with { ChiefEngineerId = chief } };
    }

    private void ResolveMentorship()
    {
        var crew = state.Crew.ToArray();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (int i in Enumerable.Range(0, crew.Length).OrderBy(i => crew[i].Id, StringComparer.Ordinal))
        {
            var student = crew[i];
            if (student.LifeStage != LifeStage.Child || student.AgeYearsAt(state.Second) < 6) continue;
            bool Qualified(CrewMember c) => c.IsAlive && c.LifeStage != LifeStage.Child &&
                c.EngineeringSkill >= 50 && c.EngineeringSkill > student.EngineeringSkill;
            var incumbent = crew.FirstOrDefault(c => c.Id == student.MentorId && Qualified(c));
            // A missed session does not dissolve a long-term mentorship.
            if (incumbent != null && (Protected(incumbent) || ResearchReserved(state, incumbent) || incumbent.Fatigue >= 75 || used.Contains(incumbent.Id)))
                continue;
            var teacher = incumbent ?? crew.Where(c => Qualified(c) && !used.Contains(c.Id))
                .OrderByDescending(c => c.Id == state.LifeCycles!.ChiefEngineerId)
                .ThenByDescending(c => c.Id == student.ParentOneId || c.Id == student.ParentTwoId)
                .ThenByDescending(c => c.EngineeringSkill).ThenBy(c => c.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (teacher == null || Protected(teacher) || ResearchReserved(state, teacher) || teacher.Fatigue >= 75) continue;
            used.Add(teacher.Id);
            if (student.MentorId != teacher.Id)
                Record(HistoryKind.MentorAssigned, $"{teacher.Id} mentors {student.Id}", new HistorySubjects(CrewId: student.Id, OtherCrewId: teacher.Id));
            int days = student.MentoredDays == int.MaxValue ? int.MaxValue : student.MentoredDays + 1;
            // Childhood training is capped below fully experienced adult mastery.
            int skill = days != student.MentoredDays && days % 30 == 0
                ? Math.Max(student.EngineeringSkill, Math.Min(70, student.EngineeringSkill + 1))
                : student.EngineeringSkill;
            crew[i] = student with { MentorId = teacher.Id, MentoredDays = days, EngineeringSkill = skill,
                LastActivity = CrewActivity.Study };
        }
        state = state with { Crew = crew };
    }

    private static void ValidateRules(LifeCycleState rules)
    {
        if (rules.AdultAge < 18 || rules.RetirementAge <= rules.AdultAge ||
            rules.MaximumAge <= rules.RetirementAge || rules.MaximumAge > 150 ||
            rules.PopulationCapacity < 1 || rules.PopulationCapacity > 128)
            throw new ArgumentException("Invalid demographic rules.");
    }

    private static void ValidateLifeCycles(WorldState s, HashSet<string> ids)
    {
        var rules = s.LifeCycles;
        if (rules == null)
        {
            if (s.Crew.Any(c => c.LifeStage != LifeStage.Adult || c.DeathSecond != null ||
                c.ParentOneId != null || c.ParentTwoId != null || c.MentorId != null ||
                c.MentoredDays != 0 || c.Generation != 0))
                throw new InvalidDataException("Demographic data requires life-cycle rules.");
            return;
        }
        ValidateRules(rules);
        if (s.Crew.Count(c => c.IsAlive) > rules.PopulationCapacity)
            throw new InvalidDataException("Population exceeds capacity.");
        _ = checked(s.Rates.FoodGramsPerPersonDay * rules.PopulationCapacity);
        _ = checked((s.Rates.WaterGramsPerPersonDay + s.Rates.WaterGramsPerPersonDay / 4) * rules.PopulationCapacity);
        var byId = s.Crew.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var member in s.Crew)
        {
            if (member.Generation < 0 || member.MentoredDays < 0 ||
                (member.LifeStage == LifeStage.Deceased) != member.DeathSecond.HasValue ||
                member.DeathSecond is long death && (death < member.BirthSecond || death > s.Second) ||
                member.ParentTwoId != null && member.ParentOneId == null ||
                member.ParentOneId != null && member.ParentOneId == member.ParentTwoId ||
                member.MentorId != null && (!ids.Contains(member.MentorId) || member.MentorId == member.Id))
                throw new InvalidDataException("Invalid life history.");
            int parentGeneration = -1;
            foreach (string? id in new[] { member.ParentOneId, member.ParentTwoId })
            {
                if (id == null) continue;
                if (!byId.TryGetValue(id, out var parent) || parent.Id == member.Id ||
                    (decimal)member.BirthSecond - parent.BirthSecond < rules.AdultAge * (decimal)SecondsPerYear ||
                    parent.DeathSecond is long died && died < member.BirthSecond)
                    throw new InvalidDataException("Invalid parentage chronology.");
                parentGeneration = Math.Max(parentGeneration, parent.Generation);
            }
            if ((parentGeneration < 0 && member.Generation != 0) ||
                (parentGeneration >= 0 && (long)member.Generation != (long)parentGeneration + 1))
                throw new InvalidDataException("Invalid generation number.");
            // Life transitions resolve at whole world-day boundaries. A save
            // between those boundaries can legitimately retain yesterday's stage.
            long dayBoundary = s.Second - s.Second % SecondsPerDay;
            if (member.IsAlive && member.BirthSecond <= dayBoundary &&
                member.LifeStage != ExpectedStage(member, rules, dayBoundary) &&
                member.LifeStage != ExpectedStage(member, rules, s.Second))
                throw new InvalidDataException("Inconsistent life stage.");
        }
        if (rules.ChiefEngineerId != null &&
            !s.Crew.Any(c => c.Id == rules.ChiefEngineerId && c.LifeStage == LifeStage.Adult && c.EngineeringSkill >= 40))
            throw new InvalidDataException("Invalid engineering succession.");
    }
}
