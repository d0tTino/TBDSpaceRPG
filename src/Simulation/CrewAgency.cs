using System;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum CrewConcern { None, Overwork, Rations }
public sealed record CrewAgency(CrewPriority Ambition, int CaptainTrust = 0, long ExperiencedDays = 0,
    long ReducedRationDays = 0, long OverworkedDays = 0, int RationStreak = 0,
    int ExhaustionStreak = 0, CrewConcern Concern = CrewConcern.None,
    long? ConcernSinceSecond = null, int RecoveryDays = 0, int ProtectedRestDays = 0,
    int ProjectProgress = 0, long CompletedProjects = 0, long ReducedSecondsSinceReview = 0, int StableDays = 0);

public sealed partial class SimulationCore
{
    public void EnableCrewAgency()
    {
        if (state.CrewAgencyEnabled || state.LifeCycles == null ||
            state.Maintenance == null || state.Maintenance.Mode == CrewManagementMode.Manual)
            throw new InvalidOperationException("Agency requires life cycles and managed maintenance.");
        state = state with { CrewAgencyEnabled = true, Crew = state.Crew.Select(p =>
            p.IsAlive ? p with { Agency = new CrewAgency(p.Priority) } : p).ToArray() };
        Record(HistoryKind.CrewAgencyEnabled, "Personal ambitions and captain relations enabled");
    }

    private static bool Protected(CrewMember p) => p.Agency?.ProtectedRestDays > 0;

    // Rest is an actual protected allocation of seven daily shifts, not a
    // conversation that instantly improves trust. Clear incompatible orders.
    public void GrantCrewRest(string id)
    {
        if (!state.CrewAgencyEnabled) throw new InvalidOperationException("Crew agency is disabled.");
        int index = Array.FindIndex(state.Crew, p => p.Id == id);
        if (index < 0 || state.Crew[index].LifeStage != LifeStage.Adult ||
            state.Crew[index].Agency is not { Concern: CrewConcern.Overwork, ProtectedRestDays: 0 } a)
            throw new InvalidOperationException("This resident has no unresolved overwork request eligible for rest.");
        var crew = state.Crew.ToArray();
        crew[index] = crew[index] with { Agency = a with { ProtectedRestDays = 7 } };
        var m = state.Maintenance!;
        if (m.LeadId == id) m = m with { LeadId = m.AssistantId, AssistantId = null };
        else if (m.AssistantId == id) m = m with { AssistantId = null };
        state = state with { Crew = crew, Maintenance = m };
        if (state.Economy != null) RecheckEconomyShortage();
        Record(HistoryKind.CrewRestGranted, $"{id}: seven protected rest shifts", new HistorySubjects(CrewId: id));
    }

    private void ResolveCrewAgency()
    {
        if (!state.CrewAgencyEnabled) return;
        var crew = state.Crew.ToArray();
        for (int i = 0; i < crew.Length; i++)
        {
            var p = crew[i];
            if (p.Agency is not { } a) continue;
            if (!p.IsAlive || p.LifeStage == LifeStage.Child)
            {
                if (a.ReducedSecondsSinceReview != 0) crew[i] = p with { Agency = a with { ReducedSecondsSinceReview = 0 } };
                continue;
            }
            bool reduced = a.ReducedSecondsSinceReview >= SecondsPerDay / 2;
            bool overworked = state.Maintenance!.Mode == CrewManagementMode.CaptainOrders &&
                p.LastActivity == CrewActivity.Maintenance && p.Fatigue >= 75;
            bool protectedRest = a.ProtectedRestDays > 0 && p.LastActivity == CrewActivity.Rest;
            int rationStreak = reduced ? Math.Min(7, a.RationStreak + 1) : 0;
            int exhaustionStreak = overworked ? Math.Min(3, a.ExhaustionStreak + 1) : 0;
            int trust = Math.Clamp(a.CaptainTrust - (overworked ? 2 : 0) - (reduced && p.RationStressPerDay > 0 ? 1 : 0)
                + (protectedRest ? 2 : 0), -100, 100);
            var concern = a.Concern;
            long? since = a.ConcernSinceSecond;
            int recovery = a.RecoveryDays;
            if (concern == CrewConcern.None)
            {
                concern = exhaustionStreak >= 3 ? CrewConcern.Overwork :
                    rationStreak >= 7 && p.RationStressPerDay > 0 ? CrewConcern.Rations : CrewConcern.None;
                if (concern != CrewConcern.None)
                {
                    since = state.Second;
                    Record(HistoryKind.CrewConcernRaised, $"{p.Id}: {concern}", new HistorySubjects(CrewId: p.Id));
                }
            }
            else
            {
                bool improving = concern == CrewConcern.Overwork ? p.Fatigue < 40 && !overworked : !reduced;
                recovery = improving ? recovery + 1 : 0;
                if (recovery >= 7)
                {
                    Record(HistoryKind.CrewConcernResolved, $"{p.Id}: {concern} resolved after sustained improvement",
                        new HistorySubjects(CrewId: p.Id));
                    concern = CrewConcern.None;
                    since = null;
                    recovery = 0;
                    trust = Math.Min(100, trust + 5);
                }
            }
            int stable = !overworked && !reduced && concern == CrewConcern.None ? a.StableDays + 1 : 0;
            if (stable >= 30)
            {
                stable = 0;
                if (trust < 0) trust++;
            }
            bool projectDay = a.Ambition switch
            {
                CrewPriority.Duty => p.LastActivity == CrewActivity.Maintenance,
                CrewPriority.Learning => p.LastActivity == CrewActivity.Study,
                CrewPriority.Social => p.LastActivity == CrewActivity.Socialize,
                _ => p.LastActivity == CrewActivity.Rest
            };
            // Projects are voluntary personal efforts, not credit for compulsory
            // maintenance or emergency rest. Every 30 relevant days is a milestone.
            projectDay &= !overworked && !protectedRest && concern == CrewConcern.None &&
                !(a.Ambition == CrewPriority.Duty && state.Maintenance.Mode == CrewManagementMode.CaptainOrders);
            int progress = a.ProjectProgress + (projectDay ? 1 : 0);
            long completed = a.CompletedProjects;
            if (progress >= 30)
            {
                progress = 0;
                completed = checked(completed + 1);
                Record(HistoryKind.CrewProjectCompleted, $"{p.Id}: {a.Ambition} personal project {completed}",
                    new HistorySubjects(CrewId: p.Id));
            }
            var ambition = a.Ambition;
            if (p.LifeStage == LifeStage.Retired && ambition == CrewPriority.Duty)
                ambition = CrewPriority.Social;
            else if (p.LifeStage == LifeStage.Adult && ambition == CrewPriority.Learning &&
                p.EngineeringSkill >= 80 && completed > 0)
                ambition = CrewPriority.Duty;
            if (ambition != a.Ambition)
            {
                progress = 0;
                Record(HistoryKind.CrewAmbitionChanged, $"{p.Id}: {a.Ambition} -> {ambition}", new HistorySubjects(CrewId: p.Id));
            }
            var priority = concern == CrewConcern.Overwork ? CrewPriority.Rest : ambition;
            if (p.Priority != priority)
                Record(HistoryKind.CrewPriorityChanged, $"{p.Id}: {p.Priority} -> {priority}", new HistorySubjects(CrewId: p.Id));
            crew[i] = p with { Priority = priority, Agency = a with
            {
                Ambition = ambition, CaptainTrust = trust, ExperiencedDays = checked(a.ExperiencedDays + 1),
                ReducedRationDays = a.ReducedRationDays + (reduced ? 1 : 0),
                OverworkedDays = a.OverworkedDays + (overworked ? 1 : 0),
                RationStreak = rationStreak, ExhaustionStreak = exhaustionStreak,
                Concern = concern, ConcernSinceSecond = since, RecoveryDays = recovery,
                ProtectedRestDays = Math.Max(0, a.ProtectedRestDays - 1),
                ProjectProgress = progress, CompletedProjects = completed, ReducedSecondsSinceReview = 0, StableDays = stable
            }};
        }
        state = state with { Crew = crew };
    }

    private static void ValidateCrewAgency(WorldState s)
    {
        if (s.CrewAgencyEnabled && (s.LifeCycles == null || s.Maintenance == null ||
            s.Maintenance.Mode == CrewManagementMode.Manual))
            throw new InvalidDataException("Agency requires managed life cycles.");
        foreach (var p in s.Crew)
        {
            var a = p.Agency;
            if (a == null)
            {
                if (s.CrewAgencyEnabled && p.IsAlive) throw new InvalidDataException("Missing resident agency.");
                continue;
            }
            if (!s.CrewAgencyEnabled || !Enum.IsDefined(a.Ambition) || !Enum.IsDefined(a.Concern) ||
                a.CaptainTrust < -100 || a.CaptainTrust > 100 || a.ExperiencedDays < 0 ||
                a.ExperiencedDays > s.Second / SecondsPerDay ||
                a.ReducedRationDays < 0 || a.ReducedRationDays > a.ExperiencedDays ||
                a.OverworkedDays < 0 || a.OverworkedDays > a.ExperiencedDays ||
                a.RationStreak < 0 || a.RationStreak > 7 || a.RationStreak > a.ReducedRationDays ||
                a.ExhaustionStreak < 0 || a.ExhaustionStreak > 3 || a.ExhaustionStreak > a.OverworkedDays ||
                a.RecoveryDays < 0 || a.RecoveryDays > 6 || a.ProtectedRestDays < 0 || a.ProtectedRestDays > 7 ||
                a.ProjectProgress < 0 || a.ProjectProgress >= 30 || a.CompletedProjects < 0 ||
                a.ReducedSecondsSinceReview < 0 || a.ReducedSecondsSinceReview > s.Second % SecondsPerDay ||
                a.StableDays < 0 || a.StableDays >= 30 ||
                (decimal)a.CompletedProjects * 30 + a.ProjectProgress > a.ExperiencedDays ||
                (a.Concern == CrewConcern.None) != (a.ConcernSinceSecond == null) ||
                a.ConcernSinceSecond is long since && (since < Math.Max(0, p.BirthSecond) || since > s.Second) ||
                a.Concern == CrewConcern.None && a.RecoveryDays != 0 ||
                Protected(p) && (s.Maintenance!.LeadId == p.Id || s.Maintenance.AssistantId == p.Id))
                throw new InvalidDataException("Invalid personal agency record.");
        }
    }
}
