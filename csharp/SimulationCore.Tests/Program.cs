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
Console.WriteLine($"Simulation Core: {passed} checks passed.");
