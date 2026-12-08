using System.Text.Json;
using SpaceRpg.Simulation;

const long Day = SimulationCore.SecondsPerDay;
int passed = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
    passed++;
}
void Reject<T>(Action action, string label) where T : Exception
{
    try { action(); }
    catch (T) { passed++; return; }
    throw new Exception(label);
}
SimulationCore New(long food = 100000, long water = 100000, long fuel = 10000) =>
    SimulationCore.Create(new[] {
        new CrewMember("a", "Ada", "Pilot", -30 * 365 * Day),
        new CrewMember("b", "Morgan", "Engineer", -25 * 365 * Day)
    }, new ConsumptionRates(1000, 2000), food, water, fuel);

string Canonical(SimulationCore simulation) => JsonSerializer.Serialize(simulation.Snapshot());

var sim = New();
sim.ScheduleVoyage("Mars", Day, 5 * Day, 3000, 2000);
Check(sim.Snapshot().Stage == VoyageStage.Waiting, "waiting stage");
Check(sim.Snapshot().FuelGrams == 10000, "no premature burn");
sim.AdvanceTo(Day);
Check(sim.Snapshot().Stage == VoyageStage.InFlight, "departure boundary");
Check(sim.Snapshot().FuelGrams == 7000, "departure fuel");
sim.AdvanceTo(6 * Day);
Check(sim.Snapshot().Stage == VoyageStage.Arrived, "arrival boundary");
Check(sim.Snapshot().FuelGrams == 5000, "arrival fuel");
Check(sim.Snapshot().FoodGrams == 88000m, "food consumption");
Check(sim.Snapshot().WaterGrams == 76000m, "water consumption");
Check(sim.Snapshot().History.Select(e => e.Kind).SequenceEqual(new[] {
    HistoryKind.VoyageScheduled, HistoryKind.Departed, HistoryKind.Arrived }), "history order");
var chunked = New();
chunked.ScheduleVoyage("Mars", Day, 5 * Day, 3000, 2000);
for (long t = 1234; t < 6 * Day; t += 1234) chunked.AdvanceTo(t);
chunked.AdvanceTo(6 * Day);
Check(Canonical(sim) == Canonical(chunked), "step-size invariance");

var scarce = New(food: 1000, water: 100000);
scarce.ScheduleVoyage("Mars", Day, 5 * Day, 3000, 2000);
Check(scarce.AdvanceTo(6 * Day) == Day / 2, "halts at food exhaustion");
Check(scarce.Snapshot().FoodUnits == 0, "nonnegative supplies");
Check(scarce.Snapshot().Blocked == ResourceShortage.Food, "shortage cause");
Check(scarce.Snapshot().FuelGrams == 10000, "no burn while blocked");
int count = scarce.Snapshot().History.Length;
scarce.AdvanceTo(10 * Day);
Check(scarce.Snapshot().History.Length == count, "blocked advance is idempotent");
scarce.Resupply(20000, 0, 0);
Check(scarce.Snapshot().Blocked == ResourceShortage.None, "resupply unblocks");
scarce.AdvanceTo(6 * Day);
Check(scarce.Snapshot().Stage == VoyageStage.Arrived, "resumed voyage");
Check(scarce.Snapshot().FuelGrams == 5000, "burns not repeated");

var both = New(food: 1, water: 2);
both.AdvanceTo(Day);
Check(both.Snapshot().Blocked == (ResourceShortage.Food | ResourceShortage.Water), "simultaneous shortage");
both.Resupply(1000, 0, 0);
Check(both.Snapshot().Blocked == ResourceShortage.Water, "partial resupply");
both.Resupply(0, 1000, 0);
Check(both.Snapshot().Blocked == ResourceShortage.None, "both restored");

var instant = New();
instant.ScheduleVoyage("Mars", 0, Day, 3000, 2000);
Check(instant.Snapshot().Stage == VoyageStage.InFlight, "immediate departure");
Reject<InvalidOperationException>(() => instant.ScheduleVoyage("Earth", 0, Day, 1, 1), "active voyage");
Reject<ArgumentOutOfRangeException>(() => instant.AdvanceTo(-1), "negative time");
Reject<ArgumentException>(() => instant.Resupply(-1, 0, 0), "negative resupply");
var unfunded = New(fuel: 100);
Reject<InvalidOperationException>(() => unfunded.ScheduleVoyage("Mars", 0, Day, 90, 20), "fuel rejection");
Check(unfunded.Snapshot().History.Length == 0, "rejected command is atomic");

var save = New();
save.ScheduleVoyage("Mars", Day, 5 * Day, 3000, 2000);
save.AdvanceTo(2 * Day + 17);
string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
try
{
    save.Save(path);
    var restored = SimulationCore.Load(path);
    Check(Canonical(save) == Canonical(restored), "save round-trip");
    save.AdvanceTo(6 * Day);
    restored.AdvanceTo(6 * Day);
    Check(Canonical(save) == Canonical(restored), "reload deterministic");
    restored.Save(path);
    Check(Canonical(restored) == Canonical(SimulationCore.Load(path)), "save replacement");
    File.WriteAllText(path, "not json");
    Reject<JsonException>(() => SimulationCore.Load(path), "corruption is not silently reset");
}
finally { File.Delete(path); }

var snapshot = sim.Snapshot();
snapshot.Crew[0] = new CrewMember("fake", "Fake", "Fake", 0);
Check(sim.Snapshot().Crew[0].Id == "a", "snapshot isolation");
Reject<InvalidDataException>(() => SimulationCore.Restore(sim.Snapshot() with { FuelGrams = -1 }), "invalid inventory");
Reject<InvalidDataException>(() => SimulationCore.Restore(sim.Snapshot() with { SchemaVersion = 999 }), "unknown version");
Reject<InvalidDataException>(() => SimulationCore.Restore(sim.Snapshot() with { Stage = VoyageStage.Waiting }), "invalid stage");
// Rationing is a player decision with a persistent personal cost.
var rationed = New(food: 16000, water: 100000);
rationed.ScheduleVoyage("Mars", 0, 10 * Day, 3000, 2000);
Check(rationed.Forecast().FoodBalanceAtArrivalGrams == -4000, "normal ration forecast");
Check(rationed.Forecast().SecondsUntilShortage == 8 * Day, "shortage forecast");
rationed.SetRations(RationPolicy.Reduced);
Check(rationed.Forecast().FoodBalanceAtArrivalGrams == 1000, "rationing enables arrival");
rationed.AdvanceTo(10 * Day);
Check(rationed.Snapshot().Stage == VoyageStage.Arrived, "rationed voyage arrives");
Check(rationed.Snapshot().FoodGrams == 1000, "reduced consumption");
Check(rationed.Snapshot().Crew.All(c => c.Morale == 80), "individual morale penalty");
Check(rationed.Snapshot().History.Count(e => e.Kind == HistoryKind.RationPolicyChanged) == 1, "decision recorded");
rationed.SetRations(RationPolicy.Reduced);
Check(rationed.Snapshot().History.Count(e => e.Kind == HistoryKind.RationPolicyChanged) == 1, "duplicate policy idempotent");
var replay = New(food: 16000, water: 100000);
replay.ScheduleVoyage("Mars", 0, 10 * Day, 3000, 2000);
replay.SetRations(RationPolicy.Reduced);
for (long t = 1739; t < 10 * Day; t += 1739) replay.AdvanceTo(t);
replay.AdvanceTo(10 * Day);
Check(Canonical(rationed) == Canonical(replay), "rationing step-size invariance");
rationed.Resupply(10000, 10000, 0);
rationed.SetRations(RationPolicy.Normal);
rationed.AdvanceTo(11 * Day);
Check(rationed.Snapshot().Crew.All(c => c.Morale == 81), "normal rations recover morale");
Reject<ArgumentOutOfRangeException>(() => rationed.SetRations((RationPolicy)99), "unknown policy");
var distinct = SimulationCore.Create(new[] {
    new CrewMember("a", "Ada", "Pilot", -Day, RationStressPerDay: 1),
    new CrewMember("b", "Morgan", "Engineer", -Day, RationStressPerDay: 3)
}, new ConsumptionRates(1000, 2000), 100000, 100000, 0);
distinct.SetRations(RationPolicy.Reduced);
distinct.AdvanceTo(5 * Day);
Check(distinct.Snapshot().Crew[0].Morale == 95 && distinct.Snapshot().Crew[1].Morale == 85, "individual sensitivity");
var resumedRations = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(distinct))!);
Check(Canonical(distinct) == Canonical(resumedRations), "ration and morale round-trip");
distinct.AdvanceTo(6 * Day + 17);
resumedRations.AdvanceTo(6 * Day + 17);
Check(Canonical(distinct) == Canonical(resumedRations), "ration save/resume determinism");
var oldJson = System.Text.Json.Nodes.JsonNode.Parse(Canonical(New()))!.AsObject();
oldJson.Remove("Rations");
foreach (var member in oldJson["Crew"]!.AsArray())
{
    member!.AsObject().Remove("MoraleUnits");
    member.AsObject().Remove("RationStressPerDay");
    member.AsObject().Remove("Morale");
}
var old = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(oldJson.ToJsonString())!);
Check(old.Snapshot().Rations == RationPolicy.Normal && old.Snapshot().Crew.All(c => c.Morale == 100), "older save defaults");
// Maintenance links crew competency and relationships to a real resource system.
SimulationCore Workforce() => SimulationCore.Create(new[] {
    new CrewMember("pilot", "Ada", "Pilot", -Day, EngineeringSkill: 5),
    new CrewMember("engineer", "Morgan", "Engineer", -Day, EngineeringSkill: 90),
    new CrewMember("science", "Sana", "Scientist", -Day, EngineeringSkill: 60)
}, new ConsumptionRates(1000, 2000), 3000000, 3000000, 10000);
var work = Workforce();
work.ScheduleVoyage("Mars", 0, 200 * Day, 3000, 2000);
work.AssignMaintenance("pilot");
work.AdvanceTo(120 * Day);
Check(work.Snapshot().Maintenance!.ConditionBasisPoints < SimulationCore.DegradedThreshold, "weak staffing degrades recycler");
Check(work.Snapshot().History.Count(e => e.Kind == HistoryKind.SystemDegraded) == 1, "degradation recorded once");
Check(work.Snapshot().Crew[0].EngineeringSkill == 17, "experience improves competency");
var beforeRepair = work.Snapshot();
Check(work.Forecast().WaterBalanceAtArrivalGrams ==
    (double)beforeRepair.WaterGrams - 80 * 7500, "degraded recycler forecast");
work.AssignMaintenance("engineer", "science");
work.AdvanceTo(169 * Day);
Check(work.Snapshot().Maintenance!.ConditionBasisPoints >= SimulationCore.DegradedThreshold, "trained team restores recycler");
Check(work.Snapshot().History.Any(e => e.Kind == HistoryKind.SystemRestored), "restoration recorded");
Check(work.Snapshot().Maintenance!.Relationships.Single().Trust == 49, "successful cooperation builds trust");
Check(work.Snapshot().Maintenance!.Relationships.Single().SharedShifts == 49, "shared shift count");
Check(work.Snapshot().Crew[1].EngineeringSkill == 94, "engineering progression");
work.AssignMaintenance("science", "engineer");
work.AdvanceTo(170 * Day);
Check(work.Snapshot().Maintenance!.Relationships.Single().SharedShifts == 50, "swapping lead preserves relationship");
work.AssignMaintenance("pilot", "science");
work.AdvanceTo(171 * Day);
Check(work.Snapshot().Maintenance!.Relationships.Length == 2, "distinct pairs persist");
var beforeInvalid = Canonical(work);
Reject<ArgumentException>(() => work.AssignMaintenance("engineer", "engineer"), "duplicate assignment");
Reject<ArgumentException>(() => work.AssignMaintenance("missing"), "unknown crew assignment");
Check(Canonical(work) == beforeInvalid, "invalid assignment atomic");
var clone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(work))!);
Check(Canonical(clone) == Canonical(work), "maintenance snapshot round-trip");
work.AdvanceTo(179 * Day);
for (long t = 171 * Day + 17777; t < 179 * Day; t += 17777) clone.AdvanceTo(t);
clone.AdvanceTo(179 * Day);
Check(Canonical(work) == Canonical(clone), "daily shift partition invariance");
var snapshotWork = work.Snapshot();
snapshotWork.Maintenance!.Relationships[0] = new CrewRelationship("bad", "bad", 0, 1);
Check(work.Snapshot().Maintenance!.Relationships.All(p => p.FirstId != "bad"), "relationship snapshot isolation");
Reject<InvalidDataException>(() => SimulationCore.Restore(snapshotWork), "invalid relationship rejected");
var tired = Workforce();
tired.ScheduleVoyage("Mars", 0, 200 * Day, 3000, 2000);
tired.AssignMaintenance("pilot", "engineer");
tired.SetRations(RationPolicy.Reduced);
tired.AdvanceTo(100 * Day);
Check(tired.Snapshot().Maintenance!.Relationships.Single().Trust < 0, "low morale and weak lead erode trust");
// Autonomous decisions, captain orders and personal priorities.
SimulationCore AutonomousCrew() => SimulationCore.Create(new[] {
    new CrewMember("engineer", "Morgan", "Engineer", -Day, EngineeringSkill: 90),
    new CrewMember("learner", "Sana", "Scientist", -Day, EngineeringSkill: 10, Priority: CrewPriority.Learning),
    new CrewMember("social-a", "Ada", "Captain", -Day, EngineeringSkill: 0, Priority: CrewPriority.Social),
    new CrewMember("social-b", "Rhea", "Medic", -Day, EngineeringSkill: 0, Priority: CrewPriority.Social),
    new CrewMember("rest", "Eli", "Communications", -Day, EngineeringSkill: 0, Priority: CrewPriority.Rest)
}, new ConsumptionRates(1000, 2000), 3000000, 3000000, 10000);
var autonomous = AutonomousCrew();
autonomous.ScheduleVoyage("Mars", 0, 200 * Day, 3000, 2000);
autonomous.DelegateMaintenance();
autonomous.AdvanceTo(Day);
var dayOne = autonomous.Snapshot();
Check(dayOne.Maintenance!.Mode == CrewManagementMode.Autonomous, "autonomy active");
Check(dayOne.Maintenance.LeadId == "engineer", "skilled volunteer leads");
Check(dayOne.Crew.Single(x => x.Id == "engineer").Fatigue == 25, "maintenance fatigue");
Check(dayOne.Crew.Single(x => x.Id == "learner").LastActivity == CrewActivity.Study, "learner studies");
Check(dayOne.Crew.Single(x => x.Id == "rest").LastActivity == CrewActivity.Rest, "rest preference");
Check(dayOne.Maintenance.Relationships.Single().SocialDays == 1, "social pair spends time together");
autonomous.AdvanceTo(10 * Day);
var tenth = autonomous.Snapshot();
Check(tenth.Crew.Single(x => x.Id == "engineer").MaintenanceShifts < 10, "autonomous engineer rests");
Check(tenth.Maintenance.Relationships.Any(p => p.FirstId == "social-a" && p.SecondId == "social-b" && p.Affinity == 10), "friendship affinity");
Check(tenth.History.Count(e => e.Kind == HistoryKind.CrewBondFormed) == 1, "friendship event");
var restoredAutonomy = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(autonomous))!);
autonomous.AdvanceTo(30 * Day);
for (long t = 10 * Day + 43213; t < 30 * Day; t += 43213) restoredAutonomy.AdvanceTo(t);
restoredAutonomy.AdvanceTo(30 * Day);
Check(Canonical(autonomous) == Canonical(restoredAutonomy), "autonomy deterministic after reload and time partition");
autonomous.OrderMaintenance("rest", "social-a");
autonomous.AdvanceTo(31 * Day);
var ordered = autonomous.Snapshot();
Check(ordered.Maintenance!.Mode == CrewManagementMode.CaptainOrders && ordered.Maintenance.LeadId == "rest", "captain overrides volunteering");
Check(ordered.Crew.Single(x => x.Id == "rest").LastActivity == CrewActivity.Maintenance, "ordered reluctant crew works");
autonomous.DelegateMaintenance();
autonomous.AdvanceTo(32 * Day);
Check(autonomous.Snapshot().Maintenance!.Mode == CrewManagementMode.Autonomous, "return to autonomy");
Check(autonomous.Snapshot().Maintenance!.LeadId != "rest", "orders no longer bind");
var conflict = AutonomousCrew();
conflict.ScheduleVoyage("Mars", 0, 100 * Day, 0, 0);
conflict.OrderMaintenance("social-a", "social-b");
conflict.AdvanceTo(10 * Day);
var disputes = conflict.Snapshot();
Check(disputes.Maintenance!.Relationships.Single().Trust == -10, "failed cooperation creates friction");
Check(disputes.History.Count(e => e.Kind == HistoryKind.CrewConflict) == 1, "conflict threshold event");
Check(disputes.Crew.Single(x => x.Id == "social-a").Fatigue == 100, "ordered work can exhaust crew");
conflict.AdvanceTo(20 * Day);
Check(conflict.Snapshot().History.Count(e => e.Kind == HistoryKind.CrewConflict) == 1, "conflict not repeated daily");
var learning = AutonomousCrew();
learning.ScheduleVoyage("Mars", 0, 100 * Day, 0, 0);
learning.OrderMaintenance(null);
learning.AdvanceTo(20 * Day);
Check(learning.Snapshot().Crew.Single(x => x.Id == "learner").EngineeringSkill > 10, "study increases engineering competency");
var invalidAutonomy = autonomous.Snapshot();
invalidAutonomy.Crew[0] = invalidAutonomy.Crew[0] with { Fatigue = 101 };
Reject<InvalidDataException>(() => SimulationCore.Restore(invalidAutonomy), "invalid fatigue rejected");
Reject<ArgumentException>(() => autonomous.OrderMaintenance("missing"), "invalid captain order");
// A child becomes a trained successor while the founding generation ages.
const long Year = SimulationCore.SecondsPerYear;
SimulationCore Family() => SimulationCore.Create(new[] {
    new CrewMember("founder", "Morgan", "Engineer", -47 * Year, EngineeringSkill: 95),
    new CrewMember("parent", "Sana", "Scientist", -30 * Year, EngineeringSkill: 10)
}, new ConsumptionRates(1000, 2000), 1000000000, 1000000000, 0);
var family = Family();
family.EnableLifeCycles(populationCapacity: 4);
Check(family.Snapshot().LifeCycles!.ChiefEngineerId == "founder", "founding engineer appointed");
family.DelegateMaintenance();
family.RegisterBirth("child", "Rowan", "parent", "founder");
Check(family.Snapshot().Crew.Single(c => c.Id == "child").Generation == 1, "second generation identity");
Check(family.Snapshot().Crew.Single(c => c.Id == "child").LifeStage == LifeStage.Child, "child life stage");
Reject<ArgumentException>(() => family.RegisterBirth("child", "Duplicate", "parent"), "duplicate birth rejected");
Reject<ArgumentException>(() => family.OrderMaintenance("child"), "children cannot be assigned maintenance");
Reject<ArgumentException>(() => family.RegisterBirth("invalid", "Invalid", "child"), "child cannot be parent");
family.AdvanceTo(12 * Year);
var education = family.Snapshot().Crew.Single(c => c.Id == "child");
Check(education.MentorId == "founder" && education.MentoredDays > 0, "child receives mentorship");
Check(education.EngineeringSkill >= 40, "education transfers competency");
Check(education.MaintenanceShifts == 0, "children never assigned shifts");
var familyReloaded = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(family))!);
family.AdvanceTo(18 * Year);
for (long t = 12 * Year + 31 * Day + 17; t < 18 * Year; t += 31 * Day + 17)
    familyReloaded.AdvanceTo(t);
familyReloaded.AdvanceTo(18 * Year);
Check(Canonical(family) == Canonical(familyReloaded), "decades of time partition and reload agree");
var succession = family.Snapshot();
Check(succession.Crew.Single(c => c.Id == "founder").LifeStage == LifeStage.Retired, "founder retires");
Check(succession.Crew.Single(c => c.Id == "child").LifeStage == LifeStage.Adult, "child becomes adult");
Check(succession.LifeCycles!.ChiefEngineerId == "child", "mentored successor inherits engineering responsibility");
Check(succession.History.Any(e => e.Kind == HistoryKind.EngineeringSuccession && e.Detail.Contains("founder -> child")), "succession recorded");
Reject<ArgumentException>(() => family.OrderMaintenance("founder"), "retirees cannot be ordered to maintain");
family.RegisterBirth("grandchild", "Ari", "child");
Check(family.Snapshot().Crew.Single(c => c.Id == "grandchild").Generation == 2, "third generation");
Reject<InvalidOperationException>(() => family.RegisterBirth("overflow", "Overflow", "child"), "capacity enforced");
family.AdvanceTo(38 * Year);
var legacy = family.Snapshot();
Check(legacy.Crew.Single(c => c.Id == "founder").DeathSecond == 38 * Year, "mortality recorded at scenario maximum age");
Check(legacy.Crew.Single(c => c.Id == "child").ParentTwoId == "founder", "deceased parent remains addressable");
Check(legacy.Crew.Single(c => c.Id == "grandchild").LifeStage == LifeStage.Adult, "third generation matures");
Check(legacy.History.Count(e => e.Kind == HistoryKind.CrewDied && e.Detail.StartsWith("founder:")) == 1, "death recorded once");
var emptyHabitat = SimulationCore.Create(new[] {
    new CrewMember("elder", "Elder", "Engineer", -84 * Year, EngineeringSkill: 90)
}, new ConsumptionRates(1000, 2000), 1000000, 1000000, 0);
emptyHabitat.EnableLifeCycles();
emptyHabitat.AdvanceTo(Year);
var lastFood = emptyHabitat.Snapshot().FoodUnits;
emptyHabitat.AdvanceTo(2 * Year);
Check(emptyHabitat.Snapshot().FoodUnits == lastFood, "deceased crew stop consuming food");
Check(emptyHabitat.Forecast().LimitingSupply == ResourceShortage.None, "empty habitat has no consumption limit");
var corruptFamily = family.Snapshot();
int childIndex = Array.FindIndex(corruptFamily.Crew, c => c.Id == "child");
corruptFamily.Crew[childIndex] = corruptFamily.Crew[childIndex] with { ParentOneId = "grandchild" };
Reject<InvalidDataException>(() => SimulationCore.Restore(corruptFamily), "invalid lineage chronology rejected");
// A finite regenerative economy: every gram has a source and a destination.
var design = new EconomyDesign(3000, 500, 1000, 800, 500, 6000, 90, 200,
    100000, 10000000, 10000);
SimulationCore Colony(EconomyDesign? custom = null, long food = 10000, long precursor = 30000000,
    long material = 1000000, long water = 5000000, long parts = 1000)
{
    var result = SimulationCore.Create(new[] {
        new CrewMember("a", "Engineer", "Engineer", -30 * Year, EngineeringSkill: 90),
        new CrewMember("b", "Grower", "Scientist", -25 * Year, EngineeringSkill: 10),
        new CrewMember("c", "Operator", "Technician", -25 * Year, EngineeringSkill: 10),
        new CrewMember("d", "Resident", "Medic", -25 * Year, EngineeringSkill: 10)
    }, new ConsumptionRates(1000, 2000), food, water, 0);
    result.EnableLifeCycles(populationCapacity: 4);
    result.AssignMaintenance("a");
    result.EnableEconomy(custom ?? design, precursor, material, parts);
    return result;
}
var colony = Colony();
var flow = colony.EconomyForecast();
Check(flow.AdultOperators == 3 && flow.FoodProduction == 6000, "production staffing");
Check(flow.WaterRecovery == 7200, "reclamation rate");
Check(flow.PartsProduction == 200, "workshop rating");
Check(flow.EssentialWatts + flow.FoodWatts + flow.RecyclerWatts + flow.WorkshopWatts <= flow.GenerationWatts, "power conservation");
var initialEconomy = colony.Snapshot();
colony.AdvanceTo(100 * Day);
var hundred = colony.Snapshot();
Check(hundred.FoodGrams == 100000, "food storage cap");
Check(hundred.Economy!.FoodProducedUnits == 490000m * Day, "full tank curtails food conversion");
Check(hundred.Economy.PrecursorUnits + hundred.Economy.FoodProducedUnits == initialEconomy.Economy!.PrecursorUnits, "food precursor conservation");
Check(hundred.FoodUnits == initialEconomy.FoodUnits + hundred.Economy.FoodProducedUnits - 400000m * Day, "food stock balance");
Check(hundred.WaterUnits == initialEconomy.WaterUnits - 800000m * Day + hundred.Economy.WaterRecoveredUnits, "water balance");
Check(hundred.Economy.PartsUnits + hundred.Economy.PartsUsedUnits == initialEconomy.Economy.PartsUnits + hundred.Economy.PartsProducedUnits, "repair parts conservation");
Check(hundred.Economy.MaterialUnits + hundred.Economy.PartsProducedUnits == initialEconomy.Economy.MaterialUnits, "manufacturing material conservation");
Check(hundred.Maintenance!.ConditionBasisPoints == 10000, "funded repair maintains condition");
var economyClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(colony))!);
colony.AdvanceTo(120 * Day);
for (long t = 100 * Day + 12347; t < 120 * Day; t += 12347) economyClone.AdvanceTo(t);
economyClone.AdvanceTo(120 * Day);
Check(Canonical(colony) == Canonical(economyClone), "economy save and time partition invariance");
colony.AdvanceTo(10 * Year);
Check(colony.Snapshot().Second == 10 * Year, "ten-year finite regenerative habitat");
Check(colony.Snapshot().Blocked == ResourceShortage.None, "ten-year habitat survives");
var limited = Colony(design with { GenerationWatts = 1300 }, food: 0);
Check(limited.EconomyForecast().FoodProduction == 0, "water-first priority");
Check(limited.AdvanceTo(Day) == 0 && limited.Snapshot().Blocked == ResourceShortage.Food, "power deficit blocks food");
limited.SetPowerPolicy(PowerPolicy.FoodFirst);
Check(limited.EconomyForecast().FoodProduction == 4800, "power reallocation");
Check(limited.Snapshot().Blocked == ResourceShortage.None, "power policy resolves shortage");
limited.AdvanceTo(Day);
Check(limited.Snapshot().FoodGrams == 800, "food production and consumption simultaneous");
var oldMaterials = limited.Snapshot().Economy!.MaterialUnits;
limited.BuildInfrastructure(Infrastructure.SolarArray);
Check(limited.Snapshot().Economy!.Design.GenerationWatts == 1800, "power capacity expansion");
Check(limited.Snapshot().Economy!.MaterialUnits == oldMaterials - 50000 * Day, "construction consumes material");
limited.BuildInfrastructure(Infrastructure.Housing);
Check(limited.Snapshot().LifeCycles!.PopulationCapacity == 6, "housing expands birth capacity");
limited.RegisterBirth("new", "New resident", "b");
Check(limited.EconomyForecast().FoodDemand == 5000, "population raises demand");
var powerless = Colony(design with { GenerationWatts = 0 }, material: 0, parts: 0);
powerless.AdvanceTo(Day);
Check(powerless.Snapshot().Maintenance!.ConditionBasisPoints == 9955, "no parts means no repair");
Check(powerless.Snapshot().Economy!.PartsUsedUnits == 0, "no phantom parts");
Reject<InvalidOperationException>(() => powerless.BuildInfrastructure(Infrastructure.SolarArray), "construction without stock rejected");
Reject<InvalidOperationException>(() => powerless.Resupply(1000000, 0, 0), "storage overflow rejected");
var noFeed = Colony(food: 1000, precursor: 0);
Check(noFeed.AdvanceTo(Day) == Day / 4, "no feedstock cannot create food");
noFeed.StockEconomy(10000, 0);
Check(noFeed.Snapshot().Blocked == ResourceShortage.None, "delivery can resolve production shortage");
noFeed.AdvanceTo(Day);
Check(noFeed.Snapshot().Second == Day, "resume after delivery");
var badEconomy = colony.Snapshot();
Reject<InvalidDataException>(() => SimulationCore.Restore(badEconomy with {
    Economy = badEconomy.Economy! with { PartsUnits = -1 }
}), "invalid economy snapshot rejected");
// Persistent campaign and atomic settlement exchange.
var campaignCore = Colony();
var earth = new Settlement("earth", "Earth", 149597870.7, 0,
    new CargoStock(100000, 10000000, 200000000, 50000000, 5000000, 10000),
    new CargoStock(4, 1, 2, 3, 5, 10), 1000000);
var mars = earth with { Id = "mars", Name = "Mars", RadiusKm = 227939200, EpochAngle = 46 * Math.PI / 180 };
campaignCore.EnableCampaign("earth", 1000000, 20000000, 30000000, 150000000, 3000,
    new[] { earth, mars });
var campaignStart = campaignCore.Snapshot();
campaignCore.TradeCargo(Cargo.Propellant, 10000);
var fueled = campaignCore.Snapshot();
Check(fueled.FuelGrams == 10000000, "purchased propellant credited");
Check(fueled.Campaign!.Settlements[0].Stock.Propellant == earth.Stock.Propellant - 10000000, "station stock debited");
Check(fueled.Campaign.Credits + fueled.Campaign.Settlements[0].Credits ==
    campaignStart.Campaign!.Credits + earth.Credits, "credits conserved");
campaignCore.TradeCargo(Cargo.Material, -10);
Check(campaignCore.Snapshot().Economy!.MaterialUnits == campaignStart.Economy!.MaterialUnits - 10000 * Day, "sell cargo debits ship");
Check(campaignCore.Snapshot().Campaign!.Settlements[0].Stock.Material == earth.Stock.Material + 10000, "sell cargo credits port");
var beforeRejectedTrade = Canonical(campaignCore);
Reject<InvalidOperationException>(() => campaignCore.TradeCargo(Cargo.Propellant, 300000), "finite station stock enforced");
Reject<InvalidDataException>(() => campaignCore.TradeCargo(Cargo.Propellant, 30000), "fuel tank capacity enforced");
Reject<InvalidOperationException>(() => campaignCore.TradeCargo(Cargo.Propellant, -11000), "cannot sell missing cargo");
Reject<InvalidOperationException>(() => campaignCore.StockEconomy(1, 1), "campaign disallows free precursor grants");
Reject<InvalidOperationException>(() => campaignCore.Resupply(1, 1, 1), "campaign disallows free supply grants");
Check(Canonical(campaignCore) == beforeRejectedTrade, "rejected trade is atomic");
var campaignSnapshot = campaignCore.Snapshot();
campaignSnapshot.Campaign!.Settlements[0] = mars;
Check(campaignCore.Snapshot().Campaign!.Settlements[0].Id == "earth", "settlement array snapshot isolation");
var transfer = new TransferParameters(earth.RadiusKm, mars.RadiusKm, SimulationCore.SolarMu,
    earth.EpochAngle, mars.EpochAngle, (long)Math.Ceiling(SimulationCore.CampaignWetMass(campaignCore.Snapshot())), 3000);
Reject<InvalidOperationException>(() => campaignCore.ScheduleVoyage("earth", 0, Day, 0, 0, transfer), "same port route refused");
Reject<ArgumentException>(() => campaignCore.ScheduleVoyage("mars", 0, Day, 0, 0), "campaign requires transfer definition");
campaignCore.ScheduleVoyage("mars", Day, 2 * Day, 1000, 1000, transfer);
Check(!campaignCore.Snapshot().Campaign!.Docked, "plotting closes docking");
Reject<InvalidOperationException>(() => campaignCore.TradeCargo(Cargo.Food, 1), "no remote trade");
Reject<InvalidOperationException>(() => campaignCore.DockAtArrival(), "no premature docking");
campaignCore.AdvanceTo(3 * Day);
Check(campaignCore.Snapshot().Stage == VoyageStage.Arrived && !campaignCore.Snapshot().Campaign!.Docked, "arrival requires explicit docking");
campaignCore.DockAtArrival();
Check(campaignCore.Snapshot().Campaign!.PortId == "mars" && campaignCore.Snapshot().Campaign!.Docked, "dock at arrival settlement");
campaignCore.TradeCargo(Cargo.Propellant, 1);
Check(campaignCore.Snapshot().Campaign!.Settlements[1].Stock.Propellant == mars.Stock.Propellant - 1000, "destination inventory used");
var campaignRestored = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(campaignCore))!);
Check(Canonical(campaignRestored) == Canonical(campaignCore), "campaign snapshot round trip");
Reject<InvalidDataException>(() => SimulationCore.Restore(campaignCore.Snapshot() with {
    Campaign = campaignCore.Snapshot().Campaign! with { PortId = "earth" }
}), "invalid docking snapshot rejected");
// Independent settlements change stock and issue funded requests.
SimulationCore LivingMarkets()
{
    var result = Colony();
    result.EnableCampaign("earth", 1000000, 20000000, 30000000, 150000000, 3000,
        new[] { earth, mars with { Stock = mars.Stock with { Water = 1000 } } });
    var zero = new CargoStock(0, 0, 0, 0, 0, 0);
    var capacity = new CargoStock(100000000, 100000000, 300000000, 100000000, 100000000, 10000000);
    var targets = new CargoStock(100000, 2000000, 1000000, 1000000, 1000000, 10000);
    result.EnableSettlementIndustry("earth", 10, new CargoStock(11000, 20000, 1000, 0, 0, 0),
        zero, capacity, targets);
    result.EnableSettlementIndustry("mars", 10, new CargoStock(10000, 10000, 0, 0, 1000, 0),
        zero, capacity, targets);
    return result;
}
var markets = LivingMarkets();
var marketStart = markets.Snapshot();
Check(markets.DeliveryOffers().Any(o => o.PortId == "mars" && o.Cargo == Cargo.Water && o.Kilograms == 1000), "shortage creates delivery offer");
Check(marketStart.Campaign!.Settlements[1].CreditsPerKg.Water == 2, "scarcity doubles base price");
var contractId = markets.AcceptDelivery("mars", Cargo.Water);
var accepted = markets.Snapshot();
var contract = accepted.Campaign!.Contracts!.Single();
Check(contract.Id == contractId && contract.RewardCredits == 3000, "contract terms locked");
Check(accepted.Campaign.Settlements[1].Credits == mars.Credits - contract.RewardCredits, "reward escrow debited");
Check(!markets.DeliveryOffers().Any(o => o.PortId == "mars" && o.Cargo == Cargo.Water), "duplicate active offer excluded");
Reject<InvalidOperationException>(() => markets.DeliverContract(contractId), "cannot deliver remotely");
markets.AdvanceTo(Day);
var dayMarket = markets.Snapshot();
Check(dayMarket.Campaign!.Settlements[0].Stock.Food == earth.Stock.Food + 1000, "remote production and consumption");
Check(dayMarket.Campaign.Settlements[1].Stock.Water == 0, "stock bounded at zero");
Check(dayMarket.Campaign.Settlements[1].Industry!.UnmetDemand.Water == 9000, "unmet demand recorded");
Check(dayMarket.History.Any(h => h.Kind == HistoryKind.SettlementShortage && h.Detail == "mars: Water"), "shortage transition event");
var marketClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(markets))!);
markets.AdvanceTo(10 * Day);
for (long t = Day + 17117; t < 10 * Day; t += 17117) marketClone.AdvanceTo(t);
marketClone.AdvanceTo(10 * Day);
Check(Canonical(markets) == Canonical(marketClone), "market partition and reload invariance");
Check(markets.Snapshot().History.Count(h => h.Kind == HistoryKind.SettlementShortage && h.Detail == "mars: Water") == 1, "shortage not logged daily");
var mt = transfer with { WetMassGrams = (long)Math.Ceiling(SimulationCore.CampaignWetMass(markets.Snapshot())) };
markets.ScheduleVoyage("mars", 0, Day, 0, 0, mt);
markets.AdvanceTo(11 * Day);
markets.DockAtArrival();
Reject<InvalidOperationException>(() => markets.TradeCargo(Cargo.Water, 1), "destination purchase cannot satisfy active contract");
var beforeDelivery = markets.Snapshot();
markets.DeliverContract(contractId);
var delivered = markets.Snapshot();
Check(delivered.Campaign!.Contracts!.Single().Status == ContractStatus.Delivered, "delivery completed");
Check(delivered.Campaign.Credits == beforeDelivery.Campaign!.Credits + contract.RewardCredits, "escrow credited once");
Check(delivered.Campaign.Settlements[1].Stock.Water == beforeDelivery.Campaign.Settlements[1].Stock.Water + 1000000, "delivery physically credits settlement");
Check(delivered.WaterUnits == beforeDelivery.WaterUnits - 1000000 * Day, "delivery removes ship cargo");
Reject<InvalidOperationException>(() => markets.DeliverContract(contractId), "no duplicate reward");
markets.AdvanceTo(12 * Day);
Check(markets.Snapshot().History.Any(h => h.Kind == HistoryKind.SettlementRecovery && h.Detail == "mars: Water"), "delivery resolves local deficit");
Check(markets.Snapshot().Campaign!.Settlements[1].Industry!.DaysOperated == 12, "station operates during travel");
var expiring = LivingMarkets();
var expiredId = expiring.AcceptDelivery("mars", Cargo.Water);
expiring.AdvanceTo(730 * Day);
var expired = expiring.Snapshot();
Check(expired.Campaign!.Contracts!.Single().Status == ContractStatus.Expired, "deadline expires contract");
Check(expired.Campaign.Settlements[1].Credits == mars.Credits, "expired escrow refunded");
Check(expired.History.Count(h => h.Kind == HistoryKind.ContractExpired && h.Detail == expiredId) == 1, "expiry event once");
Check(expired.Campaign.Settlements[0].Industry!.DaysOperated == 730, "two years independent production");
Reject<InvalidDataException>(() => SimulationCore.Restore(expired with {
    Campaign = expired.Campaign with { Contracts = new[] { expired.Campaign.Contracts.Single() with { Status = ContractStatus.Accepted } } }
}), "invalid expired contract rejected");
// Civic institutions respond to the actual economy and the ship's actions.
SimulationCore GovernedMarkets()
{
    var result = LivingMarkets();
    result.EnableSettlementGovernance("earth", CivicCharter.CooperativeCouncil);
    result.EnableSettlementGovernance("mars", CivicCharter.IndustrialDirectorate);
    return result;
}
var politics = GovernedMarkets();
Check(politics.Snapshot().Campaign!.Relations!.Single().Standing == 0, "initial bilateral diplomacy");
politics.TradeCargo(Cargo.Water, 4000);
var reliefId = politics.AcceptDelivery("mars", Cargo.Water);
politics.AdvanceTo(30 * Day);
var month = politics.Snapshot();
Check(month.Campaign!.Settlements[1].Governance!.Policy == CivicPolicy.EmergencyConservation, "persistent scarcity triggers conservation");
Check(month.Campaign.Settlements[1].Governance!.Confidence == 66, "shortage lowers public confidence");
Check(month.Campaign.Settlements[0].Governance!.Confidence == 79, "stable economy improves confidence");
Check(month.History.Count(h => h.Kind == HistoryKind.SettlementPolicyChanged) == 1, "policy transition recorded");
long unmetBefore = month.Campaign.Settlements[1].Industry!.UnmetDemand.Water;
politics.AdvanceTo(31 * Day);
Check(politics.Snapshot().Campaign!.Settlements[1].Industry!.UnmetDemand.Water - unmetBefore == 6000,
    "conservation reduces resident water demand");
var politicsClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(politics))!);
politics.AdvanceTo(270 * Day);
for (long t = 31 * Day + 13 * Day + 131; t < 270 * Day; t += 13 * Day + 131) politicsClone.AdvanceTo(t);
politicsClone.AdvanceTo(270 * Day);
Check(Canonical(politics) == Canonical(politicsClone), "politics partition and save invariance");
var crisis = politics.Snapshot();
Check(crisis.Campaign!.Settlements[1].Governance!.ConfidenceEmergency, "confidence crisis reached");
Check(crisis.History.Count(h => h.Kind == HistoryKind.ConfidenceCrisis) == 1, "confidence crisis transition once");
Check(SimulationCore.RelationStatus(crisis.Campaign.Relations!.Single().Standing) == DiplomaticStatus.Strained, "resource imbalance strains relations");
var politicalLeg = transfer with { WetMassGrams = (long)Math.Ceiling(SimulationCore.CampaignWetMass(crisis)) };
politics.ScheduleVoyage("mars", 0, Day, 0, 0, politicalLeg);
politics.AdvanceTo(271 * Day);
politics.DockAtArrival();
Check(politics.QuoteMarket(Cargo.Water, true) == 3, "strained relation affects purchase quote");
politics.DeliverContract(reliefId);
Check(politics.Snapshot().Campaign!.Settlements[1].Governance!.ShipReputation == 10, "delivery builds ship reputation");
Check(politics.Snapshot().History.Any(h => h.Kind == HistoryKind.ShipReputationChanged), "reputation history");
politics.TradeCargo(Cargo.Water, -7000);
politics.AdvanceTo(300 * Day);
Check(politics.Snapshot().Campaign!.Settlements[1].Governance!.Policy == CivicPolicy.EmergencyConservation, "partial relief month retains emergency policy");
politics.AdvanceTo(330 * Day);
Check(politics.Snapshot().Campaign!.Settlements[1].Governance!.Policy == CivicPolicy.Normal, "full healthy review ends emergency policy");
politics.AdvanceTo(780 * Day);
var recoveredPolitics = politics.Snapshot();
Check(recoveredPolitics.Second == 780 * Day, "long civic recovery scenario completes");
Check(!recoveredPolitics.Campaign!.Settlements[1].Governance!.ConfidenceEmergency, "sustained recovery restores legitimacy");
Check(recoveredPolitics.History.Any(h => h.Kind == HistoryKind.ConfidenceRecovered), "confidence recovery recorded");
Check(recoveredPolitics.Campaign.Relations!.Single().Standing > crisis.Campaign.Relations.Single().Standing, "relations recover with healthy reserves");
var missed = GovernedMarkets();
missed.AcceptDelivery("mars", Cargo.Water);
missed.AdvanceTo(730 * Day);
Check(missed.Snapshot().Campaign!.Settlements[1].Governance!.ShipReputation == -8, "expired contract damages reputation");
var invalidPolitics = politics.Snapshot();
Reject<InvalidDataException>(() => SimulationCore.Restore(invalidPolitics with {
    Campaign = invalidPolitics.Campaign! with { Relations = new[] { new DiplomaticRelation("mars", "earth", 0) } }
}), "invalid diplomatic pair rejected");
var politicsSnapshot = politics.Snapshot();
politicsSnapshot.Campaign!.Relations![0] = new DiplomaticRelation("earth", "mars", -100);
Check(politics.Snapshot().Campaign!.Relations![0].Standing != -100, "diplomatic snapshot isolated");
// Director is a read-only interpretation, not a competing simulation authority.
var director = GovernedMarkets();
var beforeBrief = Canonical(director);
var brief = director.GetDirectorBrief();
Check(Canonical(director) == beforeBrief, "director read-only including choice validation");
Check(brief.Revision == director.GetDirectorBrief().Revision, "stable briefing revision");
Check(brief.Encounters.All(e => e.EvidenceIds.Length > 0 && e.EvidenceIds.All(id => brief.Facts.Any(f => f.Id == id))), "all encounters cite facts");
var waterOffer = brief.Encounters.Single(e => e.Id == "offer:mars:Water");
Check(waterOffer.Choices.Single().Kind == DirectorActionKind.AcceptDelivery, "actual funded offer surfaced");
Reject<InvalidOperationException>(() => director.ExecuteDirectorChoice(brief.Revision, waterOffer.Id, "invent-money"), "unknown choice rejected");
Reject<InvalidOperationException>(() => director.ExecuteDirectorChoice("forged", waterOffer.Id, "accept"), "forged revision rejected");
Check(Canonical(director) == beforeBrief, "invalid choices cannot change world");
director.ExecuteDirectorChoice(brief.Revision, waterOffer.Id, "accept");
var contractBrief = director.GetDirectorBrief();
var directorContract = director.Snapshot().Campaign!.Contracts!.Single();
Check(directorContract.Status == ContractStatus.Accepted, "director delegates to escrow command");
Check(director.Snapshot().History.Last().Kind == HistoryKind.DirectorDecision, "decision chronicle");
Check(contractBrief.Encounters.Single(e => e.Id == "contract:" + directorContract.Id).Choices.Length == 0, "remote delivery not advertised");
Reject<InvalidOperationException>(() => director.ExecuteDirectorChoice(brief.Revision, waterOffer.Id, "accept"), "stale choice rejected");
var directorReload = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(director))!);
Check(directorReload.GetDirectorBrief().Revision == contractBrief.Revision, "revision survives save/load");
director.AdvanceTo(30 * Day);
Check(director.GetDirectorBrief().Encounters.Any(e => e.Id == "civic:mars"), "actual civic policy produces story");
var crisisBrief = politics.GetDirectorBrief();
Check(crisisBrief.Encounters.All(e => e.EvidenceIds.All(id => crisisBrief.Facts.Any(f => f.Id == id))), "historical and current evidence resolve");
var shortageDirector = Colony(design with { GenerationWatts = 1300 }, food: 0);
shortageDirector.AdvanceTo(Day);
var emergency = shortageDirector.GetDirectorBrief();
Check(emergency.Encounters.First().Id == "ship:supply-risk", "survival warning prioritized");
Check(emergency.Encounters.First().Choices.Any(c => c.Kind == DirectorActionKind.FoodFirst), "valid shortage response offered");
shortageDirector.ExecuteDirectorChoice(emergency.Revision, "ship:supply-risk", "food");
Check(shortageDirector.Snapshot().Blocked == ResourceShortage.None, "director response uses actual simulation policy");
Reject<ArgumentException>(() => SimulationCore.RankDirectorEncounters(brief, new[] { "fabricated" }), "presenter cannot invent encounter");
Reject<ArgumentException>(() => SimulationCore.RankDirectorEncounters(brief, new[] { waterOffer.Id, waterOffer.Id }), "presenter duplicate rejected");
Check(SimulationCore.RankDirectorEncounters(brief, Array.Empty<string>()).Length == brief.Encounters.Length, "presenter cannot hide facts");
var ranked = SimulationCore.RankDirectorEncounters(emergency, emergency.Encounters.Select(e => e.Id).Reverse().ToArray());
Check(ranked.First().Priority >= 95, "critical warnings cannot be demoted");
var successorStory = Family();
successorStory.EnableLifeCycles();
successorStory.RegisterBirth("student", "Rowan", "parent", "founder");
successorStory.AdvanceTo(13 * Year);
Check(successorStory.GetDirectorBrief().Encounters.Any(e => e.Id == "crew:succession"), "retirement story grounded in age");
var exportedBrief = JsonDocument.Parse(director.ExportDirectorBrief());
Check(exportedBrief.RootElement.GetProperty("revision").GetString() == director.GetDirectorBrief().Revision, "export matches live revision");
Check(exportedBrief.RootElement.GetProperty("encounters").EnumerateArray().All(e => e.GetProperty("evidenceIds").GetArrayLength() > 0), "export contains evidence links");
string Presentation(string revision, string[] ids) => JsonSerializer.Serialize(new { revision, rankedIds = ids, mode = "external" });
Check(SimulationCore.ReadDirectorPresentation(brief, Presentation(brief.Revision, new[] { waterOffer.Id })).Length == brief.Encounters.Length, "optional presenter round trip");
Reject<InvalidOperationException>(() => SimulationCore.ReadDirectorPresentation(brief, Presentation("stale", new[] { waterOffer.Id })), "stale external ranking rejected");
Reject<ArgumentException>(() => SimulationCore.ReadDirectorPresentation(brief, Presentation(brief.Revision, new[] { "fabricated" })), "external unknown encounter rejected");
var activeBrief = director.GetDirectorBrief();
var commitment = activeBrief.Encounters.Single(e => e.Id == "contract:" + directorContract.Id);
Check(commitment.EvidenceIds.Contains("civic:mars") && commitment.EvidenceIds.Contains("ship:supplies") &&
    commitment.EvidenceIds.Contains(commitment.Id + ":cargo"), "contract story connects local politics and ship cargo");
Check(waterOffer.Choices.Single().Preview!.Contains("Reserve 3000 station credits"), "contract preview derives escrow effect");
Check(emergency.Encounters.First().Choices.Single(c => c.Kind == DirectorActionKind.FoodFirst).Preview!.Contains("Shortage: Food -> None"), "policy preview derives actual shortage relief");
// Persistent arcs are reconstructed from typed events and stable identities.
var arcBefore = Canonical(family);
var lifeArcs = family.GetNarrativeArcs();
Check(Canonical(family) == arcBefore, "arc projection does not mutate simulation");
var founderArc = lifeArcs.Single(a => a.Id == "life:founder");
var childArc = lifeArcs.Single(a => a.Id == "life:child");
Check(founderArc.Status == NarrativeArcStatus.Completed, "deceased founder arc retained");
Check(childArc.Status == NarrativeArcStatus.Developing, "successor life remains developing");
Check(childArc.RelatedArcIds.Contains("life:founder") && childArc.RelatedArcIds.Contains("life:grandchild"), "three generation continuity");
Check(childArc.Milestones.Any(m => m.Text.Contains("MentorAssigned")) &&
    childArc.Milestones.Any(m => m.Text.Contains("EngineeringSuccession")), "education and succession in same arc");
Check(founderArc.Milestones.Any(m => m.Text.Contains("CrewRetired")) && founderArc.Milestones.Any(m => m.Text.Contains("CrewDied")), "retirement and death retained");
Check(lifeArcs.All(a => a.RelatedArcIds.All(id => lifeArcs.Any(b => b.Id == id))), "all arc links resolve");
Check(lifeArcs.All(a => a.Milestones.Where(m => m.Sequence.HasValue).All(m => family.Snapshot().History.Any(e => e.Sequence == m.Sequence && e.Second == m.Second))), "milestones resolve to history");
Check(family.ExportNarrativeArcs() == SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(family))!).ExportNarrativeArcs(), "decades of arcs persist across reload");
var politicalArcs = politics.GetNarrativeArcs();
var reliefArc = politicalArcs.Single(a => a.Id == "delivery:" + reliefId);
var civicArc = politicalArcs.Single(a => a.Kind == NarrativeArcKind.CivicCrisis);
Check(civicArc.Status == NarrativeArcStatus.Completed, "crisis closes only on recorded recovery");
Check(reliefArc.RelatedArcIds.Contains(civicArc.Id) && civicArc.RelatedArcIds.Contains(reliefArc.Id), "delivery overlaps exact civic episode");
Check(civicArc.Summary.Contains("does not establish causation"), "no invented causal attribution");
Check(civicArc.Milestones.All(m => m.Sequence.HasValue && politics.Snapshot().History.Single(e => e.Sequence == m.Sequence).Subjects!.PortId == "mars"), "civic arc excludes other ports");
Check(missed.GetNarrativeArcs().Single(a => a.Kind == NarrativeArcKind.Delivery).Status == NarrativeArcStatus.Failed, "expired contract remains failed arc");
Check(director.GetNarrativeArcs().Single(a => a.Kind == NarrativeArcKind.Delivery).Status == NarrativeArcStatus.Developing, "accepted contract remains developing");
var legacyHistory = politics.Snapshot();
var legacyProjection = SimulationCore.Restore(legacyHistory with { History = legacyHistory.History.Select(h => h with { Subjects = null }).ToArray() });
Check(legacyProjection.GetNarrativeArcs().Single(a => a.Id == "delivery:" + reliefId).Status == NarrativeArcStatus.Completed, "legacy contract state remains usable");
Check(!legacyProjection.GetNarrativeArcs().Any(a => a.Kind == NarrativeArcKind.CivicCrisis), "untyped legacy crisis is not invented");
var badHistory = politics.Snapshot();
int deliveryIndex = Array.FindIndex(badHistory.History, e => e.Kind == HistoryKind.ContractDelivered);
badHistory.History[deliveryIndex] = badHistory.History[deliveryIndex] with { Subjects = new HistorySubjects(PortId: "earth", ContractId: reliefId) };
Reject<InvalidDataException>(() => SimulationCore.Restore(badHistory), "mismatched contract subject rejected");
var misleading = politics.Snapshot();
int crisisIndex = Array.FindIndex(misleading.History, h => h.Kind == HistoryKind.ConfidenceCrisis);
misleading.History[crisisIndex] = misleading.History[crisisIndex] with { Detail = "earth: misleading display text" };
var exact = SimulationCore.Restore(misleading).GetNarrativeArcs().Single(a => a.Kind == NarrativeArcKind.CivicCrisis);
Check(exact.Id == civicArc.Id && exact.Title.Contains("Mars"), "identity is not parsed from display text");
var linkedBrief = director.GetDirectorBrief();
Check(linkedBrief.Encounters.Single(e => e.Id == "contract:" + directorContract.Id).RelatedArcIds!.Contains("delivery:" + directorContract.Id), "current commitment links to persistent arc");
Check(linkedBrief.Encounters.SelectMany(e => e.RelatedArcIds!).All(id => linkedBrief.ArcReferences!.Any(a => a.Id == id)), "director archive references resolve");
var successionBrief = successorStory.GetDirectorBrief();
Check(successionBrief.Encounters.Single(e => e.Id == "crew:succession").RelatedArcIds!.Contains("life:founder"), "retirement warning links to chief history");
// Individual agency develops from actual work, deprivation and personal effort.
var agencyFamily = Family();
agencyFamily.EnableLifeCycles(populationCapacity: 4);
agencyFamily.OrderMaintenance("founder");
agencyFamily.EnableCrewAgency();
agencyFamily.RegisterBirth("heir", "Rowan", "parent", "founder");
CrewMember FounderAgency() => agencyFamily.Snapshot().Crew.Single(p => p.Id == "founder");
Check(agencyFamily.Snapshot().Crew.Single(p => p.Id == "heir").Agency!.Ambition == CrewPriority.Learning, "child inherits a learning aspiration, not parental trust");
agencyFamily.AdvanceTo(5 * Day);
var exhausted = FounderAgency();
Check(exhausted.Agency!.Concern == CrewConcern.Overwork && exhausted.Agency.OverworkedDays == 3, "repeated forced exhaustion raises concern");
Check(exhausted.Agency.CaptainTrust == -6 && exhausted.Priority == CrewPriority.Rest, "overwork changes trust and priority");
Check(agencyFamily.Snapshot().Crew.Single(p => p.Id == "parent").Agency!.CaptainTrust == 0, "unaffected crewmate does not inherit grievance");
var concernBrief = agencyFamily.GetDirectorBrief();
var concernEncounter = concernBrief.Encounters.Single(e => e.Id == "concern:founder");
Check(concernEncounter.RelatedArcIds!.Contains("life:founder") && concernEncounter.Choices.Single().Kind == DirectorActionKind.GrantCrewRest, "personal concern grounded and actionable");
agencyFamily.ExecuteDirectorChoice(concernBrief.Revision, concernEncounter.Id, "rest");
Check(FounderAgency().Agency!.ProtectedRestDays == 7 && FounderAgency().Agency!.CaptainTrust == -6, "promise allocates rest without instant trust");
Check(agencyFamily.Snapshot().Maintenance!.LeadId == null, "protected rest releases existing captain orders");
Reject<InvalidOperationException>(() => agencyFamily.OrderMaintenance("founder"), "protected leave cannot be overridden");
Reject<InvalidOperationException>(() => agencyFamily.GrantCrewRest("founder"), "duplicate rest grant rejected");
agencyFamily.DelegateMaintenance();
agencyFamily.AdvanceTo(12 * Day);
Check(FounderAgency().MaintenanceShifts == exhausted.MaintenanceShifts, "autonomous staffing honors protected rest");
Check(FounderAgency().Agency!.ProtectedRestDays == 0 && FounderAgency().Agency!.CaptainTrust > exhausted.Agency.CaptainTrust, "actual rest restores trust");
agencyFamily.OrderMaintenance(null);
agencyFamily.AdvanceTo(13 * Day);
Check(FounderAgency().Agency!.Concern == CrewConcern.None && FounderAgency().Priority == CrewPriority.Duty, "sustained recovery restores personal priority");
Check(FounderAgency().Agency!.OverworkedDays == 3, "resolved grievance preserves experienced history");
Check(agencyFamily.GetNarrativeArcs().Single(a => a.Id == "life:founder").Milestones.Any(m => m.Text.Contains("CrewConcernResolved")), "personal concern recorded in life arc");
var rationAgency = Family();
rationAgency.EnableLifeCycles();
rationAgency.OrderMaintenance(null);
rationAgency.EnableCrewAgency();
rationAgency.SetRations(RationPolicy.Reduced);
rationAgency.AdvanceTo(Day / 2);
var rationClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(rationAgency))!);
rationAgency.SetRations(RationPolicy.Normal);
rationClone.SetRations(RationPolicy.Normal);
rationAgency.AdvanceTo(Day);
rationClone.AdvanceTo(Day / 2 + 137);
rationClone.AdvanceTo(Day);
Check(Canonical(rationAgency) == Canonical(rationClone), "partial day ration exposure survives save and partition");
Check(rationAgency.Snapshot().Crew[0].Agency!.ReducedRationDays == 1, "half-day deprivation recorded despite policy change");
rationAgency.SetRations(RationPolicy.Reduced);
rationAgency.AdvanceTo(7 * Day);
Check(rationAgency.Snapshot().Crew.All(p => p.Agency!.Concern == CrewConcern.Rations), "sustained ration pressure produces separate concerns");
var rationBrief = rationAgency.GetDirectorBrief();
rationAgency.ExecuteDirectorChoice(rationBrief.Revision, "concern:founder", "normal");
rationAgency.AdvanceTo(14 * Day);
Check(rationAgency.Snapshot().Crew.All(p => p.Agency!.Concern == CrewConcern.None && p.Agency.ReducedRationDays == 7), "ration concern resolves without forgetting deprivation");
var ambitions = SimulationCore.Create(new[] {
    new CrewMember("student", "Student", "Technician", -25 * Year, EngineeringSkill: 79, Priority: CrewPriority.Learning),
    new CrewMember("social-one", "One", "Medic", -25 * Year, EngineeringSkill: 0, Priority: CrewPriority.Social),
    new CrewMember("social-two", "Two", "Pilot", -25 * Year, EngineeringSkill: 0, Priority: CrewPriority.Social)
}, new ConsumptionRates(1000, 2000), 100000000, 100000000, 0);
ambitions.EnableLifeCycles();
ambitions.OrderMaintenance(null);
ambitions.EnableCrewAgency();
ambitions.AdvanceTo(60 * Day);
var mastered = ambitions.Snapshot().Crew.Single(p => p.Id == "student");
Check(mastered.Agency!.CompletedProjects >= 1 && mastered.Agency.Ambition == CrewPriority.Duty, "mastery changes ambition");
Check(ambitions.Snapshot().Crew.Single(p => p.Id == "social-one").Agency!.CompletedProjects == 2, "social project follows actual shared leisure");
Check(ambitions.Snapshot().History.Any(h => h.Kind == HistoryKind.CrewAmbitionChanged && h.Subjects!.CrewId == "student"), "aspiration change historical evidence");
agencyFamily.DelegateMaintenance();
agencyFamily.AdvanceTo(17 * Year);
var longAgency = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(agencyFamily))!);
agencyFamily.AdvanceTo(19 * Year);
for (long t = 17 * Year + 47 * Day + 3; t < 19 * Year; t += 47 * Day + 3) longAgency.AdvanceTo(t);
longAgency.AdvanceTo(19 * Year);
Check(Canonical(agencyFamily) == Canonical(longAgency), "agency deterministic over decades and save/load");
Check(FounderAgency().LifeStage == LifeStage.Retired && FounderAgency().Agency!.Ambition == CrewPriority.Social, "retirement changes lifelong ambition");
Check(FounderAgency().Agency!.OverworkedDays == 3, "decades later grievance experience persists");
Check(agencyFamily.Snapshot().Crew.Single(p => p.Id == "heir").Agency!.ExperiencedDays > 0, "next generation develops individual agency");
var corruptAgency = agencyFamily.Snapshot();
corruptAgency.Crew[0] = corruptAgency.Crew[0] with { Agency = corruptAgency.Crew[0].Agency! with { CaptainTrust = 101 } };
Reject<InvalidDataException>(() => SimulationCore.Restore(corruptAgency), "invalid agency snapshot rejected");
// Equal technical competence does not imply equal willingness.
var loyalty = SimulationCore.Create(new[] {
    new CrewMember("a", "A", "Engineer", -25 * Year, EngineeringSkill: 30),
    new CrewMember("b", "B", "Engineer", -25 * Year, EngineeringSkill: 30)
}, new ConsumptionRates(1000, 2000), 1000000, 1000000, 0);
loyalty.EnableLifeCycles();
loyalty.DelegateMaintenance();
loyalty.EnableCrewAgency();
var divergentOpinions = loyalty.Snapshot();
divergentOpinions.Crew[0] = divergentOpinions.Crew[0] with { Agency = divergentOpinions.Crew[0].Agency! with { CaptainTrust = -100 } };
divergentOpinions.Crew[1] = divergentOpinions.Crew[1] with { Agency = divergentOpinions.Crew[1].Agency! with { CaptainTrust = 100 } };
var divergentCrew = SimulationCore.Restore(divergentOpinions);
loyalty.AdvanceTo(Day);
divergentCrew.AdvanceTo(Day);
Check(loyalty.Snapshot().Maintenance!.LeadId == "a", "equal willingness uses stable identity tie break");
Check(divergentCrew.Snapshot().Maintenance!.LeadId == "b" && divergentCrew.Snapshot().Maintenance!.AssistantId == null,
    "captain trust influences autonomous work selection");
// Shared grievances can become a persistent association and accountable petition.
SimulationCore Collective()
{
    var result = Family();
    result.EnableLifeCycles();
    result.OrderMaintenance(null);
    result.EnableCrewAgency();
    result.EnableCollectiveAgency();
    return result;
}
var collective = Collective();
collective.SetRations(RationPolicy.Reduced);
collective.AdvanceTo(6 * Day);
Check(collective.Snapshot().Associations!.Length == 0, "no premature association");
collective.AdvanceTo(7 * Day);
var formedGroup = collective.Snapshot().Associations!.Single();
Check(formedGroup.Issue == CrewConcern.Rations && formedGroup.Petition == PetitionStatus.Open, "shared ration grievance forms petition");
Check(formedGroup.Founders.SequenceEqual(new[] { "founder", "parent" }), "actual affected residents found association");
Check(collective.Snapshot().History.Count(h => h.Kind == HistoryKind.AssociationFormed) == 1, "association formation recorded once");
var collectiveBrief = collective.GetDirectorBrief();
var collectiveEncounter = collectiveBrief.Encounters.Single(e => e.Id == "association:" + formedGroup.Id);
Check(collectiveEncounter.Choices.Length == 2 && collectiveEncounter.RelatedArcIds!.Contains(collectiveEncounter.Id), "collective petition actionable and linked");
var beforePetition = Canonical(collective);
Reject<InvalidOperationException>(() => collective.RespondToAssociation("fake", true), "unknown petition rejected");
Check(Canonical(collective) == beforePetition, "invalid petition response atomic");
collective.ExecuteDirectorChoice(collectiveBrief.Revision, collectiveEncounter.Id, "accept");
var acceptedGroup = collective.Snapshot().Associations!.Single();
Check(acceptedGroup.Petition == PetitionStatus.Accepted && collective.Snapshot().Rations == RationPolicy.Normal, "acceptance applies real ration policy");
Check(collective.Snapshot().Crew.All(p => p.Agency!.CaptainTrust == -7), "acceptance does not instantly restore trust");
Reject<InvalidOperationException>(() => collective.RespondToAssociation(formedGroup.Id, false), "cannot respond twice");
var collectiveClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(collective))!);
collective.AdvanceTo(14 * Day);
for (long t = 7 * Day + 12347; t < 14 * Day; t += 12347) collectiveClone.AdvanceTo(t);
collectiveClone.AdvanceTo(14 * Day);
Check(Canonical(collective) == Canonical(collectiveClone), "collective response partition and save invariant");
var fulfilledGroup = collective.Snapshot().Associations!.Single();
Check(fulfilledGroup.Petition == PetitionStatus.Fulfilled && fulfilledGroup.EndedSecond == 14 * Day, "petition fulfilled after actual recovery and association closes");
Check(fulfilledGroup.Supporters.Length == 0 && fulfilledGroup.Participants.Length == 2, "historical participants retained after support declines");
var groupArc = collective.GetNarrativeArcs().Single(a => a.Kind == NarrativeArcKind.CrewAssociation);
Check(groupArc.Status == NarrativeArcStatus.Completed && groupArc.RelatedArcIds.SequenceEqual(new[] { "life:founder", "life:parent" }), "association history linked to actual people");
Check(collective.GetNarrativeArcs().Single(a => a.Id == "life:founder").RelatedArcIds.Contains(groupArc.Id), "life history links back to group");
collective.SetRations(RationPolicy.Reduced);
collective.AdvanceTo(21 * Day);
Check(collective.Snapshot().Associations!.Length == 2 && collective.Snapshot().Associations![1].Id != formedGroup.Id, "renewed pressure starts separate episode");
var newGroup = collective.Snapshot().Associations![1];
var trustBeforeDecline = collective.Snapshot().Crew[0].Agency!.CaptainTrust;
collective.RespondToAssociation(newGroup.Id, false);
Check(collective.Snapshot().Crew[0].Agency!.CaptainTrust == trustBeforeDecline - 5, "declining affects signatories' trust");
Check(collective.Snapshot().Rations == RationPolicy.Reduced, "declining does not invent relief");
collective.AdvanceTo(30 * Day);
Check(collective.Snapshot().Associations!.Length == 2, "declined petition not repeatedly generated");
collective.SetRations(RationPolicy.Normal);
collective.AdvanceTo(37 * Day);
Check(collective.Snapshot().Associations![1].EndedSecond == 37 * Day && collective.Snapshot().Associations![1].Petition == PetitionStatus.Declined, "declined decision retained despite later recovery");
var failedCollective = Collective();
failedCollective.SetRations(RationPolicy.Reduced);
failedCollective.AdvanceTo(7 * Day);
var failedGroupId = failedCollective.Snapshot().Associations!.Single().Id;
failedCollective.RespondToAssociation(failedGroupId, true);
failedCollective.SetRations(RationPolicy.Reduced);
failedCollective.AdvanceTo(37 * Day);
Check(failedCollective.Snapshot().Associations!.Single().Petition == PetitionStatus.Unfulfilled, "broken relief commitment fails at deadline");
Check(failedCollective.Snapshot().Associations!.Single().EndedSecond == null, "unfulfilled petition remains organized under pressure");
var withdrawnCollective = Collective();
withdrawnCollective.SetRations(RationPolicy.Reduced);
withdrawnCollective.AdvanceTo(7 * Day);
withdrawnCollective.SetRations(RationPolicy.Normal);
withdrawnCollective.AdvanceTo(14 * Day);
Check(withdrawnCollective.Snapshot().Associations!.Single().Petition == PetitionStatus.Withdrawn, "independent recovery withdraws unanswered petition");
var laborCollective = Collective();
laborCollective.OrderMaintenance("founder", "parent");
laborCollective.AdvanceTo(5 * Day);
var laborGroup = laborCollective.Snapshot().Associations!.Single();
Check(laborGroup.Issue == CrewConcern.Overwork && laborGroup.Supporters.Length == 2, "shared exhaustion organizes labor petition");
laborCollective.RespondToAssociation(laborGroup.Id, true);
Check(laborCollective.Snapshot().Crew.All(p => p.Agency!.ProtectedRestDays == 7) && laborCollective.Snapshot().Maintenance!.LeadId == null, "collective response allocates actual leave");
laborCollective.AdvanceTo(13 * Day);
Check(laborCollective.Snapshot().Associations!.Single().Petition == PetitionStatus.Fulfilled, "collective rest produces measured recovery");
var isolatedGroup = laborCollective.Snapshot();
isolatedGroup.Associations![0].Founders[0] = "forged";
Check(laborCollective.Snapshot().Associations![0].Founders[0] == "founder", "association arrays defensively cloned");
Reject<InvalidDataException>(() => SimulationCore.Restore(isolatedGroup), "invalid historical supporter rejected");
var economyLeave = Colony();
economyLeave.OrderMaintenance("a", "b");
economyLeave.EnableCrewAgency();
economyLeave.EnableCollectiveAgency();
economyLeave.AdvanceTo(5 * Day);
var economyPetition = economyLeave.Snapshot().Associations!.Single();
economyLeave.RespondToAssociation(economyPetition.Id, true);
Check(economyLeave.EconomyForecast().AdultOperators == 2, "protected leave cannot become production labor");
// A younger resident can join an existing organization after reaching adulthood.
var growingGroup = SimulationCore.Create(new[] {
    new CrewMember("a", "A", "Engineer", -30 * Year),
    new CrewMember("b", "B", "Medic", -25 * Year),
    new CrewMember("c", "C", "Student", -18 * Year + 5 * Day)
}, new ConsumptionRates(1000, 2000), 100000000, 100000000, 0);
growingGroup.EnableLifeCycles();
growingGroup.OrderMaintenance(null);
growingGroup.EnableCrewAgency();
growingGroup.EnableCollectiveAgency();
growingGroup.SetRations(RationPolicy.Reduced);
growingGroup.AdvanceTo(7 * Day);
var originalAssociation = growingGroup.Snapshot().Associations!.Single();
Check(originalAssociation.Founders.SequenceEqual(new[] { "a", "b" }), "young resident does not share founding grievance prematurely");
growingGroup.RespondToAssociation(originalAssociation.Id, true);
growingGroup.SetRations(RationPolicy.Reduced);
growingGroup.AdvanceTo(12 * Day);
var expandedAssociation = growingGroup.Snapshot().Associations!.Single();
Check(expandedAssociation.Supporters.SequenceEqual(new[] { "a", "b", "c" }) &&
    expandedAssociation.Participants.Length == 3, "newly eligible resident joins existing association");
Check(expandedAssociation.Signatories!.SequenceEqual(new[] { "a", "b" }), "accepted commitment keeps original signatories");
Check(growingGroup.Snapshot().History.Any(h => h.Kind == HistoryKind.AssociationSupportChanged &&
    h.Subjects!.AssociationId == originalAssociation.Id), "membership evolution enters chronicle");
var forgedMembership = growingGroup.Snapshot();
forgedMembership.Associations![0] = forgedMembership.Associations[0] with { Supporters = new[] { "a", "b" } };
Reject<InvalidDataException>(() => SimulationCore.Restore(forgedMembership), "active support cannot omit actual supporters");
growingGroup.SetRations(RationPolicy.Normal);
growingGroup.AdvanceTo(19 * Day);
Check(growingGroup.Snapshot().Associations!.Single().Petition == PetitionStatus.Fulfilled &&
    growingGroup.Snapshot().Associations!.Single().Participants.Length == 3, "group retains next generation membership after resolution");
// Constitutional rights are binding, earned by adult referenda, and survive their sponsors.
var charter = Collective();
charter.EnableShipConstitution();
charter.SetRations(RationPolicy.Reduced);
charter.AdvanceTo(7 * Day);
var rationBallot = charter.Snapshot().Constitution!.Ballots!.Single();
Check(rationBallot.Amendment == CharterAmendment.RationSafeguard && rationBallot.Status == BallotStatus.Open, "organized ration concern sponsors constitutional ballot");
Check(!charter.Snapshot().Constitution!.RationSafeguard, "proposal is not law before vote");
var charterClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(charter))!);
charter.AdvanceTo(14 * Day);
for (long t = 7 * Day + 42173; t < 14 * Day; t += 42173) charterClone.AdvanceTo(t);
charterClone.AdvanceTo(14 * Day);
Check(Canonical(charter) == Canonical(charterClone), "referendum deterministic across save and time steps");
var ratified = charter.Snapshot();
Check(ratified.Constitution!.RationSafeguard && ratified.Constitution.Ballots!.Single().Status == BallotStatus.Ratified, "majority ratifies ration safeguard");
Check(ratified.Constitution.Ballots.Single().Votes!.Length == 2 && ratified.Constitution.Ballots.Single().Votes!.All(v => v.Support), "adult votes retain actual experience");
Check(ratified.Rations == RationPolicy.Normal, "ratification restores normal rations when food is sufficient");
var beforeProhibitedRations = Canonical(charter);
Reject<InvalidOperationException>(() => charter.SetRations(RationPolicy.Reduced), "captain cannot bypass ration law");
Check(Canonical(charter) == beforeProhibitedRations, "prohibited order atomic");
charter.AdvanceTo(21 * Day);
Check(charter.Snapshot().Associations!.Single().EndedSecond != null && charter.Snapshot().Constitution!.RationSafeguard, "right survives association closure");
var constitutionalArc = charter.GetNarrativeArcs().Single(a => a.Id == "charter:" + rationBallot.Id);
Check(constitutionalArc.Status == NarrativeArcStatus.Completed && constitutionalArc.RelatedArcIds.Contains("association:" + rationBallot.AssociationId), "amendment links exact sponsor");
Check(constitutionalArc.RelatedArcIds.Contains("life:founder") && constitutionalArc.RelatedArcIds.Contains("life:parent"), "constitutional history links voters");
var emergencyCharter = SimulationCore.Restore(charter.Snapshot() with { FoodUnits = 10000 * Day });
Check(emergencyCharter.NormalRationFoodRunway() < 30 * Day, "normal food runway recognizes emergency");
emergencyCharter.SetRations(RationPolicy.Reduced);
Check(emergencyCharter.Snapshot().Rations == RationPolicy.Reduced, "ration law permits genuine emergency");
var workCharter = Collective();
workCharter.EnableShipConstitution();
workCharter.OrderMaintenance("founder", "parent");
workCharter.AdvanceTo(12 * Day);
var workLaw = workCharter.Snapshot();
Check(workLaw.Constitution!.CompulsoryRest && workLaw.Maintenance!.LeadId == null && workLaw.Maintenance.AssistantId == null, "ratification releases preexisting exhausting orders");
Reject<InvalidOperationException>(() => workCharter.OrderMaintenance("founder"), "exhausted resident protected by charter");
var shiftsAtRatification = workLaw.Crew[0].MaintenanceShifts;
workCharter.AdvanceTo(13 * Day);
Check(workCharter.Snapshot().Crew[0].MaintenanceShifts == shiftsAtRatification && workCharter.Snapshot().Crew[0].LastActivity == CrewActivity.Rest, "enforcement creates real rest shift");
workCharter.OrderMaintenance("founder");
workCharter.AdvanceTo(14 * Day);
Check(workCharter.Snapshot().Maintenance!.LeadId == null, "standing order automatically released at fatigue threshold");
var minorityCharter = SimulationCore.Create(Enumerable.Range(0, 5).Select(i =>
    new CrewMember("v" + i, "Voter " + i, "Resident", -25 * Year, RationStressPerDay: i < 2 ? 2 : 0)),
    new ConsumptionRates(1000, 2000), 100000000, 100000000, 0);
minorityCharter.EnableLifeCycles();
minorityCharter.OrderMaintenance(null);
minorityCharter.EnableCrewAgency();
minorityCharter.EnableCollectiveAgency();
minorityCharter.EnableShipConstitution();
minorityCharter.SetRations(RationPolicy.Reduced);
minorityCharter.AdvanceTo(14 * Day);
// All voters experienced reduced rations, including those with zero morale sensitivity.
Check(minorityCharter.Snapshot().Constitution!.Ballots!.Single().Votes!.Length == 5, "all adult residents receive a vote");
var minorityWork = SimulationCore.Create(Enumerable.Range(0, 5).Select(i =>
    new CrewMember("v" + i, "Voter " + i, "Resident", -25 * Year)),
    new ConsumptionRates(1000, 2000), 100000000, 100000000, 0);
minorityWork.EnableLifeCycles();
minorityWork.OrderMaintenance("v0", "v1");
minorityWork.EnableCrewAgency();
minorityWork.EnableCollectiveAgency();
minorityWork.EnableShipConstitution();
minorityWork.AdvanceTo(12 * Day);
Check(!minorityWork.Snapshot().Constitution!.CompulsoryRest && minorityWork.Snapshot().Constitution!.Ballots!.Single().Status == BallotStatus.Rejected, "minority sponsorship cannot enact law");
minorityWork.AdvanceTo(41 * Day);
Check(minorityWork.Snapshot().Constitution!.Ballots!.Length == 1, "failed ballot cooldown");
minorityWork.AdvanceTo(42 * Day);
Check(minorityWork.Snapshot().Constitution!.Ballots!.Length == 2, "persistent issue may sponsor new referendum after cooldown");
var badCharter = charter.Snapshot();
badCharter.Constitution!.Ballots![0] = badCharter.Constitution.Ballots[0] with { Votes = new[] { new CivicVote("founder", true, 14) } };
Reject<InvalidDataException>(() => SimulationCore.Restore(badCharter), "missing eligible voter rejected");
Check(charter.Snapshot().Constitution!.Ballots![0].Votes!.Length == 2, "ballot arrays isolated");
Reject<InvalidDataException>(() => SimulationCore.Restore(charter.Snapshot() with {
    Constitution = charter.Snapshot().Constitution! with { CompulsoryRest = true }
}), "unratified right rejected");
// A law is an inherited institution, not an attribute of its founding voters.
charter.RegisterBirth("citizen", "Next generation", "parent", "founder");
charter.AdvanceTo(38 * Year);
var inheritedCharter = charter.Snapshot();
Check(inheritedCharter.Crew.Single(p => p.Id == "founder").LifeStage == LifeStage.Deceased, "founding voter can die");
Check(inheritedCharter.Crew.Single(p => p.Id == "citizen").LifeStage == LifeStage.Adult, "later generation reaches citizenship");
Check(inheritedCharter.Constitution!.RationSafeguard && inheritedCharter.Constitution.Ballots!.Single().Votes!.All(v => v.CrewId != "citizen"), "later generation inherits law without rewriting original vote");
var inheritedReload = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(charter))!);
Check(inheritedReload.GetNarrativeArcs().Single(a => a.Id == "charter:" + rationBallot.Id).Status == NarrativeArcStatus.Completed, "constitutional archive survives generations");
Reject<InvalidOperationException>(() => inheritedReload.SetRations(RationPolicy.Reduced), "inherited institution still binds captain");
// Discoveries survive practical loss of skills and equipment; research is not free.
SimulationCore ResearchColony(EconomyDesign? custom = null, long material = 1000000)
{
    var result = Colony(custom, material: material);
    result.AssignMaintenance("b");
    result.EnableResearch();
    result.BuildLaboratory();
    return result;
}
var research = ResearchColony();
Check(research.Snapshot().Research!.LaboratoryBuilt && research.Snapshot().Economy!.MaterialUnits == 950000 * Day, "laboratory costs real material");
Reject<InvalidOperationException>(() => research.StartResearch(Technology.AdvancedRecycling, "a"), "research prerequisite enforced");
Reject<InvalidOperationException>(() => research.StartResearch(Technology.PrecisionFabrication, "b"), "unqualified specialist rejected");
Reject<InvalidOperationException>(() => research.InstallTechnology(Technology.PrecisionFabrication), "cannot install undiscovered technology");
research.StartResearch(Technology.PrecisionFabrication, "a");
var researchFlow = research.EconomyForecast();
Check(researchFlow.AdultOperators == 2 && researchFlow.ResearchWatts == 200, "research reserves labor and surplus power");
Check(researchFlow.EssentialWatts + researchFlow.FoodWatts + researchFlow.RecyclerWatts + researchFlow.WorkshopWatts + researchFlow.ResearchWatts <= researchFlow.GenerationWatts, "research obeys power budget");
research.AdvanceTo(15 * Day + 123);
var halfway = research.Snapshot();
Check(halfway.Research!.Knowledge[0].ResearchSeconds == 15 * Day + 123, "exact research progress");
var researchClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(research))!);
research.AdvanceTo(30 * Day);
for (long t = halfway.Second + 17777; t < 30 * Day; t += 17777) researchClone.AdvanceTo(t);
researchClone.AdvanceTo(30 * Day);
Check(Canonical(research) == Canonical(researchClone), "research time partition and save invariant");
var discovered = research.Snapshot();
Check(discovered.Research!.Knowledge[0].DiscoveredSecond == 30 * Day && discovered.Research.ActiveProject == null, "discovery archived and researcher released");
Check(discovered.Economy!.ConstructionUsedUnits == 65000m * Day, "prototype material retained in ship mass");
Check(discovered.Economy.MaterialUnits + discovered.Economy.ConstructionUsedUnits + discovered.Economy.PartsProducedUnits == 1000000m * Day, "research construction and manufacturing conserve material");
var beforeUpgrade = research.EconomyForecast().PartsProduction;
research.InstallTechnology(Technology.PrecisionFabrication);
Check(research.EconomyForecast().PartsProduction == beforeUpgrade * 5 / 4, "precision fabrication improves actual workshop throughput");
research.StartResearch(Technology.AdvancedRecycling, "a");
research.AdvanceTo(90 * Day);
Check(research.Snapshot().Research!.Knowledge[1].DiscoveredSecond == 90 * Day, "prerequisite unlocks advanced recycling");
var beforeRecovery = research.EconomyForecast().WaterRecovery;
research.InstallTechnology(Technology.AdvancedRecycling);
Check(research.EconomyForecast().WaterRecovery > beforeRecovery, "installed recycling reduces water loss");
var techSnapshot = research.Snapshot();
Check(techSnapshot.Economy!.ConstructionUsedUnits == 160000m * Day, "installation and prototypes retain material");
var unskilled = SimulationCore.Restore(techSnapshot with { Crew = techSnapshot.Crew.Select(p => p with { EngineeringSkill = 10 }).ToArray(),
    LifeCycles = techSnapshot.LifeCycles! with { ChiefEngineerId = null } });
Check(!SimulationCore.TechnologyOperational(unskilled.Snapshot(), Technology.PrecisionFabrication) &&
    unskilled.Snapshot().Research!.Knowledge[0].DiscoveredSecond != null, "knowledge survives loss of expertise");
Check(unskilled.EconomyForecast().PartsProduction < research.EconomyForecast().PartsProduction, "lost expertise suspends production benefit");
var degradedTech = SimulationCore.Restore(techSnapshot with { Maintenance = techSnapshot.Maintenance! with { ConditionBasisPoints = 5999 } });
Check(!SimulationCore.TechnologyOperational(degradedTech.Snapshot(), Technology.AdvancedRecycling), "degraded plant suspends technology benefit");
var lowPowerResearch = ResearchColony(design with { GenerationWatts = 2800 });
lowPowerResearch.StartResearch(Technology.PrecisionFabrication, "a");
lowPowerResearch.AdvanceTo(Day);
Check(lowPowerResearch.Snapshot().Research!.Knowledge[0].ResearchSeconds == 0, "no surplus power no research");
lowPowerResearch.BuildInfrastructure(Infrastructure.SolarArray);
lowPowerResearch.AdvanceTo(2 * Day);
Check(lowPowerResearch.Snapshot().Research!.Knowledge[0].ResearchSeconds == Day, "power expansion resumes research");
lowPowerResearch.PauseResearch();
lowPowerResearch.AdvanceTo(3 * Day);
Check(lowPowerResearch.Snapshot().Research!.Knowledge[0].ResearchSeconds == Day, "paused progress retained");
var scarceResearch = ResearchColony(material: 50500);
scarceResearch.StartResearch(Technology.PrecisionFabrication, "a");
var scarceClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(scarceResearch))!);
scarceResearch.AdvanceTo(2 * Day);
for (long t = 12347; t < 2 * Day; t += 12347) scarceClone.AdvanceTo(t);
scarceClone.AdvanceTo(2 * Day);
Check(Canonical(scarceResearch) == Canonical(scarceClone), "competing material allocation partition invariant");
Check(scarceResearch.Snapshot().Research!.Knowledge[0].ResearchSeconds == Day &&
    scarceResearch.Snapshot().Economy!.MaterialUnits == 0, "finite material exhausts research without phantom production");
var isolatedKnowledge = research.Snapshot();
isolatedKnowledge.Research!.Knowledge[0] = isolatedKnowledge.Research.Knowledge[0] with { ResearchSeconds = -1 };
Check(research.Snapshot().Research!.Knowledge[0].ResearchSeconds > 0, "knowledge arrays isolated");
Reject<InvalidDataException>(() => SimulationCore.Restore(isolatedKnowledge), "invalid research record rejected");
var knowledgeArc = research.GetNarrativeArcs().Single(a => a.Id == "technology:PrecisionFabrication");
Check(knowledgeArc.Status == NarrativeArcStatus.Completed && knowledgeArc.RelatedArcIds.Contains("life:a"), "technology archive links actual researcher assignment");
Check(knowledgeArc.Milestones.Any(m => m.Text.Contains("TechnologyDiscovered")) &&
    knowledgeArc.Milestones.Any(m => m.Text.Contains("TechnologyInstalled")), "discovery and installation separately recorded");
Check(unskilled.GetDirectorBrief().Encounters.Any(e => e.Id == "technology:PrecisionFabrication" &&
    e.RelatedArcIds!.Contains(e.Id)), "lost capability creates grounded Director encounter");
var agingResearch = SimulationCore.Create(new[] {
    new CrewMember("expert", "Expert", "Engineer", -65 * Year + 35 * Day, EngineeringSkill: 90),
    new CrewMember("operator", "Operator", "Technician", -25 * Year, EngineeringSkill: 10),
    new CrewMember("grower", "Grower", "Scientist", -25 * Year, EngineeringSkill: 10),
    new CrewMember("medic", "Medic", "Medic", -25 * Year, EngineeringSkill: 10)
}, new ConsumptionRates(1000, 2000), 10000, 5000000, 0);
agingResearch.EnableLifeCycles();
agingResearch.AssignMaintenance("operator");
agingResearch.EnableEconomy(design, 30000000, 1000000, 1000);
agingResearch.EnableResearch();
agingResearch.BuildLaboratory();
agingResearch.StartResearch(Technology.PrecisionFabrication, "expert");
agingResearch.AdvanceTo(30 * Day);
agingResearch.InstallTechnology(Technology.PrecisionFabrication);
Check(SimulationCore.TechnologyOperational(agingResearch.Snapshot(), Technology.PrecisionFabrication), "specialist maintains capability before retirement");
agingResearch.AdvanceTo(35 * Day);
var retiredResearch = agingResearch.Snapshot();
Check(retiredResearch.Crew.Single(p => p.Id == "expert").LifeStage == LifeStage.Retired &&
    retiredResearch.Maintenance!.ConditionBasisPoints >= SimulationCore.DegradedThreshold, "specialist retires with functioning infrastructure");
Check(!SimulationCore.TechnologyOperational(retiredResearch, Technology.PrecisionFabrication) &&
    retiredResearch.Research!.Knowledge[0].DiscoveredSecond == 30 * Day, "real demographic transition suspends capability but preserves knowledge");
var recoveredTech = SimulationCore.Restore(retiredResearch with { Crew = retiredResearch.Crew.Select(p =>
    p.Id == "operator" ? p with { EngineeringSkill = 60 } : p).ToArray() });
Check(SimulationCore.TechnologyOperational(recoveredTech.Snapshot(), Technology.PrecisionFabrication), "replacement expertise restores capability without rediscovery");
Check(recoveredTech.GetNarrativeArcs().Single(a => a.Id == "technology:PrecisionFabrication").Milestones.Length == 3, "technology history preserved across retirement and recovery");
// Independent station technology and funded knowledge exchange.
SimulationCore ResearchPorts()
{
    var result = Colony();
    result.EnableResearch();
    var stocks = earth.Stock with { Food = 1000000, Water = 10000000, Parts = 100000 };
    result.EnableCampaign("earth", 1000000, 20000000, 30000000, 150000000, 3000,
        new[] { earth with { Stock = stocks }, mars with { Stock = stocks } });
    var capacity = new CargoStock(100000000, 100000000, 300000000, 100000000, 100000000, 10000000);
    var targets = new CargoStock(100000, 2000000, 1000000, 1000000, 1000000, 10000);
    var output = new CargoStock(10000, 20000, 0, 0, 0, 1000);
    foreach (var id in new[] { "earth", "mars" })
        result.EnableSettlementIndustry(id, 10, output, new CargoStock(0, 0, 0, 0, 0, 0), capacity, targets);
    result.EnableSettlementResearch("earth", 1, 2000);
    result.EnableSettlementResearch("mars", 2, 1000);
    return result;
}
var sciencePorts = ResearchPorts();
Reject<InvalidOperationException>(() => sciencePorts.LicenseTechnology(Technology.PrecisionFabrication, true), "cannot license unknown research");
sciencePorts.AdvanceTo(Day);
Check(sciencePorts.Snapshot().Campaign!.Settlements[0].Stock.Material == earth.Stock.Material - 2000, "station research consumes actual material");
var scienceClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(sciencePorts))!);
sciencePorts.AdvanceTo(30 * Day + 123);
for (long t = Day + 56789; t < 30 * Day + 123; t += 56789) scienceClone.AdvanceTo(t);
scienceClone.AdvanceTo(30 * Day + 123);
Check(Canonical(sciencePorts) == Canonical(scienceClone), "independent research partition and reload invariant");
var scienceStart = sciencePorts.Snapshot();
Check(scienceStart.Campaign!.Settlements[0].Research!.Knowledge[0].KnownSecond == 30 * Day &&
    scienceStart.Campaign.Settlements[1].Research!.Knowledge[0].KnownSecond == null, "civilizations progress at different rates");
Check(scienceStart.Campaign.Settlements[0].Research!.Knowledge[0].InstalledSecond == null, "discovery separate from installation");
Check(sciencePorts.TechnologyLicenseOffers().Single().Credits == 15000, "known technology creates local funded offer");
sciencePorts.LicenseTechnology(Technology.PrecisionFabrication, true);
var licensedShip = sciencePorts.Snapshot();
Check(licensedShip.Campaign!.Credits == scienceStart.Campaign.Credits - 15000 &&
    licensedShip.Campaign.Settlements[0].Credits == scienceStart.Campaign.Settlements[0].Credits + 15000, "license conserves both treasuries");
Check(licensedShip.Research!.Knowledge[0].LicensedFrom == "earth" &&
    licensedShip.Research.Knowledge[0].ResearchSeconds == 0 &&
    licensedShip.Research.Knowledge[0].InstalledSecond == null, "licensed knowledge does not fabricate research or equipment");
Reject<InvalidOperationException>(() => sciencePorts.LicenseTechnology(Technology.PrecisionFabrication, true), "duplicate license rejected");
sciencePorts.InstallTechnology(Technology.PrecisionFabrication);
Check(SimulationCore.TechnologyOperational(sciencePorts.Snapshot(), Technology.PrecisionFabrication), "licensed blueprint still requires real installation");
var scienceLeg = transfer with { WetMassGrams = (long)Math.Ceiling(SimulationCore.CampaignWetMass(sciencePorts.Snapshot())) };
sciencePorts.ScheduleVoyage("mars", 0, Day, 0, 0, scienceLeg);
Check(sciencePorts.TechnologyLicenseOffers().Length == 0, "no remote licenses while in transit");
sciencePorts.AdvanceTo(31 * Day + 123);
sciencePorts.DockAtArrival();
var priorSale = sciencePorts.Snapshot();
sciencePorts.LicenseTechnology(Technology.PrecisionFabrication, false);
var soldKnowledge = sciencePorts.Snapshot();
Check(soldKnowledge.Campaign!.Credits == priorSale.Campaign!.Credits + 10000 &&
    soldKnowledge.Campaign.Settlements[1].Credits == priorSale.Campaign.Settlements[1].Credits - 10000, "station funds purchased knowledge");
Check(soldKnowledge.Campaign.Settlements[1].Research!.Knowledge[0].Licensed &&
    soldKnowledge.Campaign.Settlements[1].Research!.Knowledge[0].ResearchDays == 31 &&
    soldKnowledge.Campaign.Settlements[1].Research!.Knowledge[0].InstalledSecond == null, "station retains actual partial research on licensing");
Reject<InvalidOperationException>(() => sciencePorts.LicenseTechnology(Technology.PrecisionFabrication, false), "cannot resell already known blueprint");
sciencePorts.AdvanceTo(32 * Day);
Check(SimulationCore.StationTechnologyOperational(sciencePorts.Snapshot().Campaign!.Settlements[1], Technology.PrecisionFabrication), "licensed station pays for installation");
Check(sciencePorts.Snapshot().Campaign!.Settlements[1].Stock.Material == soldKnowledge.Campaign.Settlements[1].Stock.Material - 100000, "station installation costs finite material");
Check(Canonical(sciencePorts) == Canonical(SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(sciencePorts))!)), "license provenance survives save");
var fakeLicense = sciencePorts.Snapshot();
Reject<InvalidDataException>(() => SimulationCore.Restore(fakeLicense with { Campaign = fakeLicense.Campaign! with { Licenses = Array.Empty<TechnologyLicense>() } }), "unproven licensed knowledge rejected");
fakeLicense.Campaign!.Settlements[0].Research!.Knowledge[0] = new StationTechnology(Technology.PrecisionFabrication);
Check(sciencePorts.Snapshot().Campaign!.Settlements[0].Research!.Knowledge[0].KnownSecond != null, "station research snapshot isolated");
var autonomousScience = ResearchPorts();
autonomousScience.AdvanceTo(92 * Day);
var earlyScience = autonomousScience.Snapshot();
Check(SimulationCore.StationTechnologyOperational(earlyScience.Campaign!.Settlements[0], Technology.AdvancedRecycling) &&
    !SimulationCore.StationTechnologyOperational(earlyScience.Campaign.Settlements[1], Technology.AdvancedRecycling), "independent technological divergence");
var waterBeforeScience = earlyScience.Campaign.Settlements[0].Stock.Water;
var partsBeforeScience = earlyScience.Campaign.Settlements[0].Stock.Parts;
autonomousScience.AdvanceTo(93 * Day);
Check(autonomousScience.Snapshot().Campaign!.Settlements[0].Stock.Water == waterBeforeScience + 600, "advanced station recycling saves actual water");
Check(autonomousScience.Snapshot().Campaign!.Settlements[0].Stock.Parts == partsBeforeScience + 1250, "station fabrication improves actual output");
autonomousScience.AdvanceTo(730 * Day);
Check(autonomousScience.Snapshot().Campaign!.Settlements.All(p => p.Research!.Knowledge.All(k => k.InstalledSecond != null)), "two years independent research and deployment");
var stressedScience = LivingMarkets();
stressedScience.EnableSettlementResearch("mars", 1, 1000);
stressedScience.AdvanceTo(10 * Day);
Check(stressedScience.Snapshot().Campaign!.Settlements[1].Research!.Knowledge[0].ResearchDays == 0, "essential shortage suspends station research");
var exchangeDirector = ResearchPorts();
exchangeDirector.AdvanceTo(30 * Day);
var exchangeBrief = exchangeDirector.GetDirectorBrief();
var buyLicenseEncounter = exchangeBrief.Encounters.Single(e => e.Id == "license:earth:PrecisionFabrication:buy");
Check(buyLicenseEncounter.Choices.Single().Kind == DirectorActionKind.BuyTechnologyLicense &&
    buyLicenseEncounter.Choices.Single().Preview!.Contains("1000000 -> 985000"), "Director previews actual license price");
exchangeDirector.ExecuteDirectorChoice(exchangeBrief.Revision, buyLicenseEncounter.Id, "license");
Check(exchangeDirector.Snapshot().Research!.Knowledge[0].LicensedFrom == "earth", "Director authorizes actual local license");
Reject<InvalidOperationException>(() => exchangeDirector.ExecuteDirectorChoice(exchangeBrief.Revision, buyLicenseEncounter.Id, "license"), "license choice cannot replay");
var scienceArcs = sciencePorts.GetNarrativeArcs();
var shipKnowledgeArc = scienceArcs.Single(a => a.Id == "technology:PrecisionFabrication");
Check(shipKnowledgeArc.RelatedArcIds.Contains("station-tech:earth:PrecisionFabrication") &&
    shipKnowledgeArc.RelatedArcIds.Contains("station-tech:mars:PrecisionFabrication"), "knowledge exchange links exact civilizations");
Check(scienceArcs.Single(a => a.Id == "station-tech:earth:PrecisionFabrication").Milestones.Any(m => m.Text.Contains("SettlementTechnologyDiscovered")) &&
    !scienceArcs.Single(a => a.Id == "station-tech:mars:PrecisionFabrication").Milestones.Any(m => m.Text.Contains("SettlementTechnologyDiscovered")), "licensed knowledge is not a fabricated local discovery");
Check(scienceArcs.All(a => a.RelatedArcIds.All(id => scienceArcs.Any(b => b.Id == id))), "technology archive references resolve");
var embargoScience = ResearchPorts();
embargoScience.EnableSettlementGovernance("earth", CivicCharter.CooperativeCouncil);
embargoScience.AdvanceTo(30 * Day);
var hostileScience = embargoScience.Snapshot();
hostileScience.Campaign!.Settlements[0] = hostileScience.Campaign.Settlements[0] with {
    Governance = hostileScience.Campaign.Settlements[0].Governance! with { ShipReputation = -20 } };
var rejectedScience = SimulationCore.Restore(hostileScience);
Check(rejectedScience.TechnologyLicenseOffers().Length == 0, "political distrust blocks local technology offers");
Reject<InvalidOperationException>(() => rejectedScience.LicenseTechnology(Technology.PrecisionFabrication, true), "political licensing restriction enforced");
// Autonomous freight is funded, physically transported and exact-clock deterministic.
SimulationCore FreightMarkets(bool fullDestination = false)
{
    var baseMarket = LivingMarkets().Snapshot();
    var ports = baseMarket.Campaign!.Settlements.ToArray();
    ports[0] = ports[0] with { Stock = ports[0].Stock with { Material = 12000000, Parts = 1000000 },
        Industry = ports[0].Industry! with { ProductionPerDay = new CargoStock(10000, 20000, 0, 0, 0, 0) } };
    ports[1] = ports[1] with { Industry = ports[1].Industry! with {
        ProductionPerDay = new CargoStock(10000, 20000, 0, 0, 0, 0) } };
    var result = SimulationCore.Restore(baseMarket with { Campaign = baseMarket.Campaign with { Settlements = ports } });
    result.EnableFreight();
    return result;
}
var freightMarket = FreightMarkets();
var beforeFreight = freightMarket.Snapshot();
freightMarket.AdvanceTo(Day);
var bookedFreight = freightMarket.Snapshot();
var freighter = bookedFreight.Campaign!.Freight!.Single();
var shipment = freighter.Trip!;
Check(freighter.OwnerPort == "earth" && freighter.Stage == FreightStage.Waiting && shipment.Destination == "mars", "station builds and books independent freight");
Check(bookedFreight.Campaign.Settlements[0].Stock.Material == beforeFreight.Campaign!.Settlements[0].Stock.Material - SimulationCore.FreightBuildMaterialGrams &&
    bookedFreight.Campaign.Settlements[0].Stock.Parts == beforeFreight.Campaign.Settlements[0].Stock.Parts - SimulationCore.FreightBuildPartsGrams, "construction consumes real material and parts");
Check(shipment.Cargo == Cargo.Water && freighter.CargoGrams == 1999000, "deficit sizes actual cargo");
Check(bookedFreight.Campaign.Settlements[0].Stock.Water + freighter.CargoGrams == beforeFreight.Campaign.Settlements[0].Stock.Water &&
    bookedFreight.Campaign.Settlements[1].Stock.Water == beforeFreight.Campaign.Settlements[1].Stock.Water, "loaded cargo not yet credited at destination");
Check(bookedFreight.Campaign.Settlements[0].Stock.Propellant + freighter.FuelGrams == beforeFreight.Campaign.Settlements[0].Stock.Propellant, "loaded fuel debited at source");
Check(bookedFreight.Campaign.Settlements.Sum(p => p.Credits) == beforeFreight.Campaign.Settlements.Sum(p => p.Credits) &&
    bookedFreight.Campaign.Credits == beforeFreight.Campaign.Credits, "freight purchase conserves station and player credits");
Check(!freightMarket.DeliveryOffers().Any(o => o.PortId == "mars" && o.Cargo == Cargo.Water), "inbound freight suppresses duplicate new requests");
freightMarket.AdvanceTo(shipment.DepartureSecond - 1);
Check(freightMarket.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Waiting, "wait for real launch window");
freightMarket.AdvanceTo(shipment.DepartureSecond);
Check(freightMarket.Snapshot().Campaign!.Freight!.Single().FuelGrams == shipment.ArrivalFuelGrams &&
    freightMarket.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.InFlight, "exact departure burns reserved fuel");
var freightClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(freightMarket))!);
freightMarket.AdvanceTo(shipment.ArrivalSecond - 1);
for (long t = shipment.DepartureSecond + 27 * Day + 139; t < shipment.ArrivalSecond - 1; t += 27 * Day + 139) freightClone.AdvanceTo(t);
freightClone.AdvanceTo(shipment.ArrivalSecond - 1);
Check(Canonical(freightMarket) == Canonical(freightClone), "in-flight freight partition and reload invariant");
Check(freightMarket.Snapshot().Campaign!.Settlements[1].Stock.Water == 1000, "no teleportation before arrival");
freightMarket.AdvanceTo(shipment.ArrivalSecond);
var arrivedFreight = freightMarket.Snapshot();
Check(arrivedFreight.Campaign!.Freight!.Single().Stage == FreightStage.Docked &&
    arrivedFreight.Campaign.Freight.Single().CompletedTrips == 1 &&
    arrivedFreight.Campaign.Freight.Single().FuelGrams == 0, "arrival burn and docking exact");
Check(arrivedFreight.Campaign.Settlements[1].Stock.Water == 2000000, "physical shipment relieves deficit");
Check(arrivedFreight.History.Count(h => h.Kind == HistoryKind.FreightDelivered) == 1 &&
    arrivedFreight.History.Single(h => h.Kind == HistoryKind.FreightArrived).Second == shipment.ArrivalSecond, "delivery and arrival recorded once");
var protectedContractMarket = FreightMarkets();
protectedContractMarket.AcceptDelivery("mars", Cargo.Water);
protectedContractMarket.AdvanceTo(Day);
Check(protectedContractMarket.Snapshot().Campaign!.Freight!.All(v => v.Trip?.Cargo != Cargo.Water), "existing player contract not taken by freighter");
var blockedUnloading = freightClone.Snapshot();
blockedUnloading.Campaign!.Settlements[1] = blockedUnloading.Campaign.Settlements[1] with {
    Stock = blockedUnloading.Campaign.Settlements[1].Stock with { Water = blockedUnloading.Campaign.Settlements[1].Industry!.Capacity.Water } };
var waitingUnload = SimulationCore.Restore(blockedUnloading);
waitingUnload.AdvanceTo(shipment.ArrivalSecond);
Check(waitingUnload.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Unloading &&
    waitingUnload.Snapshot().Campaign!.Freight!.Single().CargoGrams == shipment.InitialGrams, "full warehouse retains cargo onboard");
var roomMade = waitingUnload.Snapshot();
roomMade.Campaign!.Settlements[1] = roomMade.Campaign.Settlements[1] with {
    Stock = roomMade.Campaign.Settlements[1].Stock with { Water = roomMade.Campaign.Settlements[1].Industry!.Capacity.Water - shipment.InitialGrams } };
var resumedUnload = SimulationCore.Restore(roomMade);
resumedUnload.AdvanceTo((shipment.ArrivalSecond / Day + 1) * Day);
Check(resumedUnload.Snapshot().Campaign!.Freight!.Single().CompletedTrips == 1 &&
    resumedUnload.Snapshot().Campaign.Freight.Single().CargoGrams == 0, "unloading resumes when storage becomes available");
var invalidFreight = freightClone.Snapshot();
invalidFreight.Campaign!.Freight![0] = invalidFreight.Campaign.Freight[0] with { FuelGrams = 0 };
Reject<InvalidDataException>(() => SimulationCore.Restore(invalidFreight), "corrupt in-flight fuel rejected");
Check(freightClone.Snapshot().Campaign!.Freight![0].FuelGrams == shipment.ArrivalFuelGrams, "freight snapshot isolated");
var freightBrief = freightClone.GetDirectorBrief();
Check(freightBrief.Encounters.Single(e => e.Id == "fleet:freight-earth").RelatedArcIds!.Contains("fleet:freight-earth"), "live traffic links exact vessel archive");
var freightArchive = freightMarket.GetNarrativeArcs().Single(a => a.Id == "fleet:freight-earth");
Check(freightArchive.Milestones.Length == 5 && freightArchive.Milestones.Last().Text.Contains("FreightDelivered"), "vessel history retains construction and complete trip");
var embargoFreight = FreightMarkets();
embargoFreight.EnableSettlementGovernance("earth", CivicCharter.CooperativeCouncil);
embargoFreight.EnableSettlementGovernance("mars", CivicCharter.IndustrialDirectorate);
var strainedFreight = embargoFreight.Snapshot();
strainedFreight.Campaign!.Relations![0] = strainedFreight.Campaign.Relations[0] with { Standing = -25 };
var embargoedFleet = SimulationCore.Restore(strainedFreight);
embargoedFleet.AdvanceTo(Day);
Check(embargoedFleet.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Docked, "strained diplomacy blocks new freight booking");
var fuelStarved = FreightMarkets().Snapshot();
fuelStarved.Campaign!.Settlements[0] = fuelStarved.Campaign.Settlements[0] with {
    Stock = fuelStarved.Campaign.Settlements[0].Stock with { Propellant = 0 } };
var noFuelFleet = SimulationCore.Restore(fuelStarved);
noFuelFleet.AdvanceTo(Day);
Check(noFuelFleet.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Docked, "freight cannot launch without finite fuel");
var brokeBuyer = FreightMarkets().Snapshot();
brokeBuyer.Campaign!.Settlements[1] = brokeBuyer.Campaign.Settlements[1] with { Credits = 0 };
var unfundedFleet = SimulationCore.Restore(brokeBuyer);
unfundedFleet.AdvanceTo(Day);
Check(unfundedFleet.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Docked, "unfunded buyer cannot commission shipment");
var forgedFreightHistory = freightMarket.Snapshot();
int freightEventIndex = Array.FindIndex(forgedFreightHistory.History, e => e.Kind == HistoryKind.FreightDelivered);
forgedFreightHistory.History[freightEventIndex] = forgedFreightHistory.History[freightEventIndex] with {
    Subjects = new HistorySubjects(FreightId: "fake-vessel") };
Reject<InvalidDataException>(() => SimulationCore.Restore(forgedFreightHistory), "unknown vessel history identity rejected");
// Commercial carriers use their own capital and recognize revenue only on delivery.
SimulationCore CompanyMarkets(long capital = 100000, bool profitable = true)
{
    var s = FreightMarkets().Snapshot();
    var p = s.Campaign!.Settlements[1];
    s.Campaign.Settlements[0] = s.Campaign.Settlements[0] with { Stock = s.Campaign.Settlements[0].Stock with { Parts = 1100000 } };
    s.Campaign.Settlements[1] = p with { Industry = p.Industry! with {
        BasePrices = p.Industry.BasePrices with { Water = profitable ? 10 : 1 } } };
    if (!profitable)
    {
        var source = s.Campaign.Settlements[0];
        s.Campaign.Settlements[0] = source with { Industry = source.Industry! with {
            BasePrices = source.Industry.BasePrices with { Propellant = 100 } } };
    }
    var result = SimulationCore.Restore(s);
    result.EnableEnterprises(capital);
    return result;
}
decimal AllMoney(WorldState s) => s.Campaign!.Credits +
    s.Campaign.Settlements.Sum(p => (decimal)p.Credits) +
    (s.Campaign.Enterprises ?? Array.Empty<FreightEnterprise>()).Sum(f => (decimal)f.Credits) +
    (s.Campaign.Contracts ?? Array.Empty<DeliveryContract>()).Where(c => c.Status == ContractStatus.Accepted).Sum(c => (decimal)c.RewardCredits) +
    (s.Campaign.Enterprises == null ? 0 : (s.Campaign.Freight ?? Array.Empty<FreightVessel>()).Where(v => v.Trip != null).Sum(v => (decimal)v.Trip!.PaidCredits));
var companyMarket = CompanyMarkets();
var companyStart = companyMarket.Snapshot();
Check(companyStart.Campaign!.Enterprises!.Length == 2 && companyStart.Campaign.Settlements.All(p => p.Credits == 900000), "founding capital debited from public treasuries");
var totalMoney = AllMoney(companyStart);
companyMarket.AdvanceTo(Day);
var commercialBooking = companyMarket.Snapshot();
var commercialVessel = commercialBooking.Campaign!.Freight!.Single();
var commercialTrip = commercialVessel.Trip!;
var earthFirm = commercialBooking.Campaign.Enterprises!.Single(f => f.HomePort == "earth");
Check(earthFirm.Construction > 0 && earthFirm.Procurement == commercialTrip.CompanyCost && earthFirm.Revenue == 0, "company pays real construction and procurement before revenue");
Check(earthFirm.Credits == earthFirm.CapitalCredits - earthFirm.Construction - earthFirm.Procurement, "company balance reconciles");
Check(commercialTrip.PaidCredits > commercialTrip.CompanyCost && commercialBooking.Campaign.Settlements[1].Credits == 900000 - commercialTrip.PaidCredits, "profitable buyer-funded escrow");
Check(AllMoney(commercialBooking) == totalMoney, "all treasuries and in-transit escrow conserve credits");
companyMarket.AdvanceTo(commercialTrip.DepartureSecond);
var commercialClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(companyMarket))!);
companyMarket.AdvanceTo(commercialTrip.ArrivalSecond);
for (long t = commercialTrip.DepartureSecond + 19 * Day + 17; t < commercialTrip.ArrivalSecond; t += 19 * Day + 17)
    commercialClone.AdvanceTo(t);
commercialClone.AdvanceTo(commercialTrip.ArrivalSecond);
Check(Canonical(companyMarket) == Canonical(commercialClone), "commercial dispatch partition and save invariant");
var commercialArrival = companyMarket.Snapshot();
var earnedFirm = commercialArrival.Campaign!.Enterprises!.Single(f => f.HomePort == "earth");
Check(earnedFirm.Revenue == commercialTrip.PaidCredits && earnedFirm.Credits == earthFirm.Credits + commercialTrip.PaidCredits, "escrow released only after complete unloading");
Check(AllMoney(commercialArrival) == totalMoney, "arrival releases escrow without creating credits");
companyMarket.AdvanceTo((commercialTrip.ArrivalSecond / Day + 1) * Day);
Check(companyMarket.Snapshot().Campaign!.Freight!.Count(v => v.OwnerPort == "earth") == 2, "retained profit and available capital finance second hull");
Check(AllMoney(companyMarket.Snapshot()) == totalMoney, "fleet expansion conserves credits");
var lossMarket = CompanyMarkets(profitable: false);
lossMarket.AdvanceTo(Day);
Check(lossMarket.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Docked, "negative margin rejected");
long exactConstruction = (long)earthFirm.Construction;
var distressedCompany = CompanyMarkets(exactConstruction);
distressedCompany.AdvanceTo(Day);
Check(distressedCompany.Snapshot().Campaign!.Enterprises!.Single(f => f.HomePort == "earth").Credits == 0 &&
    distressedCompany.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Docked, "construction can exhaust working capital");
distressedCompany.AdvanceTo(30 * Day);
var liquidation = distressedCompany.Snapshot();
Check(liquidation.Campaign!.Freight!.Single().Stage == FreightStage.Retired &&
    liquidation.Campaign.Enterprises!.Single(f => f.HomePort == "earth").LiquidationProceeds > 0, "unfunded berth obligation triggers funded liquidation");
Check(AllMoney(liquidation) == totalMoney, "liquidation conserves credits");
Check(liquidation.Campaign.Settlements[0].Stock.Material == 9500000 && liquidation.Campaign.Settlements[0].Stock.Parts == 850000, "salvage restores only part of original build stock");
Check(distressedCompany.GetNarrativeArcs().Single(a => a.Id == "fleet:freight-earth").Status == NarrativeArcStatus.Completed, "liquidated hull retains completed history");
var corruptFirm = commercialArrival with { Campaign = commercialArrival.Campaign! with {
    Enterprises = commercialArrival.Campaign.Enterprises!.Select(f => f with { Credits = f.Credits + 1 }).ToArray() } };
Reject<InvalidDataException>(() => SimulationCore.Restore(corruptFirm), "unreconciled company balance rejected");
var mothballMarket = CompanyMarkets(exactConstruction);
mothballMarket.AdvanceTo(29 * Day);
var packedSalvage = mothballMarket.Snapshot();
var host = packedSalvage.Campaign!.Settlements[0];
packedSalvage.Campaign.Settlements[0] = host with { Stock = host.Stock with { Material = host.Industry!.Capacity.Material } };
var mothballedCompany = SimulationCore.Restore(packedSalvage);
mothballedCompany.AdvanceTo(30 * Day);
Check(mothballedCompany.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Mothballed, "unfunded berth with no salvage storage mothballs vessel");
Check(AllMoney(mothballedCompany.Snapshot()) == totalMoney, "mothballing creates no funds");
var reopenedSalvage = mothballedCompany.Snapshot();
host = reopenedSalvage.Campaign!.Settlements[0];
reopenedSalvage.Campaign.Settlements[0] = host with { Stock = host.Stock with { Material = host.Industry!.Capacity.Material - SimulationCore.FreightBuildMaterialGrams } };
var salvageRetry = SimulationCore.Restore(reopenedSalvage);
salvageRetry.AdvanceTo(60 * Day);
Check(salvageRetry.Snapshot().Campaign!.Freight!.Single().Stage == FreightStage.Retired, "mothballed hull retries funded liquidation");
var congestedCompanyState = commercialBooking;
var congestedPorts = congestedCompanyState.Campaign!.Settlements.ToArray();
congestedPorts[1] = congestedPorts[1] with { Stock = congestedPorts[1].Stock with {
    Water = congestedPorts[1].Industry!.Capacity.Water } };
var congestedCompany = SimulationCore.Restore(congestedCompanyState with {
    Campaign = congestedCompanyState.Campaign with { Settlements = congestedPorts } });
congestedCompany.AdvanceTo(commercialTrip.ArrivalSecond);
var heldPayment = congestedCompany.Snapshot();
Check(heldPayment.Campaign!.Freight!.Single(v => v.Id == commercialVessel.Id).Stage == FreightStage.Unloading &&
    heldPayment.Campaign.Enterprises!.Single(f => f.HomePort == "earth").Revenue == 0, "blocked unloading does not release company escrow");
Check(AllMoney(heldPayment) == totalMoney, "unloading escrow remains in conserved money total");
heldPayment.Campaign.Settlements[1] = heldPayment.Campaign.Settlements[1] with {
    Stock = heldPayment.Campaign.Settlements[1].Stock with {
        Water = heldPayment.Campaign.Settlements[1].Industry!.Capacity.Water - commercialTrip.InitialGrams } };
var paidAfterStorage = SimulationCore.Restore(heldPayment);
paidAfterStorage.AdvanceTo((commercialTrip.ArrivalSecond / Day + 1) * Day);
Check(paidAfterStorage.Snapshot().Campaign!.Enterprises!.Single(f => f.HomePort == "earth").Revenue == commercialTrip.PaidCredits &&
    AllMoney(paidAfterStorage.Snapshot()) == totalMoney, "unloading retries settle company escrow exactly once");
var companyArc = distressedCompany.GetNarrativeArcs().Single(a => a.Id == "enterprise:earth");
Check(companyArc.RelatedArcIds.Contains("fleet:freight-earth") && companyArc.Milestones.Any(m => m.Text.Contains("EnterpriseFounded")) &&
    companyArc.Milestones.Any(m => m.Text.Contains("FreighterLiquidated")), "enterprise archive traces formation and real vessel disposition");
Check(distressedCompany.GetDirectorBrief().Encounters.Any(e => e.Id == "enterprise:earth" && e.RelatedArcIds!.Contains(e.Id)), "actual distress creates grounded company narrative");
// Frontier population and capital remain in custody until a physical arrival.
SimulationCore FrontierMarkets()
{
    var s = ResearchPorts().Snapshot();
    var ports = s.Campaign!.Settlements.ToArray();
    var p = ports[0];
    ports[0] = p with { Stock = new CargoStock(30000000, 60000000, 200000000, 50000000, 40000000, 3000000),
        Industry = p.Industry! with { Population = 30,
            ProductionPerDay = new CargoStock(30000, 60000, 0, 0, 0, 1000) } };
    var result = SimulationCore.Restore(s with { Campaign = s.Campaign with { Settlements = ports } });
    result.EnableSettlementGovernance("earth", CivicCharter.CooperativeCouncil);
    result.EnableSettlementGovernance("mars", CivicCharter.IndustrialDirectorate);
    result.EnableFreight();
    result.EnableEnterprises();
    result.EnableFrontier();
    return result;
}
decimal FrontierMoney(WorldState s) => AllMoney(s) +
    (s.Campaign!.Frontier is { Stage: ColonyStage.Waiting or ColonyStage.InFlight, Expedition: not null } f ? f.Expedition.Credits : 0);
int FrontierPopulation(WorldState s) => s.Campaign!.Settlements.Sum(p => p.Industry?.Population ?? 0) +
    (s.Campaign.Frontier is { Stage: ColonyStage.Waiting or ColonyStage.InFlight, Expedition: not null } f ? f.Expedition.Settlers : 0);
var frontierMarket = FrontierMarkets();
var frontierStart = frontierMarket.Snapshot();
var frontierTotal = FrontierMoney(frontierStart);
var populationTotal = FrontierPopulation(frontierStart);
frontierMarket.AdvanceTo(90 * Day);
Check(frontierMarket.Snapshot().Campaign!.Frontier!.Stage == ColonyStage.Unclaimed, "no expedition before operational prerequisite");
frontierMarket.AdvanceTo(119 * Day);
var beforeColony = frontierMarket.Snapshot();
var noFrontier = SimulationCore.Restore(beforeColony with { Campaign = beforeColony.Campaign! with { Frontier = null } });
noFrontier.AdvanceTo(120 * Day);
frontierMarket.AdvanceTo(120 * Day);
var colonyBooking = frontierMarket.Snapshot();
var expedition = colonyBooking.Campaign!.Frontier!.Expedition!;
Check(expedition != null && expedition.SponsorPort == "earth" && colonyBooking.Campaign.Settlements.Length == 2, "qualified settlement commissions expedition but no phantom port");
Check(colonyBooking.Campaign.Settlements[0].Industry!.Population == noFrontier.Snapshot().Campaign!.Settlements[0].Industry!.Population - expedition.Settlers, "actual emigrants removed at booking");
Check(FrontierPopulation(colonyBooking) == populationTotal && FrontierMoney(colonyBooking) == frontierTotal, "people and money conserved in transit");
var uncommittedStock = noFrontier.Snapshot().Campaign!.Settlements[0].Stock;
var committedStock = colonyBooking.Campaign.Settlements[0].Stock;
Check(uncommittedStock.Food - committedStock.Food == expedition.Supplies.Food &&
    uncommittedStock.Water - committedStock.Water == expedition.Supplies.Water, "entire wait and flight provisions debited");
Check(uncommittedStock.Material - committedStock.Material == expedition.Supplies.Material + SimulationCore.ColonyHullGrams &&
    uncommittedStock.Parts - committedStock.Parts == expedition.Supplies.Parts + SimulationCore.ColonyHullPartsGrams, "habitat construction and starter stock finite");
Check(uncommittedStock.Propellant - committedStock.Propellant == expedition.Supplies.Propellant + expedition.DepartureFuelGrams + expedition.ArrivalFuelGrams, "both burns and starter propellant reserved");
Check(frontierMarket.GetDirectorBrief().Encounters.Any(e => e.Id == "colony:ceres" && e.RelatedArcIds!.Contains(e.Id)), "frontier encounter links exact expedition");
frontierMarket.AdvanceTo(expedition.DepartureSecond - 1);
Check(frontierMarket.Snapshot().Campaign!.Frontier!.Stage == ColonyStage.Waiting, "real orbital waiting window");
frontierMarket.AdvanceTo(expedition.DepartureSecond);
Check(frontierMarket.Snapshot().Campaign!.Frontier!.Stage == ColonyStage.InFlight, "exact departure");
var frontierClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(frontierMarket))!);
frontierMarket.AdvanceTo(expedition.ArrivalSecond - 1);
for (long t = expedition.DepartureSecond + 17 * Day + 127; t < expedition.ArrivalSecond - 1; t += 17 * Day + 127)
    frontierClone.AdvanceTo(t);
frontierClone.AdvanceTo(expedition.ArrivalSecond - 1);
Check(Canonical(frontierMarket) == Canonical(frontierClone), "frontier flight deterministic and reloadable");
Check(frontierMarket.Snapshot().Campaign!.Settlements.Length == 2, "no trade or docking before arrival");
frontierMarket.AdvanceTo(expedition.ArrivalSecond);
frontierClone.AdvanceTo(expedition.ArrivalSecond);
Check(Canonical(frontierMarket) == Canonical(frontierClone), "founding invariant across partitions");
var foundedWorld = frontierMarket.Snapshot();
var ceres = foundedWorld.Campaign!.Settlements.Single(p => p.Id == "ceres");
Check(foundedWorld.Campaign.Frontier!.Stage == ColonyStage.Founded && ceres.Industry!.Population == expedition.Settlers, "physical arrival establishes outpost");
Check(ceres.Stock == SimulationCore.ExpeditionRemaining(expedition, expedition.ArrivalSecond) &&
    ceres.Stock.Food == 240000 && ceres.Stock.Water == 480000, "arriving stores net of transit consumption");
Check(FrontierMoney(foundedWorld) == frontierTotal && FrontierPopulation(foundedWorld) == populationTotal, "founding transfers escrow and emigrants exactly once");
Check(ceres.Governance != null && ceres.Research != null &&
    foundedWorld.Campaign.Relations!.Length == 3 && foundedWorld.Campaign.Enterprises!.Any(f => f.HomePort == "ceres"), "outpost joins political scientific and enterprise systems");
Check(frontierMarket.GetNarrativeArcs().Single(a => a.Id == "colony:ceres").Status == NarrativeArcStatus.Completed, "founding retained in archive");
Check(Canonical(frontierMarket) == Canonical(SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(frontierMarket))!)), "founded colony reloads");
frontierMarket.AdvanceTo((expedition.ArrivalSecond / Day + 2) * Day);
Check(frontierMarket.Snapshot().Campaign!.Settlements.Single(p => p.Id == "ceres").Industry!.DaysOperated >= 1 &&
    frontierMarket.Snapshot().History.Count(h => h.Kind == HistoryKind.ColonyFounded) == 1, "colony economy advances independently, no duplicate founding");
Reject<InvalidDataException>(() => SimulationCore.Restore(foundedWorld with { Campaign = foundedWorld.Campaign with {
    Frontier = foundedWorld.Campaign.Frontier with { Stage = ColonyStage.InFlight } } }), "premature port registry rejected");
var insufficientColony = FrontierMarkets();
insufficientColony.AdvanceTo(119 * Day);
var insufficientState = insufficientColony.Snapshot();
insufficientState.Campaign!.Settlements[0] = insufficientState.Campaign.Settlements[0] with { Credits = 0 };
var noCapitalColony = SimulationCore.Restore(insufficientState);
noCapitalColony.AdvanceTo(120 * Day);
Check(noCapitalColony.Snapshot().Campaign!.Frontier!.Stage == ColonyStage.Unclaimed, "unfunded expedition cannot launch");
Check(SimulationCore.ExpeditionFuelRemaining(colonyBooking.Campaign!.Frontier!) ==
    expedition.DepartureFuelGrams + expedition.ArrivalFuelGrams &&
    SimulationCore.ExpeditionFuelRemaining(frontierClone.Snapshot().Campaign!.Frontier!) == 0, "expedition burns account for all reserved fuel");
var transitFuel = SimulationCore.Restore(colonyBooking);
transitFuel.AdvanceTo(expedition.DepartureSecond);
Check(SimulationCore.ExpeditionFuelRemaining(transitFuel.Snapshot().Campaign!.Frontier!) == expedition.ArrivalFuelGrams, "departure consumes first burn only");
var dryFrontier = FrontierMarkets();
dryFrontier.AdvanceTo(119 * Day);
var dryState = dryFrontier.Snapshot();
dryState.Campaign!.Settlements[0] = dryState.Campaign.Settlements[0] with {
    Stock = dryState.Campaign.Settlements[0].Stock with { Propellant = 0 } };
var noPropellantColony = SimulationCore.Restore(dryState);
noPropellantColony.AdvanceTo(120 * Day);
Check(noPropellantColony.Snapshot().Campaign!.Frontier!.Stage == ColonyStage.Unclaimed, "insufficient burn and starter fuel prevents commissioning");
var invalidPopulation = foundedWorld.Campaign!.Settlements.ToArray();
invalidPopulation[2] = invalidPopulation[2] with { Industry = invalidPopulation[2].Industry! with { Population = 5 } };
Reject<InvalidDataException>(() => SimulationCore.Restore(foundedWorld with { Campaign = foundedWorld.Campaign with {
    Settlements = invalidPopulation } }), "founded population cannot exceed transferred founders in this model");
// Demographic cohorts change real labor, demand and technology capacity.
var demoMarket = FrontierMarkets();
demoMarket.EnableSettlementDemographics("earth", 32, new[] {
    new PopulationCohort(10, 4), new PopulationCohort(25, 20, 4),
    new PopulationCohort(64, 4, 2), new PopulationCohort(84, 2) });
demoMarket.EnableSettlementDemographics("mars", 10, new[] { new PopulationCohort(25, 10, 2) });
var demoInitial = demoMarket.Snapshot();
Check(SimulationCore.WorkingPopulation(demoInitial.Campaign!.Settlements[0]) == 24 &&
    SimulationCore.SkilledPopulation(demoInitial.Campaign.Settlements[0]) == 6, "adult and skilled cohort counts");
var demoClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(demoMarket))!);
demoMarket.AdvanceTo(120 * Day);
for (long t = 21 * Day + 17; t < 120 * Day; t += 21 * Day + 17) demoClone.AdvanceTo(t);
demoClone.AdvanceTo(120 * Day);
Check(Canonical(demoMarket) == Canonical(demoClone), "cohort settlement partition invariant");
var cohortBooking = demoMarket.Snapshot();
var cohortExpedition = cohortBooking.Campaign!.Frontier!.Expedition!;
Check(cohortExpedition.Migrants!.Sum(x => x.Count) == 4 && cohortExpedition.Migrants.Sum(x => x.Skilled) == 1, "frontier moves real skilled founders");
var sourceDemo = cohortBooking.Campaign.Settlements[0].Demographics!;
Check(sourceDemo.Emigrants == 4 && sourceDemo.Cohorts.Sum(x => x.Count) == 26 && sourceDemo.Cohorts.Sum(x => x.Skilled) == 5, "source loses actual people and skills");
demoMarket.AdvanceTo(cohortExpedition.ArrivalSecond);
var cohortColony = demoMarket.Snapshot().Campaign!.Settlements.Single(p => p.Id == "ceres");
Check(cohortColony.Demographics!.Cohorts.SequenceEqual(cohortExpedition.Migrants) &&
    cohortColony.Demographics.HousingCapacity == 12, "founders arrive with original age and skill distribution");
Check(Canonical(demoMarket) == Canonical(SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(demoMarket))!)), "demographic frontier reload");
var growthState = FrontierMarkets().Snapshot();
// Keep founded enterprise identities in the chronicle; only disable the unbooked frontier.
var growth = SimulationCore.Restore(growthState with { Campaign = growthState.Campaign! with { Frontier = null } });
growth.EnableSettlementDemographics("earth", 31, new[] { new PopulationCohort(25, 26, 4),
    new PopulationCohort(64, 2, 1), new PopulationCohort(84, 2) });
growth.AdvanceTo(Year);
var firstReview = growth.Snapshot().Campaign!.Settlements[0];
Check(firstReview.Demographics!.Deaths == 2 && firstReview.Demographics.Births == 1 && firstReview.Industry!.Population == 29,
    "annual births and age-limit mortality");
Check(SimulationCore.WorkingPopulation(firstReview) == 26 && SimulationCore.SkilledPopulation(firstReview) == 5, "retirement and finite training change skilled workforce");
growth.AdvanceTo(5 * Year);
var laterReview = growth.Snapshot().Campaign!.Settlements[0];
Check(laterReview.Industry!.Population <= laterReview.Demographics!.HousingCapacity &&
    laterReview.Industry.Population == laterReview.Demographics.InitialPopulation + laterReview.Demographics.Births - laterReview.Demographics.Deaths,
    "housing and demographic accounting over five years");
var agingState = ResearchPorts().Snapshot();
agingState.Campaign!.Settlements[0] = agingState.Campaign.Settlements[0] with {
    Stock = new CargoStock(30000000, 60000000, 200000000, 50000000, 40000000, 3000000) };
var agingPort = SimulationCore.Restore(agingState);
agingPort.EnableSettlementDemographics("earth", 10, new[] { new PopulationCohort(64, 10, 1) });
agingPort.AdvanceTo(92 * Day);
Check(SimulationCore.StationTechnologyOperational(agingPort.Snapshot().Campaign!.Settlements[0], Technology.AdvancedRecycling), "qualified settlement deploys technology");
agingPort.AdvanceTo(Year);
var retiredPort = agingPort.Snapshot().Campaign!.Settlements[0];
Check(SimulationCore.WorkingPopulation(retiredPort) == 0 && !SimulationCore.StationTechnologyOperational(retiredPort, Technology.AdvancedRecycling) &&
    retiredPort.Research!.Knowledge[1].KnownSecond != null, "retirement suspends technology without erasing knowledge");
var beforeIdleParts = retiredPort.Stock.Parts;
agingPort.AdvanceTo(Year + Day);
Check(agingPort.Snapshot().Campaign!.Settlements[0].Stock.Parts == beforeIdleParts, "no phantom production without workers");
var extinctState = ResearchPorts().Snapshot();
extinctState.Campaign!.Settlements[1] = extinctState.Campaign.Settlements[1] with {
    Stock = new CargoStock(0, 0, 0, 0, 0, 0),
    Industry = extinctState.Campaign.Settlements[1].Industry! with { ProductionPerDay = new CargoStock(0, 0, 0, 0, 0, 0) } };
var extinct = SimulationCore.Restore(extinctState);
extinct.EnableSettlementGovernance("mars", CivicCharter.CooperativeCouncil);
extinct.EnableSettlementDemographics("mars", 10, new[] { new PopulationCohort(84, 10) });
extinct.AdvanceTo(Year);
var abandoned = extinct.Snapshot().Campaign!.Settlements[1];
Check(abandoned.Industry!.Population == 0 && abandoned.Demographics!.Deaths == 10, "essential deprivation and age can depopulate settlement");
Check(!extinct.DeliveryOffers().Any(o => o.PortId == "mars"), "abandoned settlement issues no new delivery offers");
Check(extinct.GetNarrativeArcs().Single(a => a.Id == "population:mars").Status == NarrativeArcStatus.Failed &&
    extinct.GetDirectorBrief().Encounters.Any(e => e.Id == "population:mars"), "abandonment persists in archive and Director");
var extinctClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(extinct))!);
extinctClone.AdvanceTo(Year + 30 * Day);
Check(extinctClone.Snapshot().History.Count(h => h.Kind == HistoryKind.SettlementDepopulated) == 1, "extinct port persists without duplicate deaths");
var forgedDemo = demoMarket.Snapshot();
forgedDemo.Campaign!.Settlements[0].Demographics!.Cohorts[0] = new PopulationCohort(10, 999);
Reject<InvalidDataException>(() => SimulationCore.Restore(forgedDemo), "corrupt population counts rejected");
Check(demoMarket.Snapshot().Campaign!.Settlements[0].Demographics!.Cohorts[0].Count != 999, "demographic snapshot isolated");
// Public works commit finite material, reserve labor and install capacity only on completion.
SimulationCore WorksMarket(long food, long water, int residents = 10, int housing = 20, bool funds = true)
{
    var s = ResearchPorts().Snapshot();
    var port = s.Campaign!.Settlements[0];
    s.Campaign.Settlements[0] = port with {
        Stock = port.Stock with { Food = 2000000, Water = 10000000,
            Material = funds ? 5000000 : 0, Parts = 500000 },
        Industry = port.Industry! with { Population = residents,
            ProductionPerDay = port.Industry.ProductionPerDay with { Food = food, Water = water } } };
    var result = SimulationCore.Restore(s);
    result.EnableSettlementDemographics("earth", housing, new[] { new PopulationCohort(25, residents, 1) });
    result.EnableSettlementWorks("earth");
    return result;
}
var publicWorks = WorksMarket(9000, 20000);
publicWorks.AdvanceTo(29 * Day);
var beforeWorks = publicWorks.Snapshot();

publicWorks.AdvanceTo(30 * Day);
var startWorks = publicWorks.Snapshot();
var buildingPort = startWorks.Campaign!.Settlements[0];
var agriculture = buildingPort.Works!.Projects.Single();
Check(agriculture.Kind == PublicWorkKind.Agriculture && agriculture.DaysWorked == 0 && agriculture.CompletedSecond == null, "food deficit triggers autonomous agriculture");
Check(beforeWorks.Campaign!.Settlements[0].Stock.Material - buildingPort.Stock.Material == 102000 &&
    beforeWorks.Campaign.Settlements[0].Stock.Parts + 1000 - buildingPort.Stock.Parts == 20000, "real research and construction stock debited at start");
Check(buildingPort.Industry!.ProductionPerDay.Food == 9000 && SimulationCore.ConstructionWorkers(buildingPort) == 1, "no instant capacity and real labor reserved");
Check(AllMoney(startWorks) == AllMoney(beforeWorks), "public in-kind investment preserves credit supply");
Check(publicWorks.GetDirectorBrief().Encounters.Any(e => e.Id == "works:earth" && e.RelatedArcIds!.Contains(e.Id)), "project has evidence-grounded Director link");
publicWorks.AdvanceTo(31 * Day);
var buildingNext = publicWorks.Snapshot().Campaign!.Settlements[0];
Check(buildingNext.Stock.Food == buildingPort.Stock.Food - 1900 && buildingNext.Works!.Projects[0].DaysWorked == 1, "construction labor reduces existing production");
Check(buildingNext.Research!.Knowledge[0].InstalledSecond == null, "construction supervisor unavailable for deployment");
var worksClone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(publicWorks))!);
publicWorks.AdvanceTo(60 * Day);
for (long t = 31 * Day + 123457; t < 60 * Day; t += 123457) worksClone.AdvanceTo(t);
worksClone.AdvanceTo(60 * Day);
Check(Canonical(publicWorks) == Canonical(worksClone), "construction progress partition and save invariant");
var completedWork = publicWorks.Snapshot().Campaign!.Settlements[0];
Check(completedWork.Works!.Projects.Single().CompletedSecond == 60 * Day &&
    completedWork.Industry!.ProductionPerDay.Food == 19000, "completed farm increases installed output");
publicWorks.AdvanceTo(61 * Day);
Check(publicWorks.Snapshot().Campaign!.Settlements[0].Stock.Food == completedWork.Stock.Food + 9000, "completed agricultural project resolves actual deficit");
Check(publicWorks.GetNarrativeArcs().Single(a => a.Id == "works:earth").Milestones.Any(m => m.Text.Contains("PublicWorkCompleted")), "completed construction preserved in archive");
var waterWorks = WorksMarket(10000, 19000);
waterWorks.AdvanceTo(60 * Day);
Check(waterWorks.Snapshot().Campaign!.Settlements[0].Industry!.ProductionPerDay.Water == 39000 &&
    waterWorks.Snapshot().Campaign!.Settlements[0].Works!.Projects.Single().Kind == PublicWorkKind.WaterPlant, "water deficit triggers actual plant expansion");
var housingWorks = WorksMarket(10000, 20000, housing: 10);
housingWorks.AdvanceTo(89 * Day);
Check(housingWorks.Snapshot().Campaign!.Settlements[0].Demographics!.HousingCapacity == 10, "housing not available before construction completes");
housingWorks.AdvanceTo(90 * Day);
Check(housingWorks.Snapshot().Campaign!.Settlements[0].Demographics!.HousingCapacity == 18, "housing pressure expands actual capacity");
var academyWorks = WorksMarket(20000, 40000, residents: 20, housing: 30);
academyWorks.AdvanceTo(90 * Day);
var academy = academyWorks.Snapshot().Campaign!.Settlements[0];
Check(academy.Works!.Projects.Single().Kind == PublicWorkKind.Academy && SimulationCore.AnnualTrainingCapacity(academy) == 4 &&
    SimulationCore.SkilledPopulation(academy) == 1, "academy expands training seats, not instant expertise");
academyWorks.AdvanceTo(Year);
Check(SimulationCore.SkilledPopulation(academyWorks.Snapshot().Campaign!.Settlements[0]) == 5, "academy trains four real workers at annual review");
var unfundedWorks = WorksMarket(9000, 20000, funds: false);
unfundedWorks.AdvanceTo(60 * Day);
Check(unfundedWorks.Snapshot().Campaign!.Settlements[0].Works!.Projects.Length == 0, "insufficient construction materials prevents project");
var pausedWorks = SimulationCore.Restore(startWorks);
var idleWorksState = pausedWorks.Snapshot();
var idleWorksPort = idleWorksState.Campaign!.Settlements[0];
idleWorksState.Campaign.Settlements[0] = idleWorksPort with { Demographics = idleWorksPort.Demographics! with {
    Cohorts = new[] { new PopulationCohort(65, 10, 1) } } };
pausedWorks = SimulationCore.Restore(idleWorksState);
pausedWorks.AdvanceTo(40 * Day);
Check(pausedWorks.Snapshot().Campaign!.Settlements[0].Works!.Projects[0].DaysWorked == 0 &&
    SimulationCore.ConstructionWorkers(pausedWorks.Snapshot().Campaign!.Settlements[0]) == 0, "unavailable workers stall project without extra stock debit");
Check(pausedWorks.GetDirectorBrief().Encounters.Any(e => e.Id == "works:earth" && e.Title.Contains("stalled")), "stalled construction generates actual encounter");
var badWorks = publicWorks.Snapshot();
badWorks.Campaign!.Settlements[0] = badWorks.Campaign.Settlements[0] with {
    Industry = badWorks.Campaign.Settlements[0].Industry! with { ProductionPerDay = badWorks.Campaign.Settlements[0].Industry!.ProductionPerDay with { Food = 20000 } } };
Reject<InvalidDataException>(() => SimulationCore.Restore(badWorks), "unfunded installed capacity rejected");
var forgedWork = publicWorks.Snapshot();
forgedWork.Campaign!.Settlements[0].Works!.Projects[0] = agriculture;
Check(publicWorks.Snapshot().Campaign!.Settlements[0].Works!.Projects[0].CompletedSecond != null, "project snapshot arrays isolated");
Console.WriteLine($"Simulation Core: {passed} checks passed.");
