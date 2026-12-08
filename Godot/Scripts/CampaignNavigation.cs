using System;

using OrbitalMechanics;

using SpaceRpg.Simulation;

public sealed record CampaignRoute(string Origin, string Destination, double WaitDays,
    double FlightDays, double DeltaV, long WetMassGrams, long FuelGrams);

public sealed class CampaignNavigation
{
    public SimulationCore Core { get; }
    private readonly MissionSimulation mission;

    public CampaignNavigation(SimulationCore core)
    {
        Core = core ?? throw new ArgumentNullException(nameof(core));
        if (core.Snapshot().Campaign == null) throw new ArgumentException("No campaign.");
        mission = new MissionSimulation(core);
    }

    private static double Angle(Settlement port, long epoch)
    {
        double rate = Math.Sqrt(SimulationCore.SolarMu / port.RadiusKm) / port.RadiusKm;
        return port.EpochAngle + rate * (epoch % (2 * Math.PI / rate));
    }

    private (Settlement origin, Settlement target, TransferParameters parameters, TransferMission plan) Plan(string destination)
    {
        var s = Core.Snapshot();
        var c = s.Campaign!;
        if (!c.Docked) throw new InvalidOperationException("Dock before planning the next leg.");
        var origin = Array.Find(c.Settlements, x => x.Id == c.PortId)!;
        var target = Array.Find(c.Settlements, x => x.Id == destination)
            ?? throw new ArgumentException("Unknown destination.");
        if (target.Id == origin.Id) throw new ArgumentException("Choose another settlement.");
        long wetMass = checked((long)Math.Ceiling(SimulationCore.CampaignWetMass(s)));
        var parameters = new TransferParameters(origin.RadiusKm, target.RadiusKm, SimulationCore.SolarMu,
            Angle(origin, s.Second), Angle(target, s.Second), wetMass, c.SpecificImpulseSeconds);
        var plan = OrbitPlanner.PlanCircularTransfer(parameters.OriginRadiusKm, parameters.DestinationRadiusKm,
            parameters.CentralMu, parameters.OriginAngle, parameters.DestinationAngle);
        return (origin, target, parameters, plan);
    }

    public CampaignRoute Preview(string destination)
    {
        var p = Plan(destination);
        var burns = MissionSimulation.Burns(p.parameters, p.plan);
        return new CampaignRoute(p.origin.Name, p.target.Name, p.plan.WaitSeconds / 86400,
            p.plan.FlightSeconds / 86400, p.plan.TotalDeltaV, p.parameters.WetMassGrams,
            checked(burns.departure + burns.arrival));
    }

    public void Depart(string destination)
    {
        var p = Plan(destination);
        var burns = MissionSimulation.Burns(p.parameters, p.plan);
        var s = Core.Snapshot();
        if (checked(burns.departure + burns.arrival) > s.FuelGrams)
            throw new InvalidOperationException("Insufficient propellant for this route.");
        // A current-rate projection is informational: actual economy and crew
        // decisions may change in flight, and the player retains risk authority.
        mission.Schedule(destination, p.parameters);
    }

    public (Vector3d Ship, Vector3d Origin, Vector3d Destination) Positions() => mission.Positions();
}
