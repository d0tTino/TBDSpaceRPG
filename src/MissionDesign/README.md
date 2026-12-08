# Mission Design Laboratory

An astrodynamics prototype and reference implementation for TBD Space RPG. The Godot orbital mechanics layer now implements the same transfer model.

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

This is a simplified two-body Hohmann model, not an ephemeris or full mission optimizer. No inclination changes, eccentric planetary orbits, finite burn durations, planetary escape/capture, flybys, dry mass constraints or propellant reserves are modeled. The phase is supplied by the user, not retrieved from real planetary ephemerides. The C# planner accepts circular XY-plane orbits around a shared central body only. It requires equal gravitational parameters, but callers must ensure the bodies really share the same center and epoch. The browser is a reference implementation, not a direct Godot UI. The separate Godot voyage scene now connects the orbital model to the deterministic Simulation Core; the original flight scene remains the default.

## Godot mission integration

```csharp
var mission = new OrbitPlanner().PlanMission(origin, destination, epochSeconds);
follower.SetMission(mission, simulationSecondsPerSecond: 86400,
    worldUnitsPerDistanceUnit: 1.0 / 149597870.7);
```

This example assumes source orbit radii are in kilometers and uses one world unit
per astronomical unit, with one simulation day per real second. Do not use that
scale for differently configured orbits. The mission follower must be in the
scene tree, and other bodies must use the same time origin, rate and scale.

The planner captures source orbital phases at the specified epoch. The mission
is immutable and exposes its waiting, in-flight and arrived stages, departure
and arrival impulses, flight time and next launch opportunity. Its position
coasts with the origin before launch, follows the transfer ellipse during
flight, and coasts with the destination after rendezvous. The compatibility
`PlanTransfer` method returns an orbit with time zero at departure, not at
the planning epoch.

For a shared simulation clock, pass zero as the simulation rate and call
`SeekMission(elapsedSeconds)` from that clock. The elapsed time is relative to
the planning epoch, not wall-clock time. For a fuel estimate in kilograms with
source orbits in kilometers, use `mission.PropellantMass(wetMassKg, ispSeconds, 1000)`.
The standalone orbital API returns an ideal estimate; MissionSimulation converts the two burns to integer grams and the Simulation Core deducts each burn at its scheduled boundary.

The shared Kepler orbit implementation now uses the focus-relative ellipse
coordinates and a bounded anomaly solver. This changes previously incorrect
eccentric orbit positions. Only elliptic orbits are supported.

Godot regression coverage lives in
`Godot.Tests/test/src/TransferMissionTests.cs`. Run `npm run test:godot` with
the repository's Godot executable and .NET SDK available. The browser
reference values serve as cross-language regression targets.

## Play the voyage

Build the actual Godot project, then open the separate voyage scene:

```sh
dotnet build Godot/TBDSpaceRPG.csproj
godot --path Godot res://Scenes/VoyageLab.tscn
```

Use the installed Godot .NET executable (or the repository's downloaded
`./godot/godot`). Configure the starting stores, mass, specific impulse and
planetary phase, and start an expedition. Advance one day, thirty days or to
the next mission boundary. The clock stops if supplies cannot support another
whole simulation second. The orbital plot and history derive from the same
saved simulation state.

Save and load use a separate versioned file in Godot's user directory.
The debug supply grant is deliberately not a real station economy; it permits
testing recovery from resource shortages. Starting a new expedition replaces
the in-memory state, not the saved file.

The first six named crew members and their birth times are persistent data,
not yet autonomous characters. Consumption rates are provisional gameplay
assumptions; no recycling, spoilage, life-support engineering, dry-mass model,
or crew health consequences are implemented. Fuel estimates hold non-propellant
mass constant for burn planning, even though food and water stocks change.
The UI is a separate acceptance-test scene, not a replacement for the main
flight scene.

Run the engine-independent regression executable with
`dotnet run --project csharp/SimulationCore.Tests/SimulationCore.Tests.csproj`.
The Godot test suite also includes an end-to-end transfer/snapshot test.
