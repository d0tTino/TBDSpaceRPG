# Simulation Core

## Authority and scope

The runtime is Godot-first, but the game rules live in an engine-independent
.NET 8 project. The initial vertical slice uses the Simulation Core as the
single owner of simulation time, crew roster, food, water, propellant, voyage
stage and typed historical events. Godot presents the state and invokes commands.
MCP and telemetry must not create competing authorities over world state.

The latest narrative design calls for continuous time and optional acceleration;
older chapter-based specifications are historical design input, not a requirement
for a second time system.

## Contract

- Simulation time is an integer number of seconds since the scenario epoch.
- Food and water use integer gram-seconds to preserve fractional grams while
  advancing any number of seconds. Propellant is stored in integer grams.
- Commands validate before mutating state. AdvanceTo stops at shortages and
  processes exact mission boundaries. Equal commands with different advance
  step sizes yield the same final state and ordered history.
- Crew identities are stable IDs with a name, role and birth timestamp. The
  current roster is fixed during a scenario; there is no birth/death model yet.
- Normal and reduced food rations are explicit player commands. Reduced rations
  lower food consumption by 25% (rounded conservatively to whole grams/person/day).
  Each individual has a fixed-point morale score and a configurable ration stress
  rate. Normal rations restore one morale point per day; reduced rations drain
  the configured points per day, bounded at zero. These are provisional game
  balance rules, not a medical or nutritional model. Water consumption is unchanged.
  Forecasts report the limiting supply, seconds to exhaustion and projected
  food/water balances at arrival under current rates. Changing rations is recorded
  in the history, and both the policy and morale survive save/resume.
- The save is a versioned JSON snapshot, replaced via a temporary sibling file.
  Invalid or incompatible saves produce an error, not a silent new game.
  The recorded history is an audit history, not a complete replayable command
  log; no claim of event sourcing is made.
- MissionSimulation derives rounded schedules and burn budgets from the analytic
  C# transfer model. The persisted parameters allow reconstruction and schedule
  verification when loading. The plotted positions use the continuous transfer
  model mapped to integer-clock intervals.

## Next milestones and gates

1. Required: build the production Godot project, pass standalone simulation and
   headless Godot tests, launch the separate voyage scene. Optional Unity asset
   authoring must not block the Godot-first CI.
2. Consolidate the legacy station save and the voyage save into one authoritative
   campaign model. Add a station inventory and explicit transfer transactions,
   then remove the debug resource grant from normal gameplay.
3. Generalize the scheduler beyond a single voyage. Add deterministic recurring
   systems, same-timestamp ordering, player decisions, and a documented random
   stream for reproducible failures. Advance time to the next meaningful event.
4. Extend individual crew condition beyond morale to skills, relationships, tasks and history.
   Introduce aging, education, retirement, birth/death and succession only once
   these consequences can be demonstrated in a small scenario.
5. Add a constrained AI Director adapter. Provide verified world facts and
   typed event IDs, allow narrative proposals, and validate mechanical effects
   through the simulation command interface. Offline deterministic templates
   must remain playable without a model or network connection.

Do not begin an expansive service architecture or procedural civilization model
before the vertical slice is tested and playable.
