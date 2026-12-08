using System;
using System.IO;
using Godot;
using Chickensoft.GoDotTest;
using Shouldly;
using OrbitalMechanics;
using SpaceRpg.Simulation;

public class MissionSimulationTests : TestClass
{
    private const double Au = 149597870.7;
    public MissionSimulationTests(Node scene) : base(scene) { }

    [Test]
    public void VoyageConsumesFuelAndResumesAtSamePosition()
    {
        const long day = SimulationCore.SecondsPerDay;
        var core = SimulationCore.Create(
            new[] { new CrewMember("pilot", "Ada", "Pilot", -30 * 365 * day) },
            new ConsumptionRates(1800, 3000), 4000000, 6000000, 75000000);
        var simulation = new MissionSimulation(core);
        var parameters = new TransferParameters(Au, 1.523679 * Au, 132712440018,
            0, 46 * Math.PI / 180, 100000000, 450);
        simulation.Schedule("Mars", parameters);
        var schedule = core.Snapshot().Voyage!;
        (schedule.DepartureSecond > 0).ShouldBeTrue();
        (schedule.DepartureFuelGrams + schedule.ArrivalFuelGrams).ShouldBeGreaterThan(71000000);
        (schedule.DepartureFuelGrams + schedule.ArrivalFuelGrams).ShouldBeLessThan(73000000);
        core.AdvanceTo(schedule.DepartureSecond + 60 * day);
        core.Snapshot().Stage.ShouldBe(VoyageStage.InFlight);
        var original = simulation.Positions().Ship;
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            core.Save(path);
            var resumed = new MissionSimulation(SimulationCore.Load(path));
            var recovered = resumed.Positions().Ship;
            Math.Abs(recovered.x - original.x).ShouldBeLessThan(1e-6);
            Math.Abs(recovered.y - original.y).ShouldBeLessThan(1e-6);
            resumed.Core.AdvanceTo(schedule.ArrivalSecond);
            resumed.Core.Snapshot().Stage.ShouldBe(VoyageStage.Arrived);
            var arrived = resumed.Positions();
            Math.Abs(arrived.Ship.x - arrived.Destination.x).ShouldBeLessThan(1e-6);
            Math.Abs(arrived.Ship.y - arrived.Destination.y).ShouldBeLessThan(1e-6);
            resumed.Core.Snapshot().FuelGrams.ShouldBe(
                75000000 - schedule.DepartureFuelGrams - schedule.ArrivalFuelGrams);
            var corrupt = core.Snapshot() with
            {
                Voyage = schedule with { ArrivalSecond = schedule.ArrivalSecond + 1 }
            };
            Should.Throw<InvalidOperationException>(() => new MissionSimulation(SimulationCore.Restore(corrupt)));
        }
        finally { File.Delete(path); }
    }
}
