using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SpaceRpg.Simulation;

public enum NarrativeArcKind { CrewLife, Delivery, CivicCrisis, CrewAssociation, CharterBallot, TechnologyDevelopment, FreightHistory, EnterpriseHistory, ColonyHistory, DemographicHistory, PublicWorksHistory }
public enum NarrativeArcStatus { Developing, Completed, Failed }
public sealed record ArcMilestone(string Id, long Second, long? Sequence, string Text);
public sealed record NarrativeArc(string Id, NarrativeArcKind Kind, NarrativeArcStatus Status,
    string Title, string Summary, ArcMilestone[] Milestones, string[] RelatedArcIds);

public sealed partial class SimulationCore
{
    // These references are optional for compatibility with pre-arc saves.
    // Never parse display prose to infer entity identity.
    private static void ValidateHistorySubjects(WorldState s, HistoryEvent e)
    {
        if (e.Subjects is not { } x) return;
        bool Crew(string? id) => id != null && s.Crew.Any(c => c.Id == id);
        bool Port(string? id) => id != null && s.Campaign?.Settlements.Any(p => p.Id == id) == true;
        bool Contract(string? id) => id != null && s.Campaign?.Contracts?.Any(c =>
            c.Id == id && c.PortId == x.PortId && (e.Kind switch
            {
                HistoryKind.ContractAccepted => c.AcceptedSecond == e.Second,
                HistoryKind.ContractDelivered => c.Status == ContractStatus.Delivered && c.ResolvedSecond == e.Second,
                HistoryKind.ContractExpired => c.Status == ContractStatus.Expired && c.ResolvedSecond == e.Second,
                _ => false
            })) == true;
        bool crewOnly = x.PortId == null && x.ContractId == null && x.AssociationId == null && x.BallotId == null;
        bool portOnly = x.CrewId == null && x.OtherCrewId == null && x.AssociationId == null;
        if (x.TechnologyId != null && e.Kind is not (HistoryKind.ResearchAssigned or HistoryKind.ResearchPaused or HistoryKind.TechnologyDiscovered or HistoryKind.TechnologyInstalled or HistoryKind.SettlementTechnologyDiscovered or HistoryKind.SettlementTechnologyInstalled or HistoryKind.TechnologyLicensed))
            throw new InvalidDataException("Unexpected technology history subject.");
        if (x.FreightId != null && e.Kind is not (HistoryKind.FreighterBuilt or HistoryKind.FreightBooked or HistoryKind.FreightDeparted or HistoryKind.FreightArrived or HistoryKind.FreightDelivered or HistoryKind.FreighterLiquidated or HistoryKind.FreighterMothballed))
            throw new InvalidDataException("Unexpected freight history subject.");
        bool valid = e.Kind switch
        {
            HistoryKind.CrewBorn or HistoryKind.CrewMatured or HistoryKind.CrewRetired or HistoryKind.CrewDied or
                HistoryKind.CrewConcernRaised or HistoryKind.CrewConcernResolved or HistoryKind.CrewRestGranted or
                HistoryKind.CrewProjectCompleted or HistoryKind.CrewPriorityChanged or HistoryKind.CrewAmbitionChanged =>
                crewOnly && Crew(x.CrewId) && x.OtherCrewId == null,
            HistoryKind.MentorAssigned => crewOnly && Crew(x.CrewId) && Crew(x.OtherCrewId) && x.CrewId != x.OtherCrewId,
            HistoryKind.EngineeringSuccession => crewOnly && (x.CrewId == null || Crew(x.CrewId)) &&
                (x.OtherCrewId == null || Crew(x.OtherCrewId)) && x.CrewId != x.OtherCrewId,
            HistoryKind.PublicWorksEnabled or HistoryKind.PublicWorkStarted or HistoryKind.PublicWorkCompleted =>
                portOnly && x.ContractId == null && x.BallotId == null && Port(x.PortId) &&
                s.Campaign!.Settlements.Single(p => p.Id == x.PortId).Works is { } works && e.Second >= works.EnabledSecond &&
                (e.Kind == HistoryKind.PublicWorksEnabled ? e.Second == works.EnabledSecond : works.Projects.Any(p =>
                    e.Kind == HistoryKind.PublicWorkStarted ? p.StartedSecond == e.Second : p.CompletedSecond == e.Second)),
            HistoryKind.DemographicsEnabled or HistoryKind.SettlementBirths or HistoryKind.SettlementDeaths or HistoryKind.SettlementTraining or HistoryKind.SettlementDepopulated =>
                portOnly && x.ContractId == null && x.BallotId == null && Port(x.PortId) &&
                s.Campaign!.Settlements.Single(p => p.Id == x.PortId).Demographics is { } demo && e.Second >= demo.EnabledSecond,
            HistoryKind.ColonyFounded => portOnly && x.ContractId == null && x.BallotId == null && Port(x.PortId) &&
                s.Campaign?.Frontier is { Stage: ColonyStage.Founded, Expedition: not null } frontier &&
                frontier.Site.Id == x.PortId && frontier.Expedition.ArrivalSecond == e.Second,
            HistoryKind.EnterpriseFounded => portOnly && x.ContractId == null && x.BallotId == null && Port(x.PortId) &&
                s.Campaign?.Enterprises?.Any(f => f.HomePort == x.PortId && f.FoundedSecond == e.Second) == true,
            HistoryKind.SettlementPolicyChanged or HistoryKind.ConfidenceCrisis or HistoryKind.ConfidenceRecovered or
                HistoryKind.SettlementShortage or HistoryKind.SettlementRecovery or HistoryKind.CargoTraded =>
                portOnly && Port(x.PortId) && x.ContractId == null,
            HistoryKind.ContractAccepted or HistoryKind.ContractDelivered or HistoryKind.ContractExpired =>
                portOnly && Port(x.PortId) && Contract(x.ContractId),
            HistoryKind.AssociationFormed or HistoryKind.AssociationSupportChanged or HistoryKind.AssociationPetitionResponded or
                HistoryKind.AssociationPetitionOutcome or HistoryKind.AssociationEnded =>
                x.CrewId == null && x.OtherCrewId == null && x.PortId == null && x.ContractId == null &&
                x.BallotId == null && x.AssociationId != null && s.Associations?.Any(a => a.Id == x.AssociationId && e.Second >= a.FormedSecond &&
                    e.Second <= (a.EndedSecond ?? s.Second)) == true,
            HistoryKind.CharterBallotOpened or HistoryKind.CharterBallotResolved =>
                x.CrewId == null && x.OtherCrewId == null && x.PortId == null && x.ContractId == null && x.AssociationId == null &&
                x.BallotId != null && s.Constitution?.Ballots?.Any(b => b.Id == x.BallotId &&
                    (e.Kind == HistoryKind.CharterBallotOpened ? e.Second == b.OpenedSecond : b.Status != BallotStatus.Open && e.Second == b.ClosesSecond)) == true,
            HistoryKind.ResearchAssigned or HistoryKind.ResearchPaused or HistoryKind.TechnologyDiscovered or HistoryKind.TechnologyInstalled =>
                x.OtherCrewId == null && x.PortId == null && x.ContractId == null && x.AssociationId == null && x.BallotId == null &&
                (e.Kind == HistoryKind.ResearchAssigned ? Crew(x.CrewId) : x.CrewId == null) &&
                x.TechnologyId != null && s.Research?.Knowledge.Any(k => k.Technology == x.TechnologyId &&
                    (e.Kind == HistoryKind.TechnologyDiscovered ? k.DiscoveredSecond == e.Second :
                    e.Kind == HistoryKind.TechnologyInstalled ? k.InstalledSecond == e.Second : true)) == true,
            HistoryKind.SettlementTechnologyDiscovered or HistoryKind.SettlementTechnologyInstalled or HistoryKind.TechnologyLicensed =>
                x.CrewId == null && x.OtherCrewId == null && x.ContractId == null && x.AssociationId == null && x.BallotId == null &&
                x.TechnologyId != null && Port(x.PortId) &&
                (e.Kind == HistoryKind.TechnologyLicensed
                    ? s.Campaign!.Licenses?.Any(l => l.PortId == x.PortId && l.Technology == x.TechnologyId && l.Second == e.Second) == true
                    : s.Campaign!.Settlements.Single(p => p.Id == x.PortId).Research?.Knowledge.Any(k => k.Technology == x.TechnologyId &&
                        (e.Kind == HistoryKind.SettlementTechnologyDiscovered ? k.KnownSecond == e.Second && !k.Licensed : k.InstalledSecond == e.Second)) == true),
            HistoryKind.FreighterBuilt or HistoryKind.FreightBooked or HistoryKind.FreightDeparted or HistoryKind.FreightArrived or HistoryKind.FreightDelivered or HistoryKind.FreighterLiquidated or HistoryKind.FreighterMothballed =>
                x.CrewId == null && x.OtherCrewId == null && x.PortId == null && x.ContractId == null && x.AssociationId == null &&
                x.BallotId == null && x.TechnologyId == null && x.FreightId != null &&
                s.Campaign?.Freight?.Any(v => v.Id == x.FreightId && e.Second >= v.BuiltSecond &&
                    (e.Kind != HistoryKind.FreighterBuilt || e.Second == v.BuiltSecond)) == true,
            _ => false
        };
        if (!valid) throw new InvalidDataException("Invalid structured history subjects.");
    }

    private static string CrewArcId(string id) => "life:" + id;
    private static string ContractArcId(string id) => "delivery:" + id;
    private static string CivicArcId(long sequence) => "civic-crisis:" + sequence.ToString(CultureInfo.InvariantCulture);
    private static ArcMilestone EventMilestone(HistoryEvent e) => new(
        "history:" + e.Sequence.ToString(CultureInfo.InvariantCulture), e.Second, e.Sequence, e.Kind + ": " + e.Detail);

    // A deterministic projection of immutable historical facts and authoritative
    // persistent identities. No independently mutable story state.
    public NarrativeArc[] GetNarrativeArcs()
    {
        var s = Snapshot();
        var arcs = new List<NarrativeArc>();
        var tagged = s.History.Where(e => e.Subjects != null).ToArray();
        if (s.LifeCycles != null)
        {
            foreach (var person in s.Crew.OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                var events = tagged.Where(e => e.Subjects!.CrewId == person.Id ||
                    e.Subjects.OtherCrewId == person.Id).ToArray();
                var links = new HashSet<string>(StringComparer.Ordinal);
                foreach (string? id in new[] { person.ParentOneId, person.ParentTwoId, person.MentorId })
                    if (id != null && id != person.Id) links.Add(CrewArcId(id));
                foreach (var other in s.Crew.Where(c => c.ParentOneId == person.Id || c.ParentTwoId == person.Id || c.MentorId == person.Id))
                    if (other.Id != person.Id) links.Add(CrewArcId(other.Id));
                foreach (var e in events)
                    foreach (string? id in new[] { e.Subjects!.CrewId, e.Subjects.OtherCrewId })
                        if (id != null && id != person.Id) links.Add(CrewArcId(id));
                foreach (var a in s.Associations ?? Array.Empty<CrewAssociation>())
                    if (a.Participants.Contains(person.Id)) links.Add("association:" + a.Id);
                foreach (var e in events.Where(e => e.Subjects!.TechnologyId != null))
                    links.Add("technology:" + e.Subjects!.TechnologyId);
                string summary = FormattableString.Invariant(
                    $"{person.Name} | Generation {person.Generation + 1} | {person.LifeStage} | Age {person.AgeYearsAt(s.Second)} | Engineering {person.EngineeringSkill}/100.");
                if (person.MentorId != null)
                    summary += $" Recorded mentor: {s.Crew.Single(c => c.Id == person.MentorId).Name}; {person.MentoredDays} mentored days in total.";
                if (person.Agency is { } agency)
                    summary += FormattableString.Invariant($" Ambition: {agency.Ambition}; captain trust {agency.CaptainTrust}; projects {agency.CompletedProjects}; experienced {agency.ReducedRationDays} reduced-ration days and {agency.OverworkedDays} overworked days.");
                if (s.LifeCycles.ChiefEngineerId == person.Id) summary += " Current chief engineer.";
                var milestones = events.Select(EventMilestone).ToList();
                // A saved birth timestamp is evidence even without a tagged event.
                if (!events.Any(e => e.Kind == HistoryKind.CrewBorn && e.Subjects!.CrewId == person.Id))
                    milestones.Insert(0, new ArcMilestone("birth:" + person.Id, person.BirthSecond, null,
                        "Birth timestamp from resident record."));
                if (person.DeathSecond is long death && !events.Any(e => e.Kind == HistoryKind.CrewDied && e.Subjects!.CrewId == person.Id))
                    milestones.Add(new ArcMilestone("death:" + person.Id, death, null, "Death timestamp from resident record."));
                arcs.Add(new NarrativeArc(CrewArcId(person.Id), NarrativeArcKind.CrewLife,
                    person.IsAlive ? NarrativeArcStatus.Developing : NarrativeArcStatus.Completed,
                    "Life of " + person.Name, summary, milestones.ToArray(),
                    links.OrderBy(id => id, StringComparer.Ordinal).ToArray()));
            }
        }
        if (s.Campaign is { } campaign)
        {
            var contracts = campaign.Contracts ?? Array.Empty<DeliveryContract>();
            var episodes = new List<(HistoryEvent Start, HistoryEvent? End)>();
            foreach (var port in campaign.Settlements)
            {
                HistoryEvent? open = null;
                foreach (var e in tagged.Where(e => e.Subjects!.PortId == port.Id &&
                    e.Kind is HistoryKind.ConfidenceCrisis or HistoryKind.ConfidenceRecovered))
                {
                    if (e.Kind == HistoryKind.ConfidenceCrisis && open == null) open = e;
                    else if (e.Kind == HistoryKind.ConfidenceRecovered && open != null)
                    {
                        episodes.Add((open, e));
                        open = null;
                    }
                }
                if (open != null) episodes.Add((open, null));
            }
            // Match delivery events by exact port, contract and sequence window.
            // Temporal overlap is not a claim that one delivery caused recovery.
            bool During(HistoryEvent e, (HistoryEvent Start, HistoryEvent? End) episode) =>
                e.Subjects!.PortId == episode.Start.Subjects!.PortId &&
                e.Sequence >= episode.Start.Sequence &&
                (episode.End == null || e.Sequence <= episode.End.Sequence);
            var deliveries = tagged.Where(e => e.Kind == HistoryKind.ContractDelivered).ToArray();
            foreach (var c in contracts.OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                var port = campaign.Settlements.Single(p => p.Id == c.PortId);
                var events = tagged.Where(e => e.Subjects!.ContractId == c.Id).ToArray();
                var milestones = events.Select(EventMilestone).ToList();
                if (!events.Any(e => e.Kind == HistoryKind.ContractAccepted))
                    milestones.Insert(0, new ArcMilestone("accepted:" + c.Id, c.AcceptedSecond, null, "Acceptance timestamp from contract record."));
                if (c.ResolvedSecond is long resolved && !events.Any(e => e.Kind is HistoryKind.ContractDelivered or HistoryKind.ContractExpired))
                    milestones.Add(new ArcMilestone("resolved:" + c.Id, resolved, null, "Resolution from contract record: " + c.Status));
                var related = episodes.Where(ep => deliveries.Any(e => e.Subjects!.ContractId == c.Id && During(e, ep)))
                    .Select(ep => CivicArcId(ep.Start.Sequence)).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                arcs.Add(new NarrativeArc(ContractArcId(c.Id), NarrativeArcKind.Delivery,
                    c.Status == ContractStatus.Accepted ? NarrativeArcStatus.Developing :
                    c.Status == ContractStatus.Delivered ? NarrativeArcStatus.Completed : NarrativeArcStatus.Failed,
                    $"A commitment to {port.Name}", FormattableString.Invariant(
                        $"{c.Kilograms} kg {c.Cargo}; {c.RewardCredits} credits; {c.Status}; deadline day {c.DeadlineSecond / SecondsPerDay}."),
                    milestones.ToArray(), related));
            }
            foreach (var ep in episodes)
            {
                var port = campaign.Settlements.Single(p => p.Id == ep.Start.Subjects!.PortId);
                var events = tagged.Where(e => During(e, ep) &&
                    e.Kind is HistoryKind.ConfidenceCrisis or HistoryKind.ConfidenceRecovered or
                    HistoryKind.SettlementPolicyChanged or HistoryKind.SettlementShortage or HistoryKind.SettlementRecovery or
                    HistoryKind.ContractDelivered).ToArray();
                var related = events.Where(e => e.Kind == HistoryKind.ContractDelivered)
                    .Select(e => ContractArcId(e.Subjects!.ContractId!)).Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
                arcs.Add(new NarrativeArc(CivicArcId(ep.Start.Sequence), NarrativeArcKind.CivicCrisis,
                    ep.End == null ? NarrativeArcStatus.Developing : NarrativeArcStatus.Completed,
                    $"Confidence crisis at {port.Name}",
                    (ep.End == null ? "Recorded crisis has no tagged recovery yet." : "Recorded crisis ended with a confidence recovery.") +
                    (related.Length == 0 ? "" : " Contract deliveries occurred during this episode; overlap does not establish causation."),
                    events.Select(EventMilestone).ToArray(), related));
            }
        }
        foreach (var a in s.Associations ?? Array.Empty<CrewAssociation>())
        {
            var events = tagged.Where(e => e.Subjects!.AssociationId == a.Id).Select(EventMilestone).ToArray();
            var status = a.EndedSecond == null ? NarrativeArcStatus.Developing :
                a.Petition == PetitionStatus.Fulfilled ? NarrativeArcStatus.Completed :
                a.Petition is PetitionStatus.Declined or PetitionStatus.Unfulfilled ? NarrativeArcStatus.Failed : NarrativeArcStatus.Completed;
            arcs.Add(new NarrativeArc("association:" + a.Id, NarrativeArcKind.CrewAssociation, status,
                "Crew association: " + a.Issue,
                $"Petition {a.Petition}; {a.Supporters.Length} supporters at last review; {a.Participants.Length} historical participants.",
                events, a.Participants.Select(CrewArcId).Concat((s.Constitution?.Ballots ?? Array.Empty<CharterBallot>())
                    .Where(b => b.AssociationId == a.Id).Select(b => "charter:" + b.Id)).ToArray()));
        }
        foreach (var b in s.Constitution?.Ballots ?? Array.Empty<CharterBallot>())
        {
            var milestones = tagged.Where(e => e.Subjects!.BallotId == b.Id).Select(EventMilestone).ToArray();
            arcs.Add(new NarrativeArc("charter:" + b.Id, NarrativeArcKind.CharterBallot,
                b.Status == BallotStatus.Open ? NarrativeArcStatus.Developing : b.Status == BallotStatus.Ratified
                    ? NarrativeArcStatus.Completed : NarrativeArcStatus.Failed,
                "Constitutional amendment: " + b.Amendment,
                b.Status + (b.Votes == null ? $"; closes day {b.ClosesSecond / SecondsPerDay}" :
                    $"; {b.Votes.Count(v => v.Support)}/{b.Votes.Length} eligible residents voted in favor."),
                milestones, new[] { "association:" + b.AssociationId }.Concat((b.Votes ?? Array.Empty<CivicVote>())
                    .Select(v => CrewArcId(v.CrewId))).ToArray()));
        }
        foreach (var entry in s.Research?.Knowledge ?? Array.Empty<TechnologyRecord>())
        {
            var events = tagged.Where(e => e.Subjects!.TechnologyId == entry.Technology &&
                (e.Subjects.PortId == null || e.Kind == HistoryKind.TechnologyLicensed)).ToArray();
            if (events.Length == 0 && entry.ResearchSeconds == 0 && entry.DiscoveredSecond == null) continue;
            var spec = ResearchSpecification(entry.Technology);
            string summary = FormattableString.Invariant(
                $"{entry.ResearchSeconds / 86400.0:F1}/{spec.RequiredDays} locally researched days; ") +
                (entry.LicensedFrom == null ? "" : "Licensed from " + entry.LicensedFrom + "; ") +
                (entry.DiscoveredSecond == null ? "not discovered" : entry.InstalledSecond == null ? "knowledge archived, not installed" :
                    TechnologyOperational(s, entry.Technology) ? "installed and operational" : "knowledge retained, installed capability suspended");
            arcs.Add(new NarrativeArc("technology:" + entry.Technology, NarrativeArcKind.TechnologyDevelopment,
                entry.DiscoveredSecond == null ? NarrativeArcStatus.Developing : NarrativeArcStatus.Completed,
                "Technology: " + entry.Technology, summary, events.Select(EventMilestone).ToArray(),
                events.Where(e => e.Subjects!.CrewId != null).Select(e => CrewArcId(e.Subjects!.CrewId!))
                    .Concat((s.Campaign?.Licenses ?? Array.Empty<TechnologyLicense>()).Where(l => l.Technology == entry.Technology)
                        .Select(l => "station-tech:" + l.PortId + ":" + l.Technology))
                    .Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray()));
        }
        foreach (var port in s.Campaign?.Settlements ?? Array.Empty<Settlement>())
            foreach (var entry in port.Research?.Knowledge ?? Array.Empty<StationTechnology>())
            {
                var events = tagged.Where(e => e.Subjects!.PortId == port.Id && e.Subjects.TechnologyId == entry.Technology).ToArray();
                if (events.Length == 0 && entry.ResearchDays == 0 && entry.KnownSecond == null) continue;
                int required = ResearchSpecification(entry.Technology).RequiredDays * port.Research!.ResearchScale;
                string summary = $"{entry.ResearchDays}/{required} local research days; " +
                    (entry.KnownSecond == null ? "not discovered" : entry.Licensed ? "licensed from ship" : "independently discovered") +
                    (entry.InstalledSecond == null ? "; not installed" : "; installed");
                arcs.Add(new NarrativeArc("station-tech:" + port.Id + ":" + entry.Technology, NarrativeArcKind.TechnologyDevelopment,
                    entry.KnownSecond == null ? NarrativeArcStatus.Developing : NarrativeArcStatus.Completed,
                    port.Name + ": " + entry.Technology, summary, events.Select(EventMilestone).ToArray(),
                    (s.Campaign!.Licenses ?? Array.Empty<TechnologyLicense>()).Any(l => l.PortId == port.Id && l.Technology == entry.Technology)
                        ? new[] { "technology:" + entry.Technology } : Array.Empty<string>()));
            }
        foreach (var vessel in s.Campaign?.Freight ?? Array.Empty<FreightVessel>())
            arcs.Add(new NarrativeArc("fleet:" + vessel.Id, NarrativeArcKind.FreightHistory, vessel.Stage == FreightStage.Retired ? NarrativeArcStatus.Completed : NarrativeArcStatus.Developing,
                vessel.Id, $"Owner {vessel.OwnerPort}; location {vessel.PortId}; {vessel.Stage}; completed trips {vessel.CompletedTrips}.",
                tagged.Where(e => e.Subjects!.FreightId == vessel.Id).Select(EventMilestone).ToArray(),
                s.Campaign!.Enterprises == null ? Array.Empty<string>() : new[] { "enterprise:" + vessel.OwnerPort }));
        foreach (var firm in s.Campaign?.Enterprises ?? Array.Empty<FreightEnterprise>())
        {
            var ships = s.Campaign!.Freight!.Where(v => v.OwnerPort == firm.HomePort).ToArray();
            var ids = ships.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
            var events = tagged.Where(e => (e.Kind == HistoryKind.EnterpriseFounded && e.Subjects!.PortId == firm.HomePort) ||
                (e.Subjects!.FreightId != null && ids.Contains(e.Subjects.FreightId))).ToArray();
            arcs.Add(new NarrativeArc("enterprise:" + firm.HomePort, NarrativeArcKind.EnterpriseHistory,
                NarrativeArcStatus.Developing, "Freight enterprise: " + firm.HomePort,
                FormattableString.Invariant($"Cash {firm.Credits} credits; founding capital {firm.CapitalCredits}; earned revenue {firm.Revenue}; procurement {firm.Procurement}; construction {firm.Construction}; berth fees {firm.BerthFees}; salvage {firm.LiquidationProceeds}; active hulls {ships.Count(v => v.Stage != FreightStage.Retired)}."),
                events.Select(EventMilestone).ToArray(), ships.Select(v => "fleet:" + v.Id).ToArray()));
        }
        if (s.Campaign?.Frontier is { Expedition: not null } frontier)
        {
            var e = frontier.Expedition;
            // Only one frontier expedition is supported; its exact timestamps
            // identify the three lifecycle events without parsing display text.
            var events = s.History.Where(h => (h.Kind == HistoryKind.ColonyCommissioned && h.Second == e.BookedSecond) ||
                (h.Kind == HistoryKind.ColonyDeparted && h.Second == e.DepartureSecond) ||
                (h.Kind == HistoryKind.ColonyFounded && h.Second == e.ArrivalSecond)).ToArray();
            arcs.Add(new NarrativeArc("colony:" + frontier.Site.Id, NarrativeArcKind.ColonyHistory,
                frontier.Stage == ColonyStage.Founded ? NarrativeArcStatus.Completed : NarrativeArcStatus.Developing,
                frontier.Site.Name, $"{e.Settlers} settlers from {e.SponsorPort}; {frontier.Stage}; capital {e.Credits} credits.",
                events.Select(EventMilestone).ToArray(), Array.Empty<string>()));
        }
        foreach (var port in s.Campaign?.Settlements ?? Array.Empty<Settlement>())
        {
            if (port.Demographics is not { } d) continue;
            arcs.Add(new NarrativeArc("population:" + port.Id, NarrativeArcKind.DemographicHistory,
                port.Industry!.Population == 0 ? NarrativeArcStatus.Failed : NarrativeArcStatus.Developing,
                port.Name + ": population",
                $"Residents {port.Industry.Population}/{d.HousingCapacity}; working adults {WorkingPopulation(port)}; skilled {SkilledPopulation(port)}; births {d.Births}; deaths {d.Deaths}; emigrants {d.Emigrants}.",
                tagged.Where(e => e.Subjects!.PortId == port.Id && e.Kind is HistoryKind.DemographicsEnabled or HistoryKind.SettlementBirths or HistoryKind.SettlementDeaths or HistoryKind.SettlementTraining or HistoryKind.SettlementDepopulated)
                    .Select(EventMilestone).ToArray(), Array.Empty<string>()));
        }
        foreach (var port in s.Campaign?.Settlements ?? Array.Empty<Settlement>())
        {
            if (port.Works is not { } w) continue;
            var active = ActiveWork(port);
            arcs.Add(new NarrativeArc("works:" + port.Id, NarrativeArcKind.PublicWorksHistory,
                port.Industry!.Population == 0 ? NarrativeArcStatus.Failed : NarrativeArcStatus.Developing,
                port.Name + ": public infrastructure",
                $"Completed {w.Projects.Count(p => p.CompletedSecond != null)} projects; housing {port.Demographics!.HousingCapacity}; annual training capacity {AnnualTrainingCapacity(port)}; " +
                (active == null ? "no active project" : $"{active.Kind} {active.DaysWorked}/{PublicWorkSpecification(active.Kind).Days} staffed days"),
                tagged.Where(e => e.Subjects!.PortId == port.Id && e.Kind is HistoryKind.PublicWorksEnabled or HistoryKind.PublicWorkStarted or HistoryKind.PublicWorkCompleted)
                    .Select(EventMilestone).ToArray(), new[] { "population:" + port.Id }));
        }
        return arcs.OrderBy(a => a.Id, StringComparer.Ordinal).ToArray();
    }

    public string ExportNarrativeArcs() => System.Text.Json.JsonSerializer.Serialize(GetNarrativeArcs(),
        new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
}
