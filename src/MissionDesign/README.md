# Mission Design Laboratory

An independent astrodynamics prototype for TBD Space RPG. It extends the mission-planning direction of the existing Godot orbital mechanics code without changing the engine's coordinate or time conventions.

## Run

From the repository root, run `python -m http.server 8000 --bind 127.0.0.1` and visit `http://127.0.0.1:8000/src/MissionDesign/`. No build step, Node dependencies, game engine, internet access or credentials are required. The browser loads the same ES module tested by Node.

Use the presets or specify a central gravitational parameter, two circular orbit radii, the current destination lead angle relative to the origin, specific impulse, and initial wet mass. Scrub or play the flight timeline. It starts at the calculated launch opportunity.

## Model

For coplanar circular orbits around a common body, the transfer ellipse has semimajor axis a = (r1 + r2)/2 and eccentricity e = |r2 - r1|/(r1 + r2). The half-period is pi sqrt(a³/mu). Each tangential impulse follows from the difference between circular velocity and vis-viva transfer velocity. A negative signed burn is retrograde.

The required destination lead angle is pi minus the destination's angular travel during the transfer. The next departure wait is solved using signed relative orbital angular velocity and a modulo-2pi phase difference. The synodic period is 2pi divided by the absolute relative angular velocity.

The spacecraft trajectory solves Kepler's equation via bounded bisection and rotates the resulting ellipse to the departure angle. The propellant estimate uses the ideal rocket equation with the combined absolute impulse and the specified specific impulse. The mass is initial wet mass before the first burn, not dry mass.

## Regression checks

Run `npm run test:mission` or `node tests/mission-design.test.mjs`. The dependency-free test covers reference Earth-Mars flight time, delta-v and phase, reverse transfers, launch timing, position at departure and rendezvous, synodic period, input validation, and fuel bounds.

At the default Earth-Mars parameters: approximately 258.87 days in flight, 5.594 km/s transfer delta-v, 44.34 degrees required lead angle, and 71.85 tonnes of propellant for a 100-tonne initial wet mass at 450 seconds Isp. Waiting time depends on the input phase.

## Scope and limitations

This is a simplified two-body Hohmann model, not an ephemeris or full mission optimizer. No inclination changes, eccentric planetary orbits, finite burn durations, planetary escape/capture, flybys, dry mass constraints or propellant reserves are modeled. The phase is supplied by the user, not retrieved from real planetary ephemerides. The existing C# OrbitPlanner remains unchanged; integration with the Godot simulation is a separate engineering task. This laboratory establishes a numerical reference and user-facing prototype before changing game physics.
