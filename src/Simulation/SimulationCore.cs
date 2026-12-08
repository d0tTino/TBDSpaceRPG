using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SpaceRpg.Simulation;

public enum VoyageStage { Idle, Waiting, InFlight, Arrived }
[Flags]
public enum ResourceShortage { None = 0, Food = 1, Water = 2 }
public enum HistoryKind { VoyageScheduled, Departed, Arrived, SuppliesExhausted, Resupplied, RationPolicyChanged, MaintenanceAssigned, SystemDegraded, SystemRestored, CrewManagementChanged, CrewConflict, CrewBondFormed, LifeCyclesEnabled, CrewBorn, CrewMatured, CrewRetired, CrewDied, MentorAssigned, EngineeringSuccession, EconomyEnabled, PowerPolicyChanged, InfrastructureBuilt, EconomyStocked, CampaignStarted, SettlementDocked, CargoTraded, SettlementIndustryEnabled, SettlementShortage, SettlementRecovery, ContractAccepted, ContractDelivered, ContractExpired, GovernanceEnabled, SettlementPolicyChanged, ConfidenceCrisis, ConfidenceRecovered, DiplomaticRelationsChanged, ShipReputationChanged, DirectorDecision, CrewAgencyEnabled, CrewConcernRaised, CrewConcernResolved, CrewRestGranted, CrewProjectCompleted, CrewPriorityChanged, CrewAmbitionChanged, CollectiveAgencyEnabled, AssociationFormed, AssociationSupportChanged, AssociationPetitionResponded, AssociationPetitionOutcome, AssociationEnded, ShipConstitutionFounded, CharterBallotOpened, CharterBallotResolved, CharterRestEnforced, CharterRationsEnforced, ResearchEnabled, LaboratoryBuilt, ResearchAssigned, ResearchPaused, TechnologyDiscovered, TechnologyInstalled, SettlementResearchEnabled, SettlementTechnologyDiscovered, SettlementTechnologyInstalled, TechnologyLicensed, FreightEnabled, FreighterBuilt, FreightBooked, FreightDeparted, FreightArrived, FreightDelivered, EnterpriseFounded, FreighterLiquidated, FreighterMothballed, FrontierEnabled, ColonyCommissioned, ColonyDeparted, ColonyFounded, DemographicsEnabled, SettlementBirths, SettlementDeaths, SettlementTraining, SettlementDepopulated, PublicWorksEnabled, PublicWorkStarted, PublicWorkCompleted }
public enum RationPolicy { Normal, Reduced }
public enum CrewManagementMode { Manual, Autonomous, CaptainOrders }
public enum CrewPriority { Duty, Learning, Social, Rest }
public enum CrewActivity { Routine, Maintenance, Rest, Study, Socialize, Research }
public enum LifeStage { Adult, Child, Retired, Deceased }

public sealed record CrewMember(string Id, string Name, string Role, long BirthSecond,
    long MoraleUnits = 8640000, int RationStressPerDay = 2, int EngineeringSkill = 30, int MaintenanceShifts = 0,
    CrewPriority Priority = CrewPriority.Duty, int Fatigue = 0,
    CrewActivity LastActivity = CrewActivity.Routine, int StudyDays = 0,
    LifeStage LifeStage = LifeStage.Adult, string? ParentOneId = null, string? ParentTwoId = null,
    string? MentorId = null, int MentoredDays = 0, long? DeathSecond = null, int Generation = 0, CrewAgency? Agency = null)
{
    public decimal Morale => MoraleUnits / 86400m;
    public bool IsAlive => LifeStage != LifeStage.Deceased;
    public long AgeYearsAt(long second) => (long)(((decimal)(DeathSecond ?? second) - BirthSecond) / SimulationCore.SecondsPerYear);
}
public sealed record CrewRelationship(string FirstId, string SecondId, int Trust, long SharedShifts, int Affinity = 0, long SocialDays = 0);
public sealed record MaintenanceState(int ConditionBasisPoints, string? LeadId, string? AssistantId,
    CrewRelationship[] Relationships, long CompletedShifts = 0, CrewManagementMode Mode = CrewManagementMode.Manual);
public sealed record SupplyForecast(long SecondsUntilShortage, long? SecondsToArrival,
    double? FoodBalanceAtArrivalGrams, double? WaterBalanceAtArrivalGrams,
    ResourceShortage LimitingSupply);
public sealed record ConsumptionRates(long FoodGramsPerPersonDay, long WaterGramsPerPersonDay);
public sealed record TransferParameters(double OriginRadiusKm, double DestinationRadiusKm,
    double CentralMu, double OriginAngle, double DestinationAngle,
    long WetMassGrams, double SpecificImpulseSeconds);
public sealed record VoyageSchedule(
    string Destination, long StartSecond, long DepartureSecond, long ArrivalSecond,
    long DepartureFuelGrams, long ArrivalFuelGrams, TransferParameters? Transfer = null);
public sealed record HistorySubjects(string? CrewId = null, string? OtherCrewId = null, string? PortId = null, string? ContractId = null, string? AssociationId = null, string? BallotId = null, Technology? TechnologyId = null, string? FreightId = null);
public sealed record HistoryEvent(long Sequence, long Second, HistoryKind Kind, string Detail, HistorySubjects? Subjects = null);

// Food and water are stored in gram-seconds (one gram = 86400 units).
// This integer representation makes time acceleration independent of step size.
public sealed record WorldState(
    int SchemaVersion, long Second, long FoodUnits, long WaterUnits, long FuelGrams,
    ConsumptionRates Rates, CrewMember[] Crew, VoyageSchedule? Voyage,
    VoyageStage Stage, ResourceShortage Blocked, HistoryEvent[] History,
    RationPolicy Rations = RationPolicy.Normal, MaintenanceState? Maintenance = null, LifeCycleState? LifeCycles = null, EconomyState? Economy = null, CampaignState? Campaign = null, bool CrewAgencyEnabled = false, CrewAssociation[]? Associations = null, ShipConstitution? Constitution = null, ResearchState? Research = null)
{
    public decimal FoodGrams => FoodUnits / 86400m;
    public decimal WaterGrams => WaterUnits / 86400m;
}

public sealed partial class SimulationCore
{
    public const long SecondsPerDay = 86400;
    private WorldState state;
    private readonly List<HistoryEvent> history;
    private const long MaxMorale = 100 * SecondsPerDay;
    private long LivingPopulation => state.Crew.LongCount(c => c.IsAlive);
    private long FoodRate => checked(EffectiveFoodPerPerson(state.Rates, state.Rations) * LivingPopulation);
    public const int DegradedThreshold = 6000;
    private long WaterRate => checked(WaterPerPerson(state.Rates, state.Maintenance) * LivingPopulation);
    private static long WaterPerPerson(ConsumptionRates rates, MaintenanceState? maintenance) =>
        maintenance != null && maintenance.ConditionBasisPoints < DegradedThreshold
            ? checked(rates.WaterGramsPerPersonDay + rates.WaterGramsPerPersonDay / 4)
            : rates.WaterGramsPerPersonDay;
    private static MaintenanceState? CloneMaintenance(MaintenanceState? value) =>
        value == null ? null : value with { Relationships = value.Relationships.ToArray() };
    private static long EffectiveFoodPerPerson(ConsumptionRates rates, RationPolicy policy) =>
        policy == RationPolicy.Reduced
            ? rates.FoodGramsPerPersonDay - rates.FoodGramsPerPersonDay / 4
            : rates.FoodGramsPerPersonDay;

    private SimulationCore(WorldState snapshot)
    {
        Validate(snapshot);
        state = snapshot with { Crew = snapshot.Crew.ToArray(), History = Array.Empty<HistoryEvent>(),
            Maintenance = CloneMaintenance(snapshot.Maintenance), Campaign = CloneCampaign(snapshot.Campaign), Associations = CloneAssociations(snapshot.Associations), Constitution = CloneConstitution(snapshot.Constitution), Research = CloneResearch(snapshot.Research) };
        history = new List<HistoryEvent>(snapshot.History);
    }

    public static SimulationCore Create(IEnumerable<CrewMember> crew, ConsumptionRates rates,
        long foodGrams, long waterGrams, long fuelGrams)
    {
        ArgumentNullException.ThrowIfNull(crew);
        return Restore(new WorldState(1, 0, ToUnits(foodGrams), ToUnits(waterGrams),
            fuelGrams, rates, crew.ToArray(), null, VoyageStage.Idle,
            ResourceShortage.None, Array.Empty<HistoryEvent>()));
    }

    public static SimulationCore Restore(WorldState snapshot) => new(snapshot);
    public WorldState Snapshot() => state with { Crew = state.Crew.ToArray(), History = history.ToArray(),
        Maintenance = CloneMaintenance(state.Maintenance), Campaign = CloneCampaign(state.Campaign), Associations = CloneAssociations(state.Associations), Constitution = CloneConstitution(state.Constitution), Research = CloneResearch(state.Research) };

    private static long ToUnits(long grams)
    {
        if (grams < 0) throw new ArgumentOutOfRangeException(nameof(grams));
        return checked(grams * SecondsPerDay);
    }

    public void ScheduleVoyage(string destination, long waitSeconds, long flightSeconds,
        long departureFuelGrams, long arrivalFuelGrams, TransferParameters? transfer = null)
    {
        if (state.Stage is VoyageStage.Waiting or VoyageStage.InFlight)
            throw new InvalidOperationException("A voyage is already active.");
        if (state.Blocked != ResourceShortage.None)
            throw new InvalidOperationException("Resolve the supply shortage first.");
        if (string.IsNullOrWhiteSpace(destination) || waitSeconds < 0 || flightSeconds <= 0 ||
            departureFuelGrams < 0 || arrivalFuelGrams < 0)
            throw new ArgumentException("Invalid voyage parameters.");
        ValidateTransfer(transfer);
        ValidateCampaignDeparture(destination, transfer);
        if (checked(departureFuelGrams + arrivalFuelGrams) > state.FuelGrams)
            throw new InvalidOperationException("Insufficient propellant for both burns.");

        long departure = checked(state.Second + waitSeconds);
        long arrival = checked(departure + flightSeconds);
        var voyage = new VoyageSchedule(destination, state.Second, departure, arrival,
            departureFuelGrams, arrivalFuelGrams, transfer);
        state = state with { Voyage = voyage, Stage = VoyageStage.Waiting,
            Campaign = state.Campaign is { } campaign ? campaign with { Docked = false } : null };
        Record(HistoryKind.VoyageScheduled, destination);
        ProcessBoundary();
    }

    // Advances to the earliest requested time, burn boundary or resource shortage.
    // No resource ever becomes negative; a shortage stops the clock until resupply.
    public long AdvanceTo(long targetSecond)
    {
        if (targetSecond < state.Second) throw new ArgumentOutOfRangeException(nameof(targetSecond));
        while (state.Second < targetSecond)
        {
            if (state.Blocked != ResourceShortage.None) break;
            long boundary = state.Stage switch
            {
                VoyageStage.Waiting => state.Voyage!.DepartureSecond,
                VoyageStage.InFlight => state.Voyage!.ArrivalSecond,
                _ => targetSecond
            };
            boundary = NextColonyBoundary(NextFreightBoundary(boundary));
            // Work is resolved on fixed world-day boundaries, not render frames.
            bool activeMaintenance = state.Maintenance != null &&
                (state.LifeCycles != null || state.Stage is VoyageStage.Waiting or VoyageStage.InFlight);
            bool daily = activeMaintenance || state.LifeCycles != null || state.Economy != null;
            long untilShift = SecondsPerDay - state.Second % SecondsPerDay;
            long shift = daily && state.Second <= long.MaxValue - untilShift
                ? state.Second + untilShift : long.MaxValue;
            long wanted = Math.Min(Math.Min(targetSecond, boundary), shift) - state.Second;
            long foodRate = FoodRate, waterRate = WaterRate;
            var economy = state.Economy == null ? null : CalculateEconomy(state);
            long available = economy == null
                ? Math.Min(Runway(state.FoodUnits, foodRate), Runway(state.WaterUnits, waterRate))
                : EconomyRunway(state, economy);
            long step = Math.Min(wanted, available);
            if (step > 0)
            {
                var crew = AdvanceCrew(step);
                if (economy != null) AdvanceEconomy(step, economy);
                else state = state with { FoodUnits = state.FoodUnits - step * foodRate,
                    WaterUnits = state.WaterUnits - step * waterRate };
                state = state with { Second = state.Second + step, Crew = crew };
            }
            if (daily && step == untilShift)
            {
                if (state.LifeCycles != null) ResolveLifeTransitions();
                EnforceCompulsoryRest();
                if (activeMaintenance) ResolveMaintenanceShift();
                if (state.LifeCycles != null) ResolveMentorship();
                if (state.CrewAgencyEnabled) ResolveCrewAgency();
                if (state.Associations != null) ResolveCollectiveAgency();
                if (state.Constitution != null) ResolveShipConstitution();
                if (state.Research != null) ResolveResearch();
                if (state.Campaign != null) ResolveSettlements();
                if (state.Campaign?.Freight != null) ResolveFreightDaily();
                if (state.Campaign?.Frontier != null) ResolveFrontierDaily();
            }
            ProcessBoundary();
            ProcessFreightBoundaries();
            ProcessColonyBoundaries();
            if (state.Second < targetSecond && step < wanted)
            {
                var shortage = CurrentShortage();
                state = state with { Blocked = shortage };
                Record(HistoryKind.SuppliesExhausted, shortage.ToString());
                break;
            }
        }
        return state.Second;
    }

    // Fixed-point morale: one point is 86400 units. Rate changes are commands,
    // never dependent on render frames or how the player partitions time.
    private CrewMember[] AdvanceCrew(long seconds)
    {
        return state.Crew.Select(member =>
        {
            if (!member.IsAlive) return member;
            long units = member.MoraleUnits;
            if (state.Rations == RationPolicy.Normal)
                units += Math.Min(seconds, MaxMorale - units);
            else if (member.RationStressPerDay > 0)
            {
                long rate = member.RationStressPerDay;
                units = seconds > units / rate ? 0 : units - seconds * rate;
            }
            var agency = member.Agency;
            if (agency != null && member.LifeStage != LifeStage.Child && state.Rations == RationPolicy.Reduced)
                agency = agency with { ReducedSecondsSinceReview = checked(agency.ReducedSecondsSinceReview + seconds) };
            return member with { MoraleUnits = units, Agency = agency };
        }).ToArray();
    }

    // Assignments persist across time acceleration and save/resume. A person may
    // serve as lead or assistant, but never both on the same shift.
    public void AssignMaintenance(string? leadId, string? assistantId = null)
    {
        if (state.CrewAgencyEnabled) throw new InvalidOperationException("Use captain orders or delegation when agency is enabled.");
        if (leadId == null && assistantId != null ||
            leadId != null && !state.Crew.Any(c => c.Id == leadId && c.LifeStage == LifeStage.Adult) ||
            assistantId != null && (!state.Crew.Any(c => c.Id == assistantId && c.LifeStage == LifeStage.Adult) || leadId == assistantId))
            throw new ArgumentException("Choose distinct existing crew members.");
        var current = state.Maintenance ?? new MaintenanceState(10000, null, null, Array.Empty<CrewRelationship>());
        if (state.Maintenance != null && current.Mode == CrewManagementMode.Manual &&
            current.LeadId == leadId && current.AssistantId == assistantId)
            return;
        state = state with { Maintenance = current with { LeadId = leadId, AssistantId = assistantId,
            Mode = CrewManagementMode.Manual } };
        if (state.Economy != null) RecheckEconomyShortage();
        Record(HistoryKind.MaintenanceAssigned, $"lead={leadId ?? "none"};assistant={assistantId ?? "none"}");
    }

    public void DelegateMaintenance()
    {
        var m = state.Maintenance ?? new MaintenanceState(10000, null, null, Array.Empty<CrewRelationship>());
        if (m.Mode == CrewManagementMode.Autonomous) return;
        state = state with { Maintenance = m with { Mode = CrewManagementMode.Autonomous,
            LeadId = null, AssistantId = null } };
        if (state.Economy != null) RecheckEconomyShortage();
        Record(HistoryKind.CrewManagementChanged, "Autonomous crew decisions");
    }

    public void OrderMaintenance(string? leadId, string? assistantId = null)
    {
        if (state.Crew.Any(p => (p.Id == leadId || p.Id == assistantId) && CompulsoryRestRequired(p)))
            throw new InvalidOperationException("The ship charter prohibits compulsory assignments at fatigue 75 or above.");
        if (state.Crew.Any(p => (p.Id == leadId || p.Id == assistantId) && Protected(p)))
            throw new InvalidOperationException("Resident is on protected rest.");
        if (leadId == null && assistantId != null ||
            leadId != null && !state.Crew.Any(c => c.Id == leadId && c.LifeStage == LifeStage.Adult) ||
            assistantId != null && (!state.Crew.Any(c => c.Id == assistantId && c.LifeStage == LifeStage.Adult) || leadId == assistantId))
            throw new ArgumentException("Choose distinct existing crew members.");
        var m = state.Maintenance ?? new MaintenanceState(10000, null, null, Array.Empty<CrewRelationship>());
        if (m.Mode == CrewManagementMode.CaptainOrders && m.LeadId == leadId && m.AssistantId == assistantId) return;
        state = state with { Maintenance = m with { Mode = CrewManagementMode.CaptainOrders,
            LeadId = leadId, AssistantId = assistantId } };
        if (state.Economy != null) RecheckEconomyShortage();
        Record(HistoryKind.CrewManagementChanged, $"Captain orders: lead={leadId ?? "none"};assistant={assistantId ?? "none"}");
    }

    private static CrewRelationship? Relationship(IEnumerable<CrewRelationship> pairs, string a, string b)
    {
        if (string.CompareOrdinal(a, b) > 0) (a, b) = (b, a);
        return pairs.FirstOrDefault(p => p.FirstId == a && p.SecondId == b);
    }

    private static int WorkOutput(CrewMember person, bool managed)
    {
        int output = person.EngineeringSkill * (100 + (int)person.Morale) / 200;
        return managed ? output * (200 - person.Fatigue) / 200 : output;
    }

    // Individuals volunteer according to their own goals and fatigue; the
    // coordinator chooses a viable team from those volunteers.
    private MaintenanceState SelectAutonomousTeam(MaintenanceState m)
    {
        int urgency = m.ConditionBasisPoints < DegradedThreshold ? 60 :
            m.ConditionBasisPoints < 8500 ? 25 : 0;
        int Preference(CrewMember p) => p.Priority switch
        {
            CrewPriority.Duty => 20,
            CrewPriority.Learning => 10,
            CrewPriority.Social => 0,
            _ => -15
        };
        int Willingness(CrewMember p) =>
            WorkOutput(p, true) + Preference(p) + urgency - p.Fatigue - 15 + (p.Agency?.CaptainTrust ?? 0) / 5;
        var candidates = state.Crew.Where(p => p.LifeStage == LifeStage.Adult && !Protected(p) && !ResearchReserved(state, p) && p.Fatigue < (urgency == 60 ? 95 : 75) && Willingness(p) > 0)
            .OrderBy(p => p.Id, StringComparer.Ordinal).ToArray();
        string? lead = null, assistant = null;
        int best = 0;
        foreach (var a in candidates)
        {
            int leadScore = Willingness(a);
            if (leadScore > best)
            {
                best = leadScore;
                lead = a.Id;
                assistant = null;
            }
            foreach (var b in candidates)
            {
                if (a.Id == b.Id) continue;
                var relationship = Relationship(m.Relationships, a.Id, b.Id);
                int score = leadScore + Willingness(b) / 2 - 15 +
                    (relationship?.Trust ?? 0) / 5 + (relationship?.Affinity ?? 0) / 10;
                if (score > best)
                {
                    best = score;
                    lead = a.Id;
                    assistant = b.Id;
                }
            }
        }
        if (lead != m.LeadId || assistant != m.AssistantId)
            Record(HistoryKind.MaintenanceAssigned, $"crew decision: lead={lead ?? "none"};assistant={assistant ?? "none"}");
        return m with { LeadId = lead, AssistantId = assistant };
    }

    private void ResolveMaintenanceShift()
    {
        var m = state.Maintenance!;
        bool managed = m.Mode != CrewManagementMode.Manual;
        if (m.Mode == CrewManagementMode.Autonomous)
            m = SelectAutonomousTeam(m);
        var crew = state.Crew.ToArray();
        int lead = Array.FindIndex(crew, c => c.Id == m.LeadId);
        int assistant = Array.FindIndex(crew, c => c.Id == m.AssistantId);
        var relationships = m.Relationships.ToList();
        int trust = 0, pairIndex = -1;
        string first = "", second = "";
        if (lead >= 0 && assistant >= 0)
        {
            first = crew[lead].Id;
            second = crew[assistant].Id;
            if (string.CompareOrdinal(first, second) > 0) (first, second) = (second, first);
            pairIndex = relationships.FindIndex(x => x.FirstId == first && x.SecondId == second);
            if (pairIndex >= 0) trust = relationships[pairIndex].Trust;
        }
        int repair = lead < 0 ? 0 : WorkOutput(crew[lead], managed);
        if (assistant >= 0) repair += WorkOutput(crew[assistant], managed) / 2 + trust / 5;
        repair = Math.Max(0, repair);
        if (state.Economy != null) repair = FundMaintenance(Math.Min(repair, 10000 - m.ConditionBasisPoints + 45));
        const int wear = 45;
        int condition = Math.Clamp(m.ConditionBasisPoints - wear + repair, 0, 10000);
        void Train(int index)
        {
            if (index < 0) return;
            var person = crew[index];
            int shifts = person.MaintenanceShifts == int.MaxValue ? int.MaxValue : person.MaintenanceShifts + 1;
            int skill = shifts != person.MaintenanceShifts && shifts % 10 == 0
                ? Math.Min(100, person.EngineeringSkill + 1) : person.EngineeringSkill;
            crew[index] = person with { MaintenanceShifts = shifts, EngineeringSkill = skill };
        }
        Train(lead);
        Train(assistant);
        if (pairIndex >= 0 || assistant >= 0)
        {
            long shared = pairIndex < 0 ? 0 : relationships[pairIndex].SharedShifts;
            int nextTrust = Math.Clamp(trust + (repair >= wear ? 1 : -1), -50, 50);
            var pair = (pairIndex < 0 ? new CrewRelationship(first, second, 0, 0) : relationships[pairIndex])
                with { Trust = nextTrust, SharedShifts = checked(shared + 1) };
            if (managed && trust > -10 && nextTrust <= -10)
                Record(HistoryKind.CrewConflict, $"{first} and {second}: repeated unsuccessful maintenance shifts");
            if (pairIndex < 0) relationships.Add(pair); else relationships[pairIndex] = pair;
        }
        if (managed) ResolvePersonalActivities(crew, lead, assistant, relationships);
        state = state with { Crew = crew, Maintenance = m with
        {
            ConditionBasisPoints = condition,
            Relationships = relationships.OrderBy(x => x.FirstId, StringComparer.Ordinal)
                .ThenBy(x => x.SecondId, StringComparer.Ordinal).ToArray(),
            CompletedShifts = checked(m.CompletedShifts + 1)
        }};
        if (m.ConditionBasisPoints >= DegradedThreshold && condition < DegradedThreshold)
            Record(HistoryKind.SystemDegraded, "Water recycler: increased water demand");
        else if (m.ConditionBasisPoints < DegradedThreshold && condition >= DegradedThreshold)
            Record(HistoryKind.SystemRestored, "Water recycler: normal water demand");
    }

    private void ResolvePersonalActivities(CrewMember[] crew, int lead, int assistant,
        List<CrewRelationship> relationships)
    {
        var social = new List<int>();
        for (int i = 0; i < crew.Length; i++)
        {
            var p = crew[i];
            if (!p.IsAlive) continue;
            if (p.LifeStage == LifeStage.Child)
            {
                crew[i] = p with { LastActivity = CrewActivity.Study, Fatigue = 0 };
                continue;
            }
            if (i == lead || i == assistant)
                crew[i] = p with { Fatigue = Math.Min(100, p.Fatigue + 25), LastActivity = CrewActivity.Maintenance };
            else if (ResearchReserved(state, p))
                crew[i] = p with { LastActivity = CrewActivity.Research };
            else if (Protected(p) || p.Fatigue >= 40 || p.Priority == CrewPriority.Rest)
                crew[i] = p with { Fatigue = Math.Max(0, p.Fatigue - 35), LastActivity = CrewActivity.Rest };
            else if (p.Priority == CrewPriority.Learning)
            {
                int days = p.StudyDays == int.MaxValue ? int.MaxValue : p.StudyDays + 1;
                int skill = days != p.StudyDays && days % 10 == 0
                    ? Math.Min(100, p.EngineeringSkill + 1) : p.EngineeringSkill;
                crew[i] = p with { StudyDays = days, EngineeringSkill = skill,
                    Fatigue = Math.Min(100, p.Fatigue + 5), LastActivity = CrewActivity.Study };
            }
            else if (p.Priority == CrewPriority.Social)
                social.Add(i);
            else
                crew[i] = p with { Fatigue = Math.Max(0, p.Fatigue - 15), LastActivity = CrewActivity.Routine };
        }
        // Choose familiar companions first, with stable identity tie-breaks.
        social = social.OrderBy(i => crew[i].Id, StringComparer.Ordinal).ToList();
        while (social.Count > 1)
        {
            int a = social[0];
            social.RemoveAt(0);
            int b = social.OrderByDescending(i => Relationship(relationships, crew[a].Id, crew[i].Id)?.Affinity ?? 0)
                .ThenBy(i => crew[i].Id, StringComparer.Ordinal).First();
            social.Remove(b);
            string first = crew[a].Id, second = crew[b].Id;
            if (string.CompareOrdinal(first, second) > 0) (first, second) = (second, first);
            int index = relationships.FindIndex(p => p.FirstId == first && p.SecondId == second);
            var old = index < 0 ? new CrewRelationship(first, second, 0, 0) : relationships[index];
            var next = old with { Affinity = Math.Min(50, old.Affinity + 1), SocialDays = checked(old.SocialDays + 1) };
            if (index < 0) relationships.Add(next); else relationships[index] = next;
            if (old.Affinity < 10 && next.Affinity >= 10)
                Record(HistoryKind.CrewBondFormed, $"{first} and {second}: friendship formed through shared leisure");
            foreach (int i in new[] { a, b })
                crew[i] = crew[i] with { Fatigue = Math.Max(0, crew[i].Fatigue - 15), LastActivity = CrewActivity.Socialize };
        }
        foreach (int i in social)
            crew[i] = crew[i] with { Fatigue = Math.Max(0, crew[i].Fatigue - 15), LastActivity = CrewActivity.Routine };
    }

    public void SetRations(RationPolicy policy)
    {
        if (!Enum.IsDefined(policy)) throw new ArgumentOutOfRangeException(nameof(policy));
        if (state.Rations == policy) return;
        if (policy == RationPolicy.Reduced && !CanReduceRations())
            throw new InvalidOperationException("The ration safeguard permits reduced rations only when normal-ration food runway is below 30 days.");
        state = state with { Rations = policy };
        if (state.Blocked != ResourceShortage.None)
            state = state with { Blocked = CurrentShortage() };
        Record(HistoryKind.RationPolicyChanged, policy.ToString());
    }

    private static long Runway(long inventory, long rate) => rate == 0 ? long.MaxValue : inventory / rate;

    public SupplyForecast Forecast()
    {
        if (state.Economy != null) return ForecastEconomy();
        long foodSeconds = Runway(state.FoodUnits, FoodRate);
        long waterSeconds = Runway(state.WaterUnits, WaterRate);
        long? remaining = state.Voyage == null ? null : Math.Max(0, state.Voyage.ArrivalSecond - state.Second);
        ResourceShortage limiting = LivingPopulation == 0 ? ResourceShortage.None : foodSeconds == waterSeconds
            ? ResourceShortage.Food | ResourceShortage.Water
            : foodSeconds < waterSeconds ? ResourceShortage.Food : ResourceShortage.Water;
        // Forecasts are approximate display values; the ledger remains integer-exact.
        return new SupplyForecast(Math.Min(foodSeconds, waterSeconds), remaining,
            remaining.HasValue ? (state.FoodUnits - (double)remaining.Value * FoodRate) / SecondsPerDay : null,
            remaining.HasValue ? (state.WaterUnits - (double)remaining.Value * WaterRate) / SecondsPerDay : null,
            limiting);
    }

    public void Resupply(long foodGrams, long waterGrams, long fuelGrams)
    {
        if (state.Campaign != null) throw new InvalidOperationException("Campaign supplies must be acquired through settlement trade.");
        if (foodGrams < 0 || waterGrams < 0 || fuelGrams < 0 ||
            (foodGrams == 0 && waterGrams == 0 && fuelGrams == 0))
            throw new ArgumentException("Supply quantities must be nonnegative and nonempty.");
        // This is a command, not automatic access to stores. The game adapter must
        // authorize transfers from an actual inventory before invoking it.
        long food = checked(state.FoodUnits + ToUnits(foodGrams));
        long water = checked(state.WaterUnits + ToUnits(waterGrams));
        long fuel = checked(state.FuelGrams + fuelGrams);
        if (state.Economy is { } e && (food > ToUnits(e.Design.FoodCapacityGrams) || water > ToUnits(e.Design.WaterCapacityGrams)))
            throw new InvalidOperationException("Resupply exceeds habitat storage capacity.");
        state = state with { FoodUnits = food, WaterUnits = water, FuelGrams = fuel };
        if (state.Blocked != ResourceShortage.None)
            state = state with { Blocked = CurrentShortage() };
        Record(HistoryKind.Resupplied, FormattableString.Invariant(
            $"food={foodGrams};water={waterGrams};fuel={fuelGrams}"));
    }

    private ResourceShortage CurrentShortage()
    {
        if (state.Economy != null) return EconomyShortage(state, CalculateEconomy(state));
        var result = ResourceShortage.None;
        if (state.FoodUnits < FoodRate) result |= ResourceShortage.Food;
        if (state.WaterUnits < WaterRate) result |= ResourceShortage.Water;
        return result;
    }

    private void ProcessBoundary()
    {
        var voyage = state.Voyage;
        if (voyage == null) return;
        if (state.Stage == VoyageStage.Waiting && state.Second == voyage.DepartureSecond)
        {
            state = state with { FuelGrams = state.FuelGrams - voyage.DepartureFuelGrams,
                Stage = VoyageStage.InFlight };
            Record(HistoryKind.Departed, voyage.Destination);
        }
        if (state.Stage == VoyageStage.InFlight && state.Second == voyage.ArrivalSecond)
        {
            state = state with { FuelGrams = state.FuelGrams - voyage.ArrivalFuelGrams,
                Stage = VoyageStage.Arrived };
            Record(HistoryKind.Arrived, voyage.Destination);
        }
    }

    private void Record(HistoryKind kind, string detail, HistorySubjects? subjects = null) =>
        history.Add(new HistoryEvent(history.Count + 1L, state.Second, kind, detail, subjects));

    public void Save(string path)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, Snapshot());
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static SimulationCore Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Restore(JsonSerializer.Deserialize<WorldState>(stream)
            ?? throw new InvalidDataException("Missing simulation state."));
    }

    private static void ValidateTransfer(TransferParameters? p)
    {
        if (p == null) return;
        if (!double.IsFinite(p.OriginRadiusKm) || p.OriginRadiusKm <= 0 ||
            !double.IsFinite(p.DestinationRadiusKm) || p.DestinationRadiusKm <= 0 ||
            p.OriginRadiusKm == p.DestinationRadiusKm ||
            !double.IsFinite(p.CentralMu) || p.CentralMu <= 0 ||
            !double.IsFinite(p.OriginAngle) || !double.IsFinite(p.DestinationAngle) ||
            p.WetMassGrams <= 0 || !double.IsFinite(p.SpecificImpulseSeconds) ||
            p.SpecificImpulseSeconds <= 0)
            throw new ArgumentException("Invalid orbital transfer parameters.");
    }

    private static void Validate(WorldState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.SchemaVersion != 1 || s.Second < 0 || s.FoodUnits < 0 ||
            s.WaterUnits < 0 || s.FuelGrams < 0 || s.Rates == null ||
            s.Rates.FoodGramsPerPersonDay <= 0 || s.Rates.WaterGramsPerPersonDay <= 0 ||
            s.Crew == null || s.Crew.Length == 0 || s.History == null ||
            !Enum.IsDefined(s.Stage) || !Enum.IsDefined(s.Rations))
            throw new InvalidDataException("Invalid world state.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in s.Crew)
            if (member == null || string.IsNullOrWhiteSpace(member.Id) ||
                string.IsNullOrWhiteSpace(member.Name) || string.IsNullOrWhiteSpace(member.Role) ||
                member.BirthSecond > s.Second || member.MoraleUnits < 0 || member.MoraleUnits > MaxMorale ||
                member.RationStressPerDay < 0 || member.RationStressPerDay > 100 ||
                member.EngineeringSkill < 0 || member.EngineeringSkill > 100 || member.MaintenanceShifts < 0 ||
                member.Fatigue < 0 || member.Fatigue > 100 || member.StudyDays < 0 ||
                !Enum.IsDefined(member.LifeStage) || !Enum.IsDefined(member.Priority) || !Enum.IsDefined(member.LastActivity) || !ids.Add(member.Id))
                throw new InvalidDataException("Invalid or duplicate crew identity.");

        ValidateLifeCycles(s, ids);
        ValidateCrewAgency(s);
        ValidateCollectiveAgency(s);
        ValidateShipConstitution(s);
        ValidateEconomy(s);
        ValidateResearch(s);
        ValidateCampaign(s);
        long living = s.Crew.LongCount(c => c.IsAlive);
        // Check the normal rate too, so switching policies cannot overflow.
        _ = checked(s.Rates.FoodGramsPerPersonDay * s.Crew.LongLength);
        long f = checked(EffectiveFoodPerPerson(s.Rates, s.Rations) * living);
        // Validate the maximum possible water demand before a later degradation.
        _ = checked((s.Rates.WaterGramsPerPersonDay + s.Rates.WaterGramsPerPersonDay / 4) * s.Crew.LongLength);
        var m = s.Maintenance;
        if (m != null)
        {
            if (m.ConditionBasisPoints < 0 || m.ConditionBasisPoints > 10000 ||
                m.CompletedShifts < 0 || m.CompletedShifts > s.Second / SecondsPerDay ||
                !Enum.IsDefined(m.Mode) || m.Relationships == null || m.LeadId != null && !s.Crew.Any(c => c.Id == m.LeadId && c.LifeStage == LifeStage.Adult) ||
                m.AssistantId != null && (m.LeadId == null || m.LeadId == m.AssistantId || !s.Crew.Any(c => c.Id == m.AssistantId && c.LifeStage == LifeStage.Adult)))
                throw new InvalidDataException("Invalid maintenance assignment.");
            var pairs = new HashSet<(string, string)>();
            foreach (var pair in m.Relationships)
                if (pair == null || !ids.Contains(pair.FirstId) || !ids.Contains(pair.SecondId) ||
                    string.CompareOrdinal(pair.FirstId, pair.SecondId) >= 0 ||
                    pair.Trust < -50 || pair.Trust > 50 || pair.SharedShifts < 0 ||
                    pair.Affinity < 0 || pair.Affinity > 50 || pair.SocialDays < 0 ||
                    pair.SharedShifts > m.CompletedShifts || pair.SocialDays > m.CompletedShifts - pair.SharedShifts ||
                    (pair.SharedShifts == 0 && pair.SocialDays == 0) || !pairs.Add((pair.FirstId, pair.SecondId)))
                    throw new InvalidDataException("Invalid crew relationship.");
        }
        long w = checked(WaterPerPerson(s.Rates, m) * living);
        var shortage = (s.FoodUnits < f ? ResourceShortage.Food : ResourceShortage.None) |
            (s.WaterUnits < w ? ResourceShortage.Water : ResourceShortage.None);
        if (s.Economy != null) shortage = EconomyShortage(s, CalculateEconomy(s));
        if (s.Blocked != ResourceShortage.None && s.Blocked != shortage)
            throw new InvalidDataException("Invalid shortage state.");

        var v = s.Voyage;
        if ((v == null) != (s.Stage == VoyageStage.Idle))
            throw new InvalidDataException("Inconsistent voyage state.");
        if (v != null)
        {
            ValidateTransfer(v.Transfer);
            if (string.IsNullOrWhiteSpace(v.Destination) || v.StartSecond < 0 ||
                v.StartSecond > s.Second || v.DepartureSecond < v.StartSecond ||
                v.ArrivalSecond <= v.DepartureSecond || v.DepartureFuelGrams < 0 ||
                v.ArrivalFuelGrams < 0)
                throw new InvalidDataException("Invalid voyage schedule.");
            VoyageStage expected = s.Second < v.DepartureSecond ? VoyageStage.Waiting :
                s.Second < v.ArrivalSecond ? VoyageStage.InFlight : VoyageStage.Arrived;
            long remainingFuel = expected == VoyageStage.Waiting
                ? checked(v.DepartureFuelGrams + v.ArrivalFuelGrams)
                : expected == VoyageStage.InFlight ? v.ArrivalFuelGrams : 0;
            if (s.Stage != expected || s.FuelGrams < remainingFuel)
                throw new InvalidDataException("Inconsistent voyage clock or burn budget.");
        }

        long previous = -1;
        for (int i = 0; i < s.History.Length; i++)
        {
            var e = s.History[i];
            if (e == null || e.Sequence != i + 1L || e.Second < 0 ||
                e.Second < previous || e.Second > s.Second || !Enum.IsDefined(e.Kind) ||
                e.Detail == null)
                throw new InvalidDataException("Invalid history sequence.");
            ValidateHistorySubjects(s, e);
            previous = e.Second;
        }
    }
}
