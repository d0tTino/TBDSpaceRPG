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
4. Extend the maintenance-specific crew model into general work assignments,
   relationship types, individual goals, health, and personal history.
   Introduce aging, education, retirement, birth/death and succession only once
   these consequences can be demonstrated in a small scenario.
5. Add a constrained AI Director adapter. Provide verified world facts and
   typed event IDs, allow narrative proposals, and validate mechanical effects
   through the simulation command interface. Offline deterministic templates
   must remain playable without a model or network connection.

Do not begin an expansive service architecture or procedural civilization model
before the vertical slice is tested and playable.

## Maintenance and working relationships

Assign a lead and optionally an assistant from the persistent crew roster.
Unassigned maintenance is allowed and intentionally causes wear. Each active
voyage resolves work at the next whole world-day boundary, including waiting
for departure. The daily shift resolves after consumption and morale, before
any departure/arrival at that same timestamp. Legacy saves without maintenance
data retain the earlier behavior until a maintenance program is assigned.

The water recycler has 0–10000 basis points of condition. Daily wear is 45
basis points. The lead contributes engineering competency scaled by morale
(50–100%); the assistant contributes half their output plus a small trust
modifier. Every ten assigned shifts raises engineering skill by one, capped
at 100. A pair's shared shifts and trust (-50 to +50) persist independently
of who leads. Trust improves when the team's repair output meets wear and
declines otherwise. This is a cooperative work relationship, not a general
friendship or romance model.

Below 60% condition, water demand increases by 25%, conservatively rounded
to whole grams/person/day; restoration reverses that cost. Forecasts assume
current rates, not future repairs or wear. The event history records
assignment changes and threshold crossings. No external randomness is used.
These numbers are provisional game balance, not an engineering failure
probability or realistic life support model. There is no destruction state,
parts inventory, shift fatigue, injury, or autonomous task selection yet.

The voyage scene assigns Morgan and Sana by default and permits manual
reassignment. Tests exercise degradation, restoration, individual training,
pair identity, persistence, and step-size invariance.
