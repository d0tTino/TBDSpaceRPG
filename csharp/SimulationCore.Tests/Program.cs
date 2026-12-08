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
work.AdvanceTo(101 * Day);
Check(work.Snapshot().Maintenance!.ConditionBasisPoints < SimulationCore.DegradedThreshold, "weak staffing degrades recycler");
Check(work.Snapshot().History.Count(e => e.Kind == HistoryKind.SystemDegraded) == 1, "degradation recorded once");
Check(work.Snapshot().Crew[0].EngineeringSkill == 15, "experience improves competency");
var beforeRepair = work.Snapshot();
Check(work.Forecast().WaterBalanceAtArrivalGrams ==
    (double)beforeRepair.WaterGrams - 99 * 7500, "degraded recycler forecast");
work.AssignMaintenance("engineer", "science");
work.AdvanceTo(150 * Day);
Check(work.Snapshot().Maintenance!.ConditionBasisPoints >= SimulationCore.DegradedThreshold, "trained team restores recycler");
Check(work.Snapshot().History.Any(e => e.Kind == HistoryKind.SystemRestored), "restoration recorded");
Check(work.Snapshot().Maintenance!.Relationships.Single().Trust == 49, "successful cooperation builds trust");
Check(work.Snapshot().Maintenance!.Relationships.Single().SharedShifts == 49, "shared shift count");
Check(work.Snapshot().Crew[1].EngineeringSkill == 94, "engineering progression");
work.AssignMaintenance("science", "engineer");
work.AdvanceTo(151 * Day);
Check(work.Snapshot().Maintenance!.Relationships.Single().SharedShifts == 50, "swapping lead preserves relationship");
work.AssignMaintenance("pilot", "science");
work.AdvanceTo(152 * Day);
Check(work.Snapshot().Maintenance!.Relationships.Length == 2, "distinct pairs persist");
var beforeInvalid = Canonical(work);
Reject<ArgumentException>(() => work.AssignMaintenance("engineer", "engineer"), "duplicate assignment");
Reject<ArgumentException>(() => work.AssignMaintenance("missing"), "unknown crew assignment");
Check(Canonical(work) == beforeInvalid, "invalid assignment atomic");
var clone = SimulationCore.Restore(JsonSerializer.Deserialize<WorldState>(Canonical(work))!);
Check(Canonical(clone) == Canonical(work), "maintenance snapshot round-trip");
work.AdvanceTo(160 * Day);
for (long t = 152 * Day + 17777; t < 160 * Day; t += 17777) clone.AdvanceTo(t);
clone.AdvanceTo(160 * Day);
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
Console.WriteLine($"Simulation Core: {passed} checks passed.");
