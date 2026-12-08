using System;

using OrbitalMechanics;

using SpaceRpg.Simulation;

/// <summary>Bridges the deterministic integer clock and the analytic transfer model.</summary>
public sealed class MissionSimulation
{
    public SimulationCore Core { get; }
    public MissionSimulation(SimulationCore core)
    {
        Core = core ?? throw new ArgumentNullException(nameof(core));
        if (core.Snapshot().Voyage is { } voyage)
            ValidateSchedule(voyage);
    }

    private static TransferMission Calculate(TransferParameters p) =>
        OrbitPlanner.PlanCircularTransfer(p.OriginRadiusKm, p.DestinationRadiusKm,
            p.CentralMu, p.OriginAngle, p.DestinationAngle);

    private static long WholeSeconds(double seconds) => checked((long)Math.Ceiling(seconds));

    private static long BurnGrams(long wetMass, double signedDeltaV, double isp)
    {
        double fraction = 1 - Math.Exp(-Math.Abs(signedDeltaV) * 1000 / (9.80665 * isp));
        return checked((long)Math.Ceiling(wetMass * fraction));
    }

    internal static (long departure, long arrival) Burns(TransferParameters p, TransferMission mission)
    {
        if (p.WetMassGrams <= 0 || !double.IsFinite(p.SpecificImpulseSeconds) ||
            p.SpecificImpulseSeconds <= 0)
            throw new ArgumentException("Positive mass and specific impulse are required.");
        long departure = BurnGrams(p.WetMassGrams, mission.DepartureBurn, p.SpecificImpulseSeconds);
        long arrival = BurnGrams(p.WetMassGrams - departure, mission.ArrivalBurn, p.SpecificImpulseSeconds);
        if (departure >= p.WetMassGrams || checked(departure + arrival) >= p.WetMassGrams)
            throw new InvalidOperationException("No spacecraft mass remains after the planned burns.");
        return (departure, arrival);
    }

    public void Schedule(string destination, TransferParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var mission = Calculate(parameters);
        var burns = Burns(parameters, mission);
        var s = Core.Snapshot();
        // All explicitly tracked stores must fit inside the initial wet mass.
        if (s.FuelGrams + s.FoodGrams + s.WaterGrams >= parameters.WetMassGrams)
            throw new InvalidOperationException("Wet mass must exceed tracked stores.");
        Core.ScheduleVoyage(destination, WholeSeconds(mission.WaitSeconds),
            WholeSeconds(mission.FlightSeconds), burns.departure, burns.arrival, parameters);
    }

    private static TransferMission ValidateSchedule(VoyageSchedule voyage)
    {
        var p = voyage.Transfer ?? throw new InvalidOperationException("Missing orbital transfer definition.");
        var mission = Calculate(p);
        var burns = Burns(p, mission);
        if (voyage.DepartureSecond - voyage.StartSecond != WholeSeconds(mission.WaitSeconds) ||
            voyage.ArrivalSecond - voyage.DepartureSecond != WholeSeconds(mission.FlightSeconds) ||
            voyage.DepartureFuelGrams != burns.departure || voyage.ArrivalFuelGrams != burns.arrival)
            throw new InvalidOperationException("Saved schedule disagrees with orbital model.");
        return mission;
    }

    public (Vector3d Ship, Vector3d Origin, Vector3d Destination) Positions()
    {
        var s = Core.Snapshot();
        var v = s.Voyage ?? throw new InvalidOperationException("No voyage scheduled.");
        var mission = ValidateSchedule(v);
        // Map each integer-clock interval to its continuous analytic counterpart.
        // This preserves exact rendezvous at the rounded departure/arrival boundaries.
        double t;
        if (s.Second < v.DepartureSecond)
            t = mission.WaitSeconds * ((double)(s.Second - v.StartSecond) /
                (v.DepartureSecond - v.StartSecond));
        else if (s.Second < v.ArrivalSecond)
            t = mission.WaitSeconds + mission.FlightSeconds *
                ((double)(s.Second - v.DepartureSecond) / (v.ArrivalSecond - v.DepartureSecond));
        else
            t = mission.ArrivalSeconds + (s.Second - v.ArrivalSecond);
        return (mission.PositionAt(t), mission.OriginAt(t), mission.DestinationAt(t));
    }
}
