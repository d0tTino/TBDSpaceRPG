using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum PetitionStatus { Open, Accepted, Declined, Fulfilled, Unfulfilled, Withdrawn }
public sealed record CrewAssociation(string Id, CrewConcern Issue, long FormedSecond,
    string[] Founders, string[] Supporters, string[] Participants,
    PetitionStatus Petition = PetitionStatus.Open, long? RespondedSecond = null,
    string[]? Signatories = null, long? EndedSecond = null);

public sealed partial class SimulationCore
{
    public void EnableCollectiveAgency()
    {
        if (!state.CrewAgencyEnabled || state.Associations != null)
            throw new InvalidOperationException("Collective agency requires individual agency and may only be enabled once.");
        state = state with { Associations = Array.Empty<CrewAssociation>() };
        Record(HistoryKind.CollectiveAgencyEnabled, "Crew associations enabled");
    }

    private static CrewAssociation[]? CloneAssociations(CrewAssociation[]? associations) =>
        associations?.Select(a => a with { Founders = a.Founders.ToArray(), Supporters = a.Supporters.ToArray(),
            Participants = a.Participants.ToArray(), Signatories = a.Signatories?.ToArray() }).ToArray();

    private static bool EligibleSupporter(CrewMember p, CrewConcern issue) =>
        p.IsAlive && p.LifeStage != LifeStage.Child && p.Agency?.Concern == issue;

    private static string[] CurrentSupporters(WorldState s, CrewConcern issue) =>
        s.Crew.Where(p => EligibleSupporter(p, issue)).Select(p => p.Id)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();

    private void AssociationEvent(HistoryKind kind, CrewAssociation a, string detail) =>
        Record(kind, $"{a.Id}: {detail}", new HistorySubjects(AssociationId: a.Id));

    // A stable association is an episode of actual common concerns, not a
    // fabricated ideological label. One active episode per issue.
    private void ResolveCollectiveAgency()
    {
        if (state.Associations == null) return;
        var associations = state.Associations.ToList();
        foreach (var issue in new[] { CrewConcern.Overwork, CrewConcern.Rations })
        {
            var supporters = CurrentSupporters(state, issue);
            int index = associations.FindIndex(a => a.Issue == issue && a.EndedSecond == null);
            if (index < 0)
            {
                if (supporters.Length < 2) continue;
                var formed = new CrewAssociation("association-" + (history.Count + 1L), issue,
                    state.Second, supporters.ToArray(), supporters.ToArray(), supporters.ToArray());
                associations.Add(formed);
                AssociationEvent(HistoryKind.AssociationFormed, formed,
                    $"{issue}; founders={string.Join(",", supporters)}");
                continue;
            }
            var a = associations[index];
            if (!a.Supporters.SequenceEqual(supporters))
            {
                a = a with { Supporters = supporters,
                    Participants = a.Participants.Concat(supporters).Distinct(StringComparer.Ordinal)
                        .OrderBy(id => id, StringComparer.Ordinal).ToArray() };
                AssociationEvent(HistoryKind.AssociationSupportChanged, a,
                    $"supporters={string.Join(",", supporters)}");
            }
            if (a.Petition == PetitionStatus.Accepted)
            {
                var signatories = a.Signatories!.Select(id => state.Crew.Single(p => p.Id == id)).ToArray();
                bool fulfilled = signatories.All(p => p.IsAlive && p.Agency?.Concern != a.Issue);
                bool failed = signatories.Any(p => !p.IsAlive) ||
                    state.Second - a.RespondedSecond!.Value >= 30 * SecondsPerDay;
                if (fulfilled || failed)
                {
                    a = a with { Petition = fulfilled ? PetitionStatus.Fulfilled : PetitionStatus.Unfulfilled };
                    AssociationEvent(HistoryKind.AssociationPetitionOutcome, a,
                        fulfilled ? "accepted petition fulfilled by sustained recovery of signatories" :
                        "accepted petition not fulfilled within 30 days or a signatory died");
                }
            }
            // Keep accepted petitions under review even if support falls below
            // two; closure never substitutes for a measured outcome.
            if (supporters.Length < 2 && a.Petition != PetitionStatus.Accepted)
            {
                if (a.Petition == PetitionStatus.Open)
                {
                    a = a with { Petition = PetitionStatus.Withdrawn };
                    AssociationEvent(HistoryKind.AssociationPetitionOutcome, a, "petition withdrawn as collective support fell below two");
                }
                a = a with { EndedSecond = state.Second };
                AssociationEvent(HistoryKind.AssociationEnded, a, "collective support fell below two");
            }
            associations[index] = a;
        }
        state = state with { Associations = associations.ToArray() };
    }

    public void RespondToAssociation(string id, bool accept)
    {
        var associations = state.Associations ?? throw new InvalidOperationException("Collective agency is disabled.");
        int index = Array.FindIndex(associations, a => a.Id == id && a.EndedSecond == null && a.Petition == PetitionStatus.Open);
        if (index < 0) throw new InvalidOperationException("No open petition for this association.");
        var a = associations[index];
        var signatories = CurrentSupporters(state, a.Issue);
        if (signatories.Length < 2 || !signatories.SequenceEqual(a.Supporters))
            throw new InvalidOperationException("Petition support has changed; wait for the next daily review.");
        // Validate the entire response on an isolated copy before applying
        // the actual commands, so a rejected petition cannot partially mutate.
        if (accept)
        {
            var trial = Restore(Snapshot());
            trial.ApplyCollectiveRelief(a.Issue, signatories);
            ApplyCollectiveRelief(a.Issue, signatories);
        }
        else
        {
            var ids = signatories.ToHashSet(StringComparer.Ordinal);
            state = state with { Crew = state.Crew.Select(p => ids.Contains(p.Id)
                ? p with { Agency = p.Agency! with { CaptainTrust = Math.Max(-100, p.Agency!.CaptainTrust - 5) } }
                : p).ToArray() };
        }
        var next = associations.ToArray();
        next[index] = a with { Petition = accept ? PetitionStatus.Accepted : PetitionStatus.Declined,
            RespondedSecond = state.Second, Signatories = signatories };
        state = state with { Associations = next };
        AssociationEvent(HistoryKind.AssociationPetitionResponded, next[index],
            accept ? "captain accepted petition; outcome awaits actual recovery" : "captain declined petition; signatories lost trust");
    }

    private void ApplyCollectiveRelief(CrewConcern issue, string[] signatories)
    {
        if (issue == CrewConcern.Rations)
        {
            SetRations(RationPolicy.Normal);
            return;
        }
        // Only adults can be assigned maintenance; retired signatories
        // already have no compulsory shift to release.
        foreach (var id in signatories)
        {
            var p = state.Crew.Single(c => c.Id == id);
            if (p.LifeStage == LifeStage.Adult && p.Agency!.ProtectedRestDays == 0)
                GrantCrewRest(id);
        }
    }

    private static void ValidateCollectiveAgency(WorldState s)
    {
        if (s.Associations == null) return;
        if (!s.CrewAgencyEnabled) throw new InvalidDataException("Collective agency requires personal agency.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<CrewConcern>();
        var crewIds = s.Crew.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        bool ValidMembers(string[]? members) => members != null &&
            members.All(id => id != null && crewIds.Contains(id)) &&
            members.SequenceEqual(members.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal));
        foreach (var a in s.Associations)
        {
            if (a == null || string.IsNullOrWhiteSpace(a.Id) || !ids.Add(a.Id) ||
                a.Issue is not (CrewConcern.Overwork or CrewConcern.Rations) ||
                !Enum.IsDefined(a.Petition) || a.FormedSecond < 0 || a.FormedSecond > s.Second ||
                a.FormedSecond % SecondsPerDay != 0 ||
                !ValidMembers(a.Founders) || a.Founders.Length < 2 || !ValidMembers(a.Supporters) ||
                !ValidMembers(a.Participants) || !a.Founders.All(a.Participants.Contains) ||
                !a.Supporters.All(a.Participants.Contains) ||
                (a.EndedSecond == null && (!active.Add(a.Issue) ||
                    !a.Supporters.SequenceEqual(CurrentSupporters(s, a.Issue)))) ||
                (a.EndedSecond is long end && (end < a.FormedSecond || end > s.Second ||
                    end % SecondsPerDay != 0 || a.Supporters.Length >= 2 || a.Petition is PetitionStatus.Open or PetitionStatus.Accepted)) ||
                (a.Petition == PetitionStatus.Withdrawn && a.EndedSecond == null))
                throw new InvalidDataException("Invalid crew association.");
            bool responded = a.Petition is PetitionStatus.Accepted or PetitionStatus.Declined or PetitionStatus.Fulfilled or PetitionStatus.Unfulfilled;
            if (responded != a.RespondedSecond.HasValue || responded != (a.Signatories != null) ||
                (responded && (!ValidMembers(a.Signatories) || a.Signatories!.Length < 2 ||
                    !a.Signatories.All(a.Participants.Contains) || a.RespondedSecond < a.FormedSecond ||
                    a.RespondedSecond > (a.EndedSecond ?? s.Second))) ||
                (a.EndedSecond == null && a.Petition != PetitionStatus.Accepted && a.Supporters.Length < 2))
                throw new InvalidDataException("Invalid association petition.");
        }
    }
}
