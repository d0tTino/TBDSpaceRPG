using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum CharterAmendment { CompulsoryRest, RationSafeguard }
public enum BallotStatus { Open, Ratified, Rejected }
public sealed record CivicVote(string CrewId, bool Support, long RelevantExperienceDays);
public sealed record CharterBallot(string Id, CharterAmendment Amendment, string AssociationId,
    long OpenedSecond, long ClosesSecond, BallotStatus Status = BallotStatus.Open, CivicVote[]? Votes = null);
public sealed record ShipConstitution(long FoundedSecond, bool CompulsoryRest = false,
    bool RationSafeguard = false, CharterBallot[]? Ballots = null);

public sealed partial class SimulationCore
{
    public void EnableShipConstitution()
    {
        if (state.Associations == null || state.Constitution != null)
            throw new InvalidOperationException("A constitution requires collective agency and can be founded only once.");
        state = state with { Constitution = new ShipConstitution(state.Second, Ballots: Array.Empty<CharterBallot>()) };
        Record(HistoryKind.ShipConstitutionFounded, "Residents established a procedure for binding amendments.");
    }

    private static ShipConstitution? CloneConstitution(ShipConstitution? constitution) =>
        constitution == null ? null : constitution with { Ballots = constitution.Ballots?.Select(b =>
            b with { Votes = b.Votes?.ToArray() }).ToArray() };

    private static bool Ratified(ShipConstitution c, CharterAmendment amendment) =>
        amendment == CharterAmendment.CompulsoryRest ? c.CompulsoryRest : c.RationSafeguard;

    private static CharterAmendment AmendmentFor(CrewConcern issue) =>
        issue == CrewConcern.Overwork ? CharterAmendment.CompulsoryRest : CharterAmendment.RationSafeguard;

    // The emergency exception is based on food at normal rations, not the
    // minimum of water and food. It permits reduction before starvation.
    public long NormalRationFoodRunway()
    {
        var normal = state with { Rations = RationPolicy.Normal };
        if (normal.Economy != null) return FoodRunway(normal, CalculateEconomy(normal));
        return Runway(normal.FoodUnits, checked(normal.Rates.FoodGramsPerPersonDay * normal.Crew.LongCount(p => p.IsAlive)));
    }

    private bool CanReduceRations() => state.Constitution?.RationSafeguard != true ||
        NormalRationFoodRunway() < 30 * SecondsPerDay;

    private bool CompulsoryRestRequired(CrewMember p) =>
        state.Constitution?.CompulsoryRest == true && p.Fatigue >= 75;

    // Existing orders are constrained too; checking only new commands would
    // let a captain issue a permanent order before the amendment passes.
    private void EnforceCompulsoryRest()
    {
        if (state.Constitution?.CompulsoryRest != true ||
            state.Maintenance is not { Mode: CrewManagementMode.CaptainOrders } m) return;
        bool Remove(string? id) => id != null && state.Crew.Any(p => p.Id == id && CompulsoryRestRequired(p));
        bool lead = Remove(m.LeadId), assistant = Remove(m.AssistantId);
        if (!lead && !assistant) return;
        state = state with { Maintenance = m with
        {
            LeadId = lead ? (assistant ? null : m.AssistantId) : m.LeadId,
            AssistantId = lead || assistant ? null : m.AssistantId
        }};
        Record(HistoryKind.CharterRestEnforced, "Compulsory assignments released for exhausted residents.");
    }

    private void ResolveShipConstitution()
    {
        if (state.Constitution is not { } c) return;
        var ballots = c.Ballots!.ToList();
        for (int index = 0; index < ballots.Count; index++)
        {
            var ballot = ballots[index];
            if (ballot.Status != BallotStatus.Open || ballot.ClosesSecond > state.Second) continue;
            // Universal adult franchise, including retirees; each living
            // resident votes once. Evidence is captured at the vote itself.
            var votes = state.Crew.Where(p => p.IsAlive && p.LifeStage != LifeStage.Child)
                .OrderBy(p => p.Id, StringComparer.Ordinal).Select(p =>
                {
                    var a = p.Agency!;
                    long experience = ballot.Amendment == CharterAmendment.CompulsoryRest ? a.OverworkedDays : a.ReducedRationDays;
                    return new CivicVote(p.Id, experience >= (ballot.Amendment == CharterAmendment.CompulsoryRest ? 3 : 7), experience);
                }).ToArray();
            bool passed = votes.Count(v => v.Support) * 2 > votes.Length;
            ballot = ballot with { Status = passed ? BallotStatus.Ratified : BallotStatus.Rejected, Votes = votes };
            ballots[index] = ballot;
            if (passed)
                c = ballot.Amendment == CharterAmendment.CompulsoryRest ? c with { CompulsoryRest = true } : c with { RationSafeguard = true };
            Record(HistoryKind.CharterBallotResolved, $"{ballot.Id}: {ballot.Amendment}; {ballot.Status}; {votes.Count(v => v.Support)}/{votes.Length} support",
                new HistorySubjects(BallotId: ballot.Id));
        }
        // An unresolved organized concern can sponsor a binding amendment.
        // Failed referenda have a 30-day cooldown, and ratified rights persist.
        foreach (var a in state.Associations!.Where(a => a.EndedSecond == null && a.Supporters.Length >= 2)
            .OrderBy(a => a.Id, StringComparer.Ordinal))
        {
            var amendment = AmendmentFor(a.Issue);
            if (Ratified(c, amendment) || ballots.Any(b => b.Amendment == amendment &&
                (b.Status == BallotStatus.Open || state.Second - b.ClosesSecond < 30 * SecondsPerDay))) continue;
            if (state.Second > long.MaxValue - 7 * SecondsPerDay) continue;
            var ballot = new CharterBallot("ballot-" + (history.Count + 1L), amendment, a.Id,
                state.Second, state.Second + 7 * SecondsPerDay);
            ballots.Add(ballot);
            Record(HistoryKind.CharterBallotOpened, $"{ballot.Id}: {amendment}; sponsored by {a.Id}",
                new HistorySubjects(BallotId: ballot.Id));
        }
        state = state with { Constitution = c with { Ballots = ballots.ToArray() } };
        EnforceCompulsoryRest();
        if (state.Rations == RationPolicy.Reduced && !CanReduceRations())
        {
            SetRations(RationPolicy.Normal);
            Record(HistoryKind.CharterRationsEnforced, "Normal rations restored: emergency food-runway exception no longer applies.");
        }
    }

    private static void ValidateShipConstitution(WorldState s)
    {
        if (s.Constitution is not { } c) return;
        if (s.Associations == null || c.FoundedSecond < 0 || c.FoundedSecond > s.Second || c.Ballots == null)
            throw new InvalidDataException("Invalid ship constitution.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var open = new HashSet<CharterAmendment>();
        foreach (var b in c.Ballots)
        {
            if (b == null || string.IsNullOrWhiteSpace(b.Id) || !ids.Add(b.Id) ||
                !Enum.IsDefined(b.Amendment) || !Enum.IsDefined(b.Status) ||
                b.OpenedSecond < c.FoundedSecond || b.OpenedSecond > s.Second ||
                b.OpenedSecond % SecondsPerDay != 0 ||
                (decimal)b.ClosesSecond - b.OpenedSecond != 7 * SecondsPerDay ||
                !s.Associations.Any(a => a.Id == b.AssociationId && AmendmentFor(a.Issue) == b.Amendment &&
                    a.FormedSecond <= b.OpenedSecond && (a.EndedSecond == null || a.EndedSecond > b.OpenedSecond)))
                throw new InvalidDataException("Invalid amendment ballot.");
            if (b.Status == BallotStatus.Open)
            {
                if (b.Votes != null || b.ClosesSecond <= s.Second || !open.Add(b.Amendment) || Ratified(c, b.Amendment))
                    throw new InvalidDataException("Invalid open ballot.");
                continue;
            }
            if (b.ClosesSecond > s.Second || b.Votes == null ||
                b.Votes.Any(v => v == null || v.RelevantExperienceDays < 0 ||
                    v.RelevantExperienceDays > b.ClosesSecond / SecondsPerDay ||
                    v.Support != (v.RelevantExperienceDays >= (b.Amendment == CharterAmendment.CompulsoryRest ? 3 : 7)) ||
                    !s.Crew.Any(p => p.Id == v.CrewId && (decimal)b.ClosesSecond - p.BirthSecond >=
                        s.LifeCycles!.AdultAge * (decimal)SecondsPerYear &&
                        (p.DeathSecond == null || p.DeathSecond > b.ClosesSecond))) ||
                !b.Votes.Select(v => v.CrewId).SequenceEqual(b.Votes.Select(v => v.CrewId)
                    .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal)) ||
                !b.Votes.Select(v => v.CrewId).SequenceEqual(s.Crew.Where(p =>
                    (decimal)b.ClosesSecond - p.BirthSecond >= s.LifeCycles!.AdultAge * (decimal)SecondsPerYear &&
                    (p.DeathSecond == null || p.DeathSecond > b.ClosesSecond)).Select(p => p.Id).OrderBy(id => id, StringComparer.Ordinal)) ||
                (b.Status == BallotStatus.Ratified) != (b.Votes.Count(v => v.Support) * 2 > b.Votes.Length))
                throw new InvalidDataException("Invalid recorded ballot result.");
        }
        foreach (var amendment in Enum.GetValues<CharterAmendment>())
            if (c.Ballots.Count(b => b.Amendment == amendment && b.Status == BallotStatus.Ratified) !=
                (Ratified(c, amendment) ? 1 : 0)) throw new InvalidDataException("Ratified rights must have a recorded vote.");
    }
}
