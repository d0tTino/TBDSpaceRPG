using System;

using SimpleKeplerOrbits;

namespace OrbitalMechanics
{
    public enum TransferStage { WaitingForWindow, InFlight, Arrived }

    /// <summary>
    /// Immutable two-body mission plan. Distance units follow the source orbits;
    /// time is in seconds, angles in radians and burns in distance units/second.
    /// All elapsed times are relative to the planning epoch.
    /// </summary>
    public sealed class TransferMission
    {
        private readonly double originRadius, destinationRadius, gravity;
        private readonly double originPhase, destinationPhase, originRate, destinationRate;
        private readonly KeplerOrbit transfer;

        public double SemiMajorAxis { get; }
        public double Eccentricity { get; }
        public double WaitSeconds { get; }
        public double FlightSeconds { get; }
        public double ArrivalSeconds => WaitSeconds + FlightSeconds;
        public double RequiredPhaseRadians { get; }
        public double SynodicSeconds { get; }
        public double DepartureBurn { get; }
        public double ArrivalBurn { get; }
        public double TotalDeltaV => Math.Abs(DepartureBurn) + Math.Abs(ArrivalBurn);
        public double DepartureAngleRadians { get; }

        internal TransferMission(double r1, double r2, double mu, double angle1, double angle2)
        {
            originRadius = r1;
            destinationRadius = r2;
            gravity = mu;
            originPhase = Wrap(angle1);
            destinationPhase = Wrap(angle2);
            originRate = Math.Sqrt(mu / r1) / r1;
            destinationRate = Math.Sqrt(mu / r2) / r2;
            SemiMajorAxis = r1 * 0.5 + r2 * 0.5;
            Eccentricity = Math.Abs(r2 / SemiMajorAxis - r1 / SemiMajorAxis) * 0.5;
            double transferRate = Math.Sqrt(mu / SemiMajorAxis) / SemiMajorAxis;
            FlightSeconds = Math.PI / transferRate;
            double relativeRate = destinationRate - originRate;
            if (!Finite(FlightSeconds) || FlightSeconds <= 0 ||
                !Finite(relativeRate) || relativeRate == 0 ||
                Eccentricity >= 1 || Eccentricity <= 0)
                throw new ArgumentException("Transfer exceeds numerical limits.");

            RequiredPhaseRadians = Wrap(Math.PI - destinationRate * FlightSeconds);
            SynodicSeconds = 2 * Math.PI / Math.Abs(relativeRate);
            double phaseDifference = RequiredPhaseRadians - Wrap(destinationPhase - originPhase);
            double phaseTravel = Wrap(Math.Sign(relativeRate) * phaseDifference);
            WaitSeconds = Math.Min(phaseTravel, 2 * Math.PI - phaseTravel) < 1e-12
                ? 0 : phaseTravel / Math.Abs(relativeRate);
            DepartureAngleRadians = Wrap(originPhase + originRate * WaitSeconds);

            // Stable vis-viva form avoids subtracting nearly equal reciprocal radii.
            double speed1 = Math.Sqrt(mu / r1);
            double speed2 = Math.Sqrt(mu / r2);
            DepartureBurn = speed1 * (Math.Sqrt(r2 / SemiMajorAxis) - 1);
            ArrivalBurn = speed2 * (1 - Math.Sqrt(r1 / SemiMajorAxis));
            if (!Finite(RequiredPhaseRadians) || !Finite(SynodicSeconds) ||
                !Finite(ArrivalSeconds) || !Finite(TotalDeltaV) ||
                !Finite(DepartureAngleRadians))
                throw new ArgumentException("Transfer exceeds numerical limits.");

            transfer = CreateTransferOrbit().orbit;
        }

        internal static bool Finite(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value);

        internal static double Wrap(double radians)
        {
            double result = radians % (2 * Math.PI);
            return result < 0 ? result + 2 * Math.PI : result;
        }

        internal static void ValidateElapsed(double seconds)
        {
            if (!Finite(seconds) || seconds < 0)
                throw new ArgumentOutOfRangeException(nameof(seconds));
        }

        /// <summary>Returns a fresh orbit whose time zero is the departure burn.</summary>
        public OrbitData CreateTransferOrbit()
        {
            double anomaly = destinationRadius > originRadius ? 0 : Math.PI;
            return new OrbitData
            {
                orbit = new KeplerOrbit
                {
                    semiMajorAxis = SemiMajorAxis,
                    eccentricity = Eccentricity,
                    inclination = 0,
                    longitudeOfAscendingNode = 0,
                    argumentOfPeriapsis = Wrap(DepartureAngleRadians - anomaly),
                    meanAnomalyAtEpoch = anomaly,
                    gravitationalParameter = gravity
                }
            };
        }

        public TransferStage StageAt(double elapsedSeconds)
        {
            ValidateElapsed(elapsedSeconds);
            if (elapsedSeconds < WaitSeconds) return TransferStage.WaitingForWindow;
            if (elapsedSeconds < ArrivalSeconds) return TransferStage.InFlight;
            return TransferStage.Arrived;
        }

        private static Vector3d CircularPosition(double radius, double angle)
        {
            return new Vector3d(radius * Math.Cos(angle), radius * Math.Sin(angle), 0);
        }

        private static double Advance(double phase, double rate, double seconds)
        {
            double period = 2 * Math.PI / rate;
            return Wrap(phase + rate * (seconds % period));
        }

        public Vector3d OriginAt(double elapsedSeconds)
        {
            ValidateElapsed(elapsedSeconds);
            return CircularPosition(originRadius, Advance(originPhase, originRate, elapsedSeconds));
        }

        public Vector3d DestinationAt(double elapsedSeconds)
        {
            ValidateElapsed(elapsedSeconds);
            return CircularPosition(destinationRadius, Advance(destinationPhase, destinationRate, elapsedSeconds));
        }

        /// <summary>Wait in the origin orbit, transfer, then coast in the destination orbit.</summary>
        public Vector3d PositionAt(double elapsedSeconds)
        {
            switch (StageAt(elapsedSeconds))
            {
                case TransferStage.WaitingForWindow: return OriginAt(elapsedSeconds);
                case TransferStage.Arrived: return DestinationAt(elapsedSeconds);
                default: return transfer.GetRelativePositionAtTime(elapsedSeconds - WaitSeconds);
            }
        }

        /// <summary>Ideal combined-burn propellant, with explicit conversion to SI.</summary>
        public double PropellantMass(double wetMass, double specificImpulseSeconds, double metersPerDistanceUnit)
        {
            if (!Finite(wetMass) || wetMass <= 0 ||
                !Finite(specificImpulseSeconds) || specificImpulseSeconds <= 0 ||
                !Finite(metersPerDistanceUnit) || metersPerDistanceUnit <= 0)
                throw new ArgumentException("Mass, specific impulse and distance conversion must be positive and finite.");
            double exponent = TotalDeltaV * metersPerDistanceUnit / (9.80665 * specificImpulseSeconds);
            return wetMass * (1 - Math.Exp(-exponent));
        }
    }

    /// <summary>Plans circular, prograde, coplanar transfers in the XY plane.</summary>
    public class OrbitPlanner
    {
        /// <summary>Compatibility API: the returned orbit uses departure-relative time.</summary>
        public OrbitData PlanTransfer(CelestialBody origin, CelestialBody destination)
        {
            return PlanMission(origin, destination).CreateTransferOrbit();
        }

        public TransferMission PlanMission(CelestialBody origin, CelestialBody destination, double epochSeconds = 0)
        {
            if (origin == null) throw new ArgumentNullException(nameof(origin));
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (!TransferMission.Finite(epochSeconds)) throw new ArgumentOutOfRangeException(nameof(epochSeconds));
            var first = origin.InitialOrbit?.orbit;
            var second = destination.InitialOrbit?.orbit;
            ValidateCircular(first);
            ValidateCircular(second);
            if (first.gravitationalParameter != second.gravitationalParameter)
                throw new ArgumentException("Both bodies must orbit the same central gravitational parameter.");
            if (first.semiMajorAxis == second.semiMajorAxis)
                throw new ArgumentException("A transfer requires distinct orbital radii.");

            return PlanCircularTransfer(first.semiMajorAxis, second.semiMajorAxis,
                first.gravitationalParameter, AngleAt(first, epochSeconds), AngleAt(second, epochSeconds));
        }

        public static TransferMission PlanCircularTransfer(double originRadius, double destinationRadius,
            double centralMu, double originAngle, double destinationAngle)
        {
            if (!TransferMission.Finite(originRadius) || originRadius <= 0 ||
                !TransferMission.Finite(destinationRadius) || destinationRadius <= 0 ||
                originRadius == destinationRadius || !TransferMission.Finite(centralMu) ||
                centralMu <= 0 || !TransferMission.Finite(originAngle) ||
                !TransferMission.Finite(destinationAngle))
                throw new ArgumentException("Finite positive distinct radii and valid phases are required.");
            return new TransferMission(originRadius, destinationRadius, centralMu, originAngle, destinationAngle);
        }

        private static void ValidateCircular(KeplerOrbit orbit)
        {
            if (orbit == null || !TransferMission.Finite(orbit.semiMajorAxis) || orbit.semiMajorAxis <= 0 ||
                !TransferMission.Finite(orbit.gravitationalParameter) || orbit.gravitationalParameter <= 0 ||
                orbit.eccentricity != 0 || orbit.inclination != 0 ||
                !TransferMission.Finite(orbit.meanAnomalyAtEpoch) ||
                !TransferMission.Finite(orbit.argumentOfPeriapsis) ||
                !TransferMission.Finite(orbit.longitudeOfAscendingNode))
                throw new ArgumentException("Mission planning requires finite, circular XY-plane source orbits.");
        }

        private static double AngleAt(KeplerOrbit orbit, double seconds)
        {
            double n = Math.Sqrt(orbit.gravitationalParameter / orbit.semiMajorAxis) / orbit.semiMajorAxis;
            double angle = orbit.meanAnomalyAtEpoch + orbit.argumentOfPeriapsis +
                orbit.longitudeOfAscendingNode + n * seconds;
            if (!TransferMission.Finite(angle)) throw new ArgumentException("Epoch exceeds numerical limits.");
            return TransferMission.Wrap(angle);
        }

        public OrbitData PlanCircularOrbit(CelestialBody body, double radius)
        {
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (!TransferMission.Finite(radius) || radius <= 0)
                throw new ArgumentOutOfRangeException(nameof(radius));
            double mu = body.InitialOrbit?.orbit?.gravitationalParameter ?? 0;
            if (!TransferMission.Finite(mu) || mu <= 0)
                throw new ArgumentException("A positive central gravitational parameter is required.");
            return new OrbitData
            {
                orbit = new KeplerOrbit
                {
                    semiMajorAxis = radius,
                    gravitationalParameter = mu
                }
            };
        }
    }
}
