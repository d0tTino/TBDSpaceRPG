using System;

using Godot;

using OrbitalMechanics;

namespace SimpleKeplerOrbits
{
    [Serializable]
    public class KeplerOrbit
    {
        public double semiMajorAxis = 1;
        public double eccentricity = 0;
        public double inclination = 0;
        public double argumentOfPeriapsis = 0;
        public double longitudeOfAscendingNode = 0;
        public double meanAnomalyAtEpoch = 0;
        public double gravitationalParameter = 1;

        public Vector3d GetRelativePositionAtTime(double time)
        {
            if (!IsFinite(semiMajorAxis) || semiMajorAxis <= 0 ||
                !IsFinite(gravitationalParameter) || gravitationalParameter <= 0 ||
                !IsFinite(eccentricity) || eccentricity < 0 || eccentricity >= 1 ||
                !IsFinite(time) || !IsFinite(meanAnomalyAtEpoch) ||
                !IsFinite(inclination) || !IsFinite(argumentOfPeriapsis) ||
                !IsFinite(longitudeOfAscendingNode))
                throw new ArgumentException("A finite elliptic orbit with positive axis and gravity is required.");

            double n = Math.Sqrt(gravitationalParameter / semiMajorAxis) / semiMajorAxis;
            double M = meanAnomalyAtEpoch + n * time;
            if (!IsFinite(n) || n <= 0 || !IsFinite(M))
                throw new ArgumentException("Orbit exceeds numerical limits.");
            double E = SolveKepler(M, eccentricity);
            double cosE = Math.Cos(E);
            double sinE = Math.Sin(E);
            // Focus-relative Cartesian coordinates, not radius times eccentric anomaly.
            double xOrb = semiMajorAxis * (cosE - eccentricity);
            double yOrb = semiMajorAxis * sinE * Math.Sqrt(1 - eccentricity * eccentricity);

            double cosW = Math.Cos(argumentOfPeriapsis);
            double sinW = Math.Sin(argumentOfPeriapsis);
            double cosO = Math.Cos(longitudeOfAscendingNode);
            double sinO = Math.Sin(longitudeOfAscendingNode);
            double cosI = Math.Cos(inclination);
            double sinI = Math.Sin(inclination);

            double x = (cosO * cosW - sinO * sinW * cosI) * xOrb + (-cosO * sinW - sinO * cosW * cosI) * yOrb;
            double y = (sinO * cosW + cosO * sinW * cosI) * xOrb + (-sinO * sinW + cosO * cosW * cosI) * yOrb;
            double z = sinW * sinI * xOrb + cosW * sinI * yOrb;

            return new Vector3d(x, y, z);
        }

        private static bool IsFinite(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value);

        private static double SolveKepler(double M, double e)
        {
            // Elliptic Kepler's equation is monotone for 0 <= e < 1.
            // Bisection converges even for highly eccentric orbits near periapsis.
            M = Math.IEEERemainder(M, 2 * Math.PI);
            if (e == 0 || M == 0 || Math.Abs(M) == Math.PI)
                return M;
            double low = -Math.PI, high = Math.PI;
            for (int i = 0; i < 64; i++)
            {
                double mid = low + (high - low) * 0.5;
                if (mid - e * Math.Sin(mid) < M)
                    low = mid;
                else
                    high = mid;
            }
            return low + (high - low) * 0.5;
        }
    }
}
