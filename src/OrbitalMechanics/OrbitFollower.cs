using System;

using Godot;

namespace OrbitalMechanics
{
    /// <summary>Follows a conventional orbit or an explicitly scheduled transfer mission.</summary>
    public partial class OrbitFollower : Node3D
    {
        private OrbitData _orbit;
        private TransferMission _mission;
        private double _missionSeconds;
        private double _secondsPerSecond = 1;
        private double _worldUnitsPerDistanceUnit = 1;

        public double MissionElapsedSeconds => _missionSeconds;
        public TransferStage? MissionStage => _mission?.StageAt(_missionSeconds);

        public void SetOrbit(OrbitData orbit)
        {
            _mission = null;
            _orbit = orbit;
        }

        /// <summary>
        /// Starts a mission at its planning epoch. Use a shared simulation clock
        /// and matching spatial conversion for other celestial bodies.
        /// </summary>
        public void SetMission(TransferMission mission, double simulationSecondsPerSecond = 1,
            double worldUnitsPerDistanceUnit = 1)
        {
            if (mission == null) throw new ArgumentNullException(nameof(mission));
            if (!TransferMission.Finite(simulationSecondsPerSecond) || simulationSecondsPerSecond < 0)
                throw new ArgumentOutOfRangeException(nameof(simulationSecondsPerSecond));
            if (!TransferMission.Finite(worldUnitsPerDistanceUnit) || worldUnitsPerDistanceUnit <= 0)
                throw new ArgumentOutOfRangeException(nameof(worldUnitsPerDistanceUnit));
            _mission = mission;
            _orbit = null;
            _secondsPerSecond = simulationSecondsPerSecond;
            _worldUnitsPerDistanceUnit = worldUnitsPerDistanceUnit;
            SeekMission(0);
        }

        /// <summary>Set the mission clock directly (for shared clocks, replay or time warp).</summary>
        public void SeekMission(double elapsedSeconds)
        {
            if (_mission == null) throw new InvalidOperationException("No mission is assigned.");
            var p = _mission.PositionAt(elapsedSeconds);
            double x = p.x * _worldUnitsPerDistanceUnit;
            double y = p.y * _worldUnitsPerDistanceUnit;
            double z = p.z * _worldUnitsPerDistanceUnit;
            if (!TransferMission.Finite(x) || !TransferMission.Finite(y) || !TransferMission.Finite(z) ||
                Math.Abs(x) > float.MaxValue || Math.Abs(y) > float.MaxValue || Math.Abs(z) > float.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(elapsedSeconds), "Position exceeds Godot float precision range.");
            _missionSeconds = elapsedSeconds;
            GlobalPosition = new Vector3((float)x, (float)y, (float)z);
        }

        public override void _PhysicsProcess(double delta)
        {
            if (_mission != null)
            {
                if (_secondsPerSecond != 0)
                    SeekMission(_missionSeconds + delta * _secondsPerSecond);
                return;
            }

            if (_orbit == null) return;
            double t = Time.GetTicksMsec() / 1000.0;
            GlobalPosition = _orbit.GetPositionAtTime(t);
        }
    }
}
