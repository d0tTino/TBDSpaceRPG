using System;
using System.Reflection;
using Godot;
using Chickensoft.GoDotTest;
using Shouldly;
using OrbitalMechanics;
using SimpleKeplerOrbits;

public class TransferMissionTests : TestClass
{
    private const double Au = 149597870.7;
    private const double SolarMu = 132712440018;
    private const double Day = 86400;

    private readonly Node _scene;

    public TransferMissionTests(Node scene) : base(scene) { _scene = scene; }

    private static CelestialBody Body(double radius, double phase = 0, double mu = SolarMu,
        double eccentricity = 0, double inclination = 0, double periapsis = 0, double node = 0)
    {
        var body = new CelestialBody();
        typeof(CelestialBody).GetField("initialOrbit", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(body, new OrbitData
            {
                orbit = new KeplerOrbit
                {
                    semiMajorAxis = radius,
                    meanAnomalyAtEpoch = phase,
                    gravitationalParameter = mu,
                    eccentricity = eccentricity,
                    inclination = inclination,
                    argumentOfPeriapsis = periapsis,
                    longitudeOfAscendingNode = node
                }
            });
        return body;
    }

    private static double Distance(Vector3d a, Vector3d b) =>
        Math.Sqrt(Math.Pow(a.x - b.x, 2) + Math.Pow(a.y - b.y, 2) + Math.Pow(a.z - b.z, 2));

    private static void Near(double actual, double expected, double tolerance = 1e-7) =>
        Math.Abs(actual - expected).ShouldBeLessThan(tolerance);

    [Test]
    public void EarthMarsMatchesBrowserReference()
    {
        var mission = new OrbitPlanner().PlanMission(Body(Au), Body(1.523679 * Au));
        Near(mission.FlightSeconds / Day, 258.8657589178094);
        Near(mission.TotalDeltaV, 5.593584485110366);
        Near(mission.RequiredPhaseRadians * 180 / Math.PI, 44.3441710655855);
        Near(mission.WaitSeconds / Day, 683.8766361694561);
        Near(mission.SynodicSeconds / Day, 779.9494463704568);
        Near(mission.PropellantMass(100000, 450, 1000), 71847.28525086695, 1e-5);
        (mission.DepartureBurn > 0).ShouldBeTrue();
        (mission.ArrivalBurn > 0).ShouldBeTrue();
    }

    [Test]
    public void BothDirectionsJoinOriginAndDestination()
    {
        var planner = new OrbitPlanner();
        foreach (bool outward in new[] { true, false })
        {
            var mission = planner.PlanMission(
                Body(outward ? Au : 1.523679 * Au, 0.7),
                Body(outward ? 1.523679 * Au : Au, -0.2));
            mission.StageAt(0).ShouldBe(TransferStage.WaitingForWindow);
            mission.StageAt(mission.WaitSeconds).ShouldBe(TransferStage.InFlight);
            mission.StageAt(mission.ArrivalSeconds).ShouldBe(TransferStage.Arrived);
            Distance(mission.PositionAt(0), mission.OriginAt(0)).ShouldBeLessThan(1e-4);
            var ellipse = mission.CreateTransferOrbit().orbit;
            Distance(ellipse.GetRelativePositionAtTime(0), mission.OriginAt(mission.WaitSeconds))
                .ShouldBeLessThan(1e-4);
            Distance(ellipse.GetRelativePositionAtTime(mission.FlightSeconds),
                mission.DestinationAt(mission.ArrivalSeconds)).ShouldBeLessThan(1e-4);
            Distance(mission.PositionAt(mission.ArrivalSeconds + Day),
                mission.DestinationAt(mission.ArrivalSeconds + Day)).ShouldBeLessThan(1e-4);
            (mission.DepartureBurn > 0).ShouldBe(outward);
            (mission.ArrivalBurn > 0).ShouldBe(outward);
        }
    }

    [Test]
    public void PlanningEpochAndOrientationArePreserved()
    {
        var origin = Body(Au, 0.7, periapsis: 0.1, node: 0.3);
        var destination = Body(1.523679 * Au, -0.2, periapsis: 0.2, node: 0.4);
        const double epoch = 10 * Day;
        var mission = new OrbitPlanner().PlanMission(origin, destination, epoch);
        Distance(mission.OriginAt(0), origin.InitialOrbit.orbit.GetRelativePositionAtTime(epoch))
            .ShouldBeLessThan(1e-4);
        Distance(mission.DestinationAt(0), destination.InitialOrbit.orbit.GetRelativePositionAtTime(epoch))
            .ShouldBeLessThan(1e-4);
        var before = mission.PositionAt(mission.WaitSeconds);
        origin.InitialOrbit.orbit.semiMajorAxis = 42;
        mission.CreateTransferOrbit().orbit.semiMajorAxis = 42;
        Distance(before, mission.PositionAt(mission.WaitSeconds)).ShouldBeLessThan(1e-7);
    }

    [Test]
    public void ImmediateWindowAndInvalidInputs()
    {
        var planner = new OrbitPlanner();
        var origin = Body(Au);
        var baseline = planner.PlanMission(origin, Body(1.523679 * Au));
        var immediate = planner.PlanMission(origin, Body(1.523679 * Au, baseline.RequiredPhaseRadians));
        Near(immediate.WaitSeconds, 0);
        immediate.StageAt(0).ShouldBe(TransferStage.InFlight);
        Should.Throw<ArgumentException>(() => planner.PlanMission(origin, Body(Au)));
        Should.Throw<ArgumentException>(() => planner.PlanMission(origin, Body(2 * Au, mu: 1)));
        Should.Throw<ArgumentException>(() => planner.PlanMission(origin, Body(2 * Au, eccentricity: 0.1)));
        Should.Throw<ArgumentException>(() => planner.PlanMission(origin, Body(2 * Au, inclination: 0.1)));
        Should.Throw<ArgumentOutOfRangeException>(() => immediate.PositionAt(-1));
        Should.Throw<ArgumentException>(() => immediate.PropellantMass(100, 0, 1000));
    }

    [Test]
    public void KeplerEllipseHasCorrectApsidesAndPeriod()
    {
        var ellipse = new KeplerOrbit { semiMajorAxis = 10, eccentricity = 0.9, gravitationalParameter = 1 };
        double halfPeriod = Math.PI * Math.Sqrt(1000);
        var periapsis = ellipse.GetRelativePositionAtTime(0);
        var apoapsis = ellipse.GetRelativePositionAtTime(halfPeriod);
        Near(periapsis.x, 1);
        Near(apoapsis.x, -19);
        Near(periapsis.y, 0);
        Near(apoapsis.y, 0);
        Distance(periapsis, ellipse.GetRelativePositionAtTime(2 * halfPeriod)).ShouldBeLessThan(1e-7);
    }

    [Test]
    public void FollowerSupportsSharedClockAndScaledCoordinates()
    {
        var mission = new OrbitPlanner().PlanMission(Body(Au), Body(1.523679 * Au));
        var follower = new OrbitFollower();
        _scene.AddChild(follower);
        try
        {
            follower.SetMission(mission, simulationSecondsPerSecond: 0,
                worldUnitsPerDistanceUnit: 1 / Au);
            Near(follower.GlobalPosition.Length(), 1, 1e-5);
            follower.SeekMission(mission.WaitSeconds);
            follower.MissionStage.Value.ShouldBe(TransferStage.InFlight);
            follower.SeekMission(mission.ArrivalSeconds);
            follower.MissionStage.Value.ShouldBe(TransferStage.Arrived);
            Near(follower.GlobalPosition.Length(), 1.523679, 1e-5);
            double before = follower.MissionElapsedSeconds;
            follower._PhysicsProcess(2);
            Near(follower.MissionElapsedSeconds, before);

            follower.SetMission(mission, simulationSecondsPerSecond: Day,
                worldUnitsPerDistanceUnit: 1 / Au);
            follower._PhysicsProcess(2);
            Near(follower.MissionElapsedSeconds, 2 * Day);
            Should.Throw<ArgumentOutOfRangeException>(() => follower.SeekMission(-1));
        }
        finally
        {
            follower.Free();
        }
    }
}
