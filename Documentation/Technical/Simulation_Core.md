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
  ordinary voyage roster remains fixed unless life cycles are enabled.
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
4. Extend the maintenance-specific autonomy model into general work assignments,
   long-term individual goals, health, and personal history.
   Extend the tested habitat life cycles into a unified campaign, housing,
   family decisions, a more realistic demographic model and expanded production chains.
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
declines otherwise. Working trust is separate from social affinity; neither represents romance.

Below 60% condition, water demand increases by 25%, conservatively rounded
to whole grams/person/day; restoration reverses that cost. Forecasts assume
current rates, not future repairs or wear. The event history records
assignment changes and threshold crossings. No external randomness is used.
These numbers are provisional game balance, not an engineering failure
probability or realistic life support model. There is no destruction state, parts inventory or injury model yet. Fatigue and
volunteer assignment apply in the managed modes described below.

The voyage scene starts in autonomous mode and permits captain orders. Tests exercise degradation, restoration, individual training,
pair identity, persistence, and step-size invariance.

## Autonomous crew behavior

Each individual has a persistent personal priority (Duty, Learning, Social or
Rest), fatigue (0–100), latest completed activity and accumulated study days.
The voyage console starts with delegated maintenance, and the captain can
override the selected team or return to delegation at any time.

At each active voyage's whole-day boundary, after consumption and morale
updates, eligible crew volunteer according to their engineering output,
priority, fatigue and the urgency of the recycler's condition. The deterministic
coordinator considers solo and paired teams, ranking their willingness with
working trust and social affinity as small modifiers. Stable ordinal IDs break
ties. No random or external AI call decides physical outcomes.

A working shift adds 25 fatigue; fatigue reduces effective engineering output
by up to half. Crew above the normal fatigue threshold will not volunteer
unless ship condition is critical, and even then the most exhausted crew
decline. Captain orders can compel work regardless of willingness. Unassigned
crew recover, study or socialize according to their priority and fatigue.
Ten study days increase engineering competency by one. Social crew choose
available companions, favor familiar ones, and gain persistent social affinity.
A friendship event is recorded when affinity first crosses ten. Unsuccessful
working pairs accumulate friction; crossing the negative trust threshold
records a conflict event. Professional trust and social affinity remain
separate dimensions.

Manual is the backward-compatible legacy mode: it retains the original
maintenance behavior without personal activity or fatigue updates. CaptainOrders
keeps the managed fatigue and personal activity rules while honoring a fixed
team. Autonomous chooses teams daily. Existing saves without the new fields
load with default priorities, no fatigue and zero social history.

All scores, thresholds and priority choices are provisional balance settings.
The model is daily and abstract, not a general-purpose cognitive agent, and
does not simulate sleep schedules, dialogue, free movement, family formation,
long-term goal changes or detailed emotions. The pair selection is intended
for a small crew; large populations will require indexed relationships and
a more scalable scheduler. The UI reports the last resolved day's activities,
not live real-time actions.

## Generational continuity

Life cycles are opt-in, with default thresholds of adulthood at 18,
retirement at 65 and scenario mortality at 85 (365-day simulation years).
A separate CrewHistoryLab scene opens a long-duration habitat with two
founders and their named child. It uses the same Simulation Core, finite
resource ledger, maintenance and autonomous crew rules, but no orbital
transfer. The ordinary Mars voyage retains its existing roster semantics.

Residents retain a permanent identity, birth timestamp, optional death
timestamp, parent references, generation index, mentor and education
history. A birth is an explicit scenario command requiring a unique ID,
one or two distinct living adult parent references and available population
capacity. Parenthood is never inferred from friendship; no autonomous
fertility or relationship-consent model is claimed. Every living resident
consumes the same provisional per-person supplies; deceased residents
consume nothing and remain in the historical roster.

At daily boundaries, age transitions resolve before maintenance. Children
and retirees cannot be assigned active maintenance. Invalidated assignments
are cleared; autonomous staffing can choose a replacement. Children aged
six or older receive mentorship when a qualified adult or retired mentor
is available. Missed sessions preserve the established mentor identity.
Every 30 mentored days raises competency by one, capped at 70 for childhood
education. The chief engineer is a standing responsibility distinct from
daily staffing. A vacancy prefers a qualified adult mentored by the
outgoing chief, then engineering skill and stable ID. Birth, maturity,
retirement, death, mentoring and succession are recorded in history.

The habitat console advances by months or years, registers named births,
shows parent/mentor links and engineering succession, and saves separately
from the voyage console. Its 38-year smoke scenario exercises three
generations, a mid-scenario save, retirement, succession and death.

These thresholds and rates are deliberately simplified game balance, not
real demographic forecasts. Births are manual, mortality is a fixed
scenario age, childhood nutrition is not specialized, housing is represented
by capacity, and the habitat starts with large finite stores rather than
a closed-loop production economy. This scene is not a real long-duration
orbital mission or a unified campaign save. No graphical playtest yet.

## Habitat economy and infrastructure

The optional economy requires life cycles and maintenance. The separate
HabitatEconomyLab scene starts four adults with finite food, water, bulk food
precursors, construction/workshop material and repair parts. Power allocation
reserves essential loads first, then honors WaterFirst, FoodFirst or
ManufacturingFirst. Module throughput scales with allocated power; one
available adult provides half the shared food/workshop operator capacity,
two provide full capacity. The most recent maintenance assignment reserves
its crew from the operator pool. This is an aggregate labor model, not an
independent job scheduler, and the recycler is automatic.

Food production converts stored precursors one-for-one into food as an
abstract material balance. Water reclamation recovers a fraction of gross
water demand, scaled by recycler condition and available power. Unrecovered
water is lost. The workshop converts finite material into repair parts.
Maintenance consumes one gram of parts per funded repair point, limited
by actual wear and missing condition. When output storage is full, conversion
is curtailed rather than consuming input and discarding output. Power
allocation is a fixed interval reservation, even when a tank is full or input
is exhausted. The energy ledger therefore tracks allocated watt-seconds,
not detailed measured appliance consumption.

The integrator advances using exact integer gram-second stocks and decimal
intermediate arithmetic. Food runway is limited by both the combined
precursor/food reserve and the conversion rate. Current-rate forecasts do
not predict future staffing, population or degradation. Supply shortages
pause advancement; changing power policy, releasing an operator or stocking
external precursors can resolve a shortage. Construction uses the same finite
material reserve as the workshop. Solar, hydroponics, recycler, workshop,
storage and housing upgrades have fixed provisional costs and capacity changes.
Housing increases the existing demographic capacity rather than introducing
a competing population authority. External stocking and resupply are explicit
scenario commands, not automatic replenishment.

This is a **partially regenerative finite-stock economy**, not a physically
closed ecological system. It does not model crop biology, carbon/nutrient
cycles, oxygen, heat, batteries, sunlight variation, actual manufacturing
recipes, construction duration, child-specific needs or consequences of
unserved essential electrical loads. Power availability and construction
rates are game abstractions. The original voyage and crew-history scenarios
remain unchanged unless economy rules are enabled.

The regression tests include ten years of operation, storage caps, conservation,
power priorities, recovery from shortages, housing and birth demand, parts
funding, invalid snapshots, and time-partition/save-load equivalence. The
production Godot economy smoke tests two years, construction, birth and
save/resume. Open res://Scenes/HabitatEconomyLab.tscn, or use its link in
the crew history console. Each laboratory has a separate save.

## Integrated campaign

The Godot project's default scene is now res://Scenes/Campaign.tscn.
The original Flight scene and three laboratories remain available for
focused experimentation. Campaign saves are independent of the old station
upgrade files and laboratory saves; no automatic migration is attempted.

CampaignState belongs to the authoritative WorldState. It contains docking
status, current/last port, ship credits, dry mass, fuel and wet-mass limits,
specific impulse and finite settlement inventories with fixed per-kilogram
prices and treasuries. The starting scenario contains Earth and Mars orbital
settlements. A trade changes both stock ledgers and both credit balances
atomically; negative quantities sell cargo, positive quantities buy it.
Trade requires docking. Ship food, water and parts storage, fuel capacity,
cargo mass, station stock and available credit are validated before commit.
Direct scenario-only supply grants are disabled in the campaign.

CampaignNavigation derives a transfer from the current simulation epoch,
the ports' circular heliocentric orbit parameters and actual ship mass.
Installed construction material remains part of wet mass. The same analytic
model provides preview and committed burns. A committed plan closes trading
immediately, even while waiting for its launch window; a completed transfer
requires explicit docking to change ports. The core's generic scheduling API
validates campaign endpoints and mass; the navigation adapter calculates and
validates analytic timing and burn budgets. It is not a security boundary
against arbitrary callers constructing synthetic schedules.

The campaign console exposes navigation, trade, production power policies,
rationing, maintenance, infrastructure, family registration and history using
one simulation instance and one save. Supply runway warnings are projections
at current production and consumption rates, not guarantees. The transfer
model assumes circular coplanar orbits, constant planned non-propellant mass
during burns, and abstract orbital rendezvous, not planetary descent.
The integer clock rounds transfer times to whole seconds. Markets do not yet
produce or consume independently, prices are static with no spread, and
there is no station construction, faction economy, rescue service, or
contract system. Shortages can strand a campaign if the player has no
remaining means of resolving them. Construction and demographic thresholds
remain provisional game balance.

The production campaign smoke test builds an upgrade, registers a child,
buys propellant, travels Earth to Mars, saves and reloads midflight, docks
and trades at Mars, and returns to Earth. It verifies persistence of the
crew, infrastructure, location and settlement stock changes. No graphical
human playtest has been performed.

## Independent settlements and contracts

New campaigns enable aggregate settlement industries at Earth (500 residents)
and Mars (200). Older saves without Industry retain their static markets.
At whole world-day boundaries, each station adds bounded daily production,
serves resident food/water and industrial demand, caps inventory at storage
capacity, and accumulates unmet demand. Shortage and recovery events are
recorded on transitions, not repeated each day. The station clock is the
same world clock as the spacecraft; a global pause or blocked ship pauses
the entire world. Production is exogenous aggregate output, not a physically
closed industrial recipe system. Population is a fixed demand parameter,
not an independently simulated individual or growing demographic roster.

Prices re-evaluate at daily boundaries based on stock relative to a target:
below half target, twice base price; at least twice target, half base price
(minimum one credit); otherwise base price. Normal sales to active markets
use the posted price less a rounded 20% discount. Trades between daily
updates do not immediately reprice. These are provisional game-balance rules.

The delivery board derives offers from remote stock below half target.
Quantities are limited to 1000 kg, deficit, available destination storage,
and rated ship commodity/mass capacity. It does not guarantee available
current cargo space, route feasibility or future stock conditions. Acceptance
locks reward and quantity and moves reward credits into escrow. At most
eight active contracts, one per destination/commodity. Delivery requires
docking at the requesting port, actual cargo, sufficient storage and a
valid deadline. Buying that commodity at the destination while its contract
is active is prohibited. An expired contract returns the escrow to the
station; a delivered contract credits the ship exactly once. The deadline is
the 730th whole world-day boundary after the acceptance day. Existing
accepted contracts can be fulfilled even if market scarcity later improves.

The campaign shows reports for both settlements and a funded delivery
board. The production smoke now accepts a Mars water contract at Earth,
saves/reloads during the transfer, delivers at Mars, trades and returns.
No autonomous inter-settlement shipping, political factions, station
population progression, technology progression, negotiation, or narrative
director is implemented. Initial populations, stock, rates, prices and
deadline are scenario parameters, not canonical setting lore.

## Settlement governance and diplomacy

New campaigns give Earth a Cooperative Council charter and Mars an
Industrial Directorate charter. These fictional institutions are provisional
scenario design, not established setting lore. Older saves without governance
keep their former industry and market behavior. Each governed port stores
public confidence (0–100), ship reputation (-100 to 100), civic policy,
and the current month's observed and pressured days.

A pressure day is a food or water shortage or essential stock below half
target. At every 30th world-day boundary, a council adopts emergency
conservation after pressure on at least half observed days; a directorate
requires three quarters. Conservation reduces resident food and water demand
by 20%, not industrial demand. It carries a small monthly confidence cost.
A complete pressure-free review with both essential reserves at least 75%
of target can restore normal policy. Sustained pressure lowers confidence;
recovery improves it. Confidence crisis begins at 35 and clears at 60,
with threshold transitions recorded rather than repeated each day.

Each pair of governed settlements has symmetric diplomatic standing.
Monthly reviews improve standing by two when neither port is pressured,
reduce it by three when only one is pressured, or by one when both are
pressured. Standing is bounded to [-100,100]; strained relations begin at
-25 and cooperative relations at +25. This is a simplified resource-tension
proxy, not a simulation of negotiation or military conflict. Arriving from
a strained partner incurs a 10% purchase surcharge. A completed delivery
raises local ship reputation by ten; expiry lowers it by eight. Reputation
at +20 or -20 changes the purchase quote by -10% or +10%, respectively.
Purchase quotes are rounded upward and cannot fall below sale prices.
The last completed leg determines the bilateral surcharge, not cargo
provenance. All ordinary exchanges use the same quote displayed by the UI;
contract rewards remain locked and funded in escrow.

The campaign displays both civic reports, diplomatic standing, ship reputation
and actual buy/sell prices. The regression scenario tests scarcity,
conservation, confidence crisis, strained relations, a tariff, a real
cargo delivery, relief, subsequent policy reversal and confidence recovery
over 780 days. The round-trip Godot smoke verifies successful delivery
reputation and persistent diplomatic records. Culture and governance are
still aggregate fixed charters; there are no elections, migration,
political actors, treaties, autonomous fleets, technology trees, or AI
Director. No graphical human playtest has been performed.

## Grounded Narrative Director

The campaign now contains an offline, deterministic narrative interpreter.
GetDirectorBrief returns a revision, simulation time, evidence facts and
prioritized encounters. It derives current supply risk, recycler condition,
approaching engineering retirement, civic stress, funded offers, active
delivery obligations and strained diplomacy from the actual state. Recent
significant history entries are explicitly labeled historical, rather than
reasserted as current conditions. Contract encounters can connect ship
inventory, supply risk and civic pressure to a real delivery request.
The templates deliberately avoid inventing dialogue, character motives,
unrecorded events or promises about future conditions.

The brief is read-only. Each choice refers to a predefined simulation
capability and is dry-run on a snapshot to verify current eligibility.
The same trial computes immediate cargo, credits, escrow, current-rate
supply runway and shortage changes for a preview. These are consequences
of the actual command, not forecasts of future world events.
ExecuteDirectorChoice accepts only the revision, encounter ID and choice ID,
regenerates the brief, validates that the choice is still available, invokes
the existing command and records a DirectorDecision event. The revision
is a SHA-256 digest of the complete serialized snapshot; changes to state
or history invalidate previous choices. It is a freshness token, not
authentication or a cryptographic trust boundary. There is no AI authority
to create currency, rewrite history or inject arbitrary game commands.

The Godot campaign presents the first twelve prioritized encounters, their
evidence and validated action buttons. It can export camelCase briefing
JSON to user://director-brief.json. The existing Node AI Director service
now exposes POST /briefing, accepts bounded JSON with explicit fact and
encounter IDs, validates evidence references and returns a deterministic
ranking of those IDs with the revision. The obsolete echo /command route
returns HTTP 410. The server does not alter world state. For example, start
the service with node servers/aidirector/index.cjs, then POST the exported
file to its configured port and save the response as director-ranking.json
in the Godot user directory. Use the campaign's Import presentation ranking
button. The core rejects stale responses, unknown/duplicate IDs and preserves
all original encounters; critical survival warnings remain first. The
interface discards imported ranking when the world changes. The game
works without the server, network or model credentials.

This is the authority and evidence layer for a future generative presenter,
not a live LLM implementation. No external model is called and there is
no automatic remote exchange or prose generation. An optional presenter
currently may reorder existing encounters only, not alter their content.
Narrative templates, salience and action catalog are provisional. The
campaign is still a management console rather than a fully graphical
roleplaying experience. Tests exercise evidence resolution, read-only
briefing, stale/forged choices, real escrow and policy decisions, export and
import validation, and the Godot round trip through Director actions.

## Persistent narrative arcs

The narrative archive is a deterministic read-only projection of the saved
world, not a separate mutable quest database. New significant history
records include optional structured subjects: crew identity, other crew
identity, settlement identity and contract identity. These references are
validated when restoring a save, including contract destination and
acceptance/resolution timestamps. Display text is never parsed to identify
participants or establish links.

Three arc families are available:

- **Crew life:** stable ID life:<crewId>, recorded birth, mentorship,
  maturity, engineering succession, retirement and death milestones.
  Parent, child, mentor and explicitly recorded succession relationships
  link life histories. A deceased resident's arc remains accessible.
- **Delivery:** stable ID delivery:<contractId>, actual acceptance and
  resolution timestamps, locked cargo/reward/deadline and developing,
  completed or failed status. Expired commitments remain in the archive.
- **Civic crisis:** stable ID civic-crisis:<opening event sequence>.
  A tagged confidence crisis opens an episode and its matching settlement's
  tagged confidence recovery closes it. Deliveries link to that episode
  only when a typed delivery event at the same settlement falls inside its
  chronological sequence window. This records temporal overlap, not proof
  that a delivery caused recovery. Other ports and later episodes are
  excluded.

Milestones reference immutable history sequence numbers when available.
For older saves with untagged history, known birth/death and contract
timestamps remain available from authoritative records; uncertain past
event links and crisis episodes are omitted instead of reconstructed from
ambiguous prose. Negative birth timestamps represent residents born before
the scenario epoch. No save schema bump or separate migration is needed.

The campaign contains an archive selector with the complete timeline for
each arc and related archive identities. Current Director encounters link
to the relevant crew, contract, civic episode or exact historical milestone.
Briefing export includes references to relevant arcs; the full archive can
be exported separately to user://narrative-arcs.json. The optional ranking
service has no authority over these links or records. Arc IDs and historical
milestones survive save/load; current summaries reflect the current state.

This is a structured historical interpretation, not generated prose, a
general causal graph or a complete narrative planner. In particular, the
simulation does not yet track which individual crew participated in a
delivery, so no personal credit is attributed. There is no automatic
family-wide story synthesis or AI-generated dialogue. The archive derives
from saved history on demand; very large histories will need indexing and
pagination. Graphical playtesting remains outstanding.

## Individual crew agency

New campaigns enable optional crew agency after life cycles and managed
maintenance. Older saves without agency retain their previous behavior.
Each resident has a persistent ambition, captain trust (-100 to 100),
experienced days, reduced-ration and overwork memories, current concern,
recovery progress, protected rest allocation and personal project progress.
Newborns begin with a learning ambition and neutral trust; they do not inherit
their parents' grievances. Personal reviews begin at adulthood.

At each world-day boundary, after maintenance, personal activities and
mentorship, agency records a reduced-ration day if at least half a world
day of actual reduced-ration exposure has accumulated. Partial-day exposure
is integrated in exact seconds and survives save/load. Three consecutive
captain-ordered shifts ending at fatigue 75 or higher raise an overwork
concern; seven consecutive reduced-ration days raise a ration concern
for residents sensitive to rationing. Overwork lowers trust by two per
qualifying day, reduced rations by one per qualifying sensitive day.
Only one concern is active at once. Seven consecutive improving days
resolve it, restoring five trust points without deleting past exposure.
Every 30 stable days restores one point of negative trust. Trust modifies
autonomous maintenance willingness by trust / 5 (integer arithmetic).

A resident with an overwork concern temporarily prioritizes rest. The
Director can offer seven protected daily rest shifts. Granting leave
releases incompatible maintenance assignments and blocks further orders,
volunteering and mentorship during the allocation. Actual protected rest
raises trust by two per day; the command itself grants no instant trust.
The player can also respond to ration concerns by restoring normal rations.
These decisions remain subject to the same simulation and revision checks
as other Director actions. Legacy manual maintenance is unavailable while
agency is enabled; captain orders and delegation remain available.

Thirty relevant voluntary activity days complete a personal project:
maintenance for Duty, study for Learning, shared leisure for Social, or
rest for Rest. Compulsory maintenance, protected rest and active grievances
do not count as personal project progress. A learning adult with at least
one completed project and engineering competency >= 80 changes ambition
to Duty. Retiring Duty residents change ambition to Social. These are
provisional behavioral rules, not a comprehensive psychology model.
Personal projects currently contribute historical milestones and ambition
development rather than a separate inventory or technology reward.

Concerns, responses, ambition changes and project milestones carry exact
crew IDs in the saved chronicle. The roster and life archive expose the
individual's trust, aspirations and experience; the Director links current
concerns to their life arc. Captain orders can still compel work except
during protected rest; there is no mutiny, freeform opinion, faction
membership, autonomous dialogue or arbitrary personal goal planner yet.
The 19-year regression verifies persistent grievances, changing ambitions,
next-generation agency and time-partition/save-load determinism.

## Collective crew agency

New campaigns enable collective agency after individual agency. Older saves
without the optional Associations array retain their previous behavior.
At each daily review, two or more living non-child residents with the same
active personal concern (overwork or reduced rations) form an association.
The association has a stable episode ID, formation date, immutable founders,
current supporters and cumulative historical participants. New supporters
may join and former supporters leave as individual concerns change.
There is at most one active association per issue. Association history uses
typed association IDs, and the narrative archive links it to participant
life histories without inventing political affiliations.

An association starts with an open petition. The captain may accept or
decline through validated Director choices. Acceptance applies real relief:
normal rations or seven protected rest shifts for eligible signatories.
The whole response is validated on an isolated snapshot before application.
Declining reduces each current signatory's captain trust by five (bounded).
The signatories are fixed at the moment of response, even if membership
subsequently changes. An accepted petition is fulfilled only when every
signatory remains alive and no longer has that concern. It becomes
unfulfilled if a signatory dies or the 30-day review window expires before
recovery. A later recovery does not rewrite a declined or failed response.
An unanswered petition is withdrawn when collective support falls below
two; a responded association closes at that threshold once any accepted
petition has reached an outcome. Renewed grievances can then form a new
episode. While an association remains active it does not issue repeat
petitions, including after a declined or unfulfilled petition.

Protected leave now excludes residents from the aggregate production
operator pool in addition to maintenance and mentorship. Relief therefore
affects actual labor and supply forecasts; it does not create resources.
The Director shows actual supporters and trust, previews the response,
and links to the association's historical arc. The campaign shows active
associations and the archive preserves closed episodes and participants.
Snapshots defensively clone all membership arrays; active supporter lists
are validated against actual concerns on restore.

This is issue-based collective action, not a full constitutional or party
system. Associations are driven by current shared grievances, not elections,
ideologies, strikes, leadership offices, collective bargaining over arbitrary
policy, or cultural inheritance. The fixed thresholds and response costs
are provisional gameplay choices. No additional automatic penalty is applied
to an unfulfilled commitment beyond the individual experience model.
The shared clock still pauses at supply shortages; relief that leaves too
few production operators can create a genuine resource constraint.

## Ship constitution and inherited institutions

New campaigns found an amendable constitution after individual and collective
agency. Older saves without the optional Constitution record remain compatible.
An active association with at least two supporters can sponsor one of two
amendments. Each proposal opens a seven-day referendum. At its closing daily
boundary every living adult or retired resident votes once, using a deterministic
experience rule: at least three overworked days supports compulsory-rest
protection; at least seven reduced-ration days supports the ration safeguard.
A strict majority of the eligible electorate ratifies the amendment. There is
no captain veto. Rejected proposals may be sponsored again after 30 days if
organized pressure persists. A referendum remains valid even if the sponsoring
association subsequently dissolves.

- Compulsory rest: captain-ordered maintenance cannot be assigned to residents
  at fatigue 75 or higher. Previously issued orders are also released when the
  limit is reached. Autonomous volunteering retains its existing fatigue and
  emergency rules; this amendment is specifically a limit on compulsory
  maintenance, not a guarantee of exclusion from aggregate production labor.
- Ration safeguard: reduced rations may be adopted only when the current-rate
  food runway calculated at normal rations is below 30 days. This permits a
  genuine food emergency exception. Daily review restores normal rations if
  that exception no longer applies. It does not wait for a vote to respond to
  an immediate shortage; water scarcity alone is not an excuse for food cuts.
  Runway remains a projection, not a guarantee of future survival.

Ratified amendments persist independently of their founding associations and
voters. Later-born residents inherit the institution; original voter records
are not rewritten. Ballots contain exact sponsor and voter identities, the
experience observed at the vote, recorded result and dates. Save validation
requires the historical adult electorate, no duplicate voters, correct result
and a recorded ratification for every active right. Snapshot copies isolate
ballot arrays. The Director presents upcoming referenda and the campaign shows
current law, vote counts and the emergency ration runway. The historical archive
links amendment episodes to their sponsoring association and participating
residents.

This is direct adult voting, not elected representative offices, negotiated
coalitions, or an unrestricted law-making language. Political preference is
a provisional deterministic model of personal experience, not a complete
ideology or cultural transmission model. Institutional inheritance is explicit;
children do not inherit political opinions. Amendments are permanent in this
slice; repeal and replacement procedures, elections, constitutional offices,
and judicial disputes remain future work.

## Research and technological capability

New campaigns enable a technology archive after the habitat economy. Older
saves lacking Research retain earlier behavior. Building a laboratory costs
50 kg of construction material. The player assigns one adult specialist
(engineering skill >= 60, fatigue below 40, no protected leave), or pauses
the project without losing progress. An explicit maintenance order takes
precedence; autonomous staffing, aggregate production and mentorship respect
the qualified researcher reservation. This is a dedicated assignment rather
than a detailed research shift or fatigue model. A reserved researcher can
remain assigned even when the lab lacks power, material or system condition;
pause the project to release them.

Research receives up to its required 200 W from surplus power after essential
systems and the ordinary production priority. Work accrues in exact seconds
only at full research power, with system condition >= 6000 basis points and
sufficient material. The workshop may consume stock beyond the remaining
material requirement of the currently powered research project; reserving
that requirement makes shared material allocation independent of step size.
Prototype material is transferred into retained construction mass, not
discarded or created. Discovery is recorded at the next daily boundary
after the required progress is reached. Research power is reserved until
the daily review even if a project has finished or lacks material, consistent
with the existing allocated-energy ledger.

Initial technology catalog (provisional game balance):
- Precision fabrication: 30 full research days, 500 g/day material, 20 kg
  installation; improves nominal workshop production by 25%.
- Advanced recycling: requires discovered precision fabrication, 60 full
  research days, 750 g/day material, 30 kg installation; adds three percentage
  points to nominal recovery efficiency (maximum 98%).

Discovery and installation are separate. Both require a functioning shared
system and installation requires an available qualified adult. Installed
benefits operate only while system condition is >= 6000 and at least one
adult with engineering >= 60 is not on protected leave. Losing the last
qualified adult through retirement, death or other unavailability suspends
benefits but does not delete discoveries or installed hardware. Restoring
expertise and system condition restores capability without rediscovery.
This is deliberately a shared-condition and qualification abstraction, not
independent laboratory wear, detailed scientific disciplines, actual physical
manufacturing recipes, or a fully simulated education/industrial economy.

The campaign exposes laboratory construction, research assignment,
pause/resume, installation, and operational status. Technology arcs use
typed project IDs and actual researcher assignment records; an assignment
does not prove individual authorship of every discovery. The Director
identifies installed but suspended capability and links to its history.
Tests cover exact progress, power and resource limits, time partitioning,
deployment, conservation, retirement-driven regression, and restoration.
The headless campaign smoke exercises discovery and installation across a
mid-project save/reload. No technology trading, independent station research,
arbitrary inventions, or live language-model research is implemented yet.

## Independent settlement research and technology licensing

New campaigns enable independent research at Earth and Mars. Each industrial
settlement has its own optional archive, research timescale and daily material
budget. Older saves without settlement research retain their previous industry
behavior. At each daily boundary, after local production and consumption,
a settlement can perform one research day or one installation activity.
Research is suspended during unmet essential food/water demand or a public
confidence emergency. At least one quarter of target material reserves must
remain after the activity. Installation also requires parts, with the same
quarter-target reserve protection. Known but uninstalled technologies are
considered for deployment before further research. The catalog prerequisite
is knowledge, not installation.

Earth uses a sixfold ship research timescale (180 and 360 research days),
spending 2 kg material per active day. Mars uses a twelvefold timescale
(360 and 720 days), spending 1 kg per day. These budgets and timescales are
provisional scenario design. Station installation requires five times the
ship's material installation cost plus parts equal to one quarter of the
ship's installation cost, in grams. These finite stocks are removed into
abstract station infrastructure. Precision fabrication increases station
parts production by 25%; advanced recycling reduces resident water demand
by 3% (after any emergency conservation). The effect begins on the next day
after installation. Station production remains exogenous; station research
does not yet model power, named scientists, skill loss or equipment wear.

Local technology licensing requires docking, a ship research archive, a
station research archive, prerequisite knowledge at the receiving party,
a funded treasury and a recipient that does not already know the technology.
The station refuses licenses during a confidence emergency or ship reputation
at -20 or lower, and only buys ship knowledge at nonnegative reputation.
The price to buy precision fabrication is 15,000 credits, or 30,000 for
advanced recycling; a station pays 10,000 or 20,000 respectively. The same
atomic command updates both treasuries and the knowledge records. Licensing
preserves partial locally completed research rather than fabricating research
days. It transfers only knowledge, not installed equipment; both recipients
must separately fund deployment. Research in progress on a newly licensed
ship technology is released. The source knowledge is retained and can be
licensed to other eligible settlements. No remote trading or repeated sale
to an already knowledgeable recipient is permitted.

License records include exact port, technology, direction, time and price.
Restore validates knowledge provenance, recipient uniqueness, chronological
ordering, valid prices and source knowledge. A station cannot be the source
of the ship's license if it obtained that same technology from the ship.
Typed history links the ship and settlement technology arcs and distinguishes
local discoveries from licensed knowledge. The campaign displays settlement
progress and local license offers; the Narrative Director exposes eligible
offers with real credit previews and revision-bound choices. The regression
suite exercises divergent rates, stock consumption, deployment, two years
of independent research, licensing in both directions, credit conservation,
political refusal, persistence and archive evidence. The production campaign
smoke buys Earth knowledge and reloads it.

This is independent aggregate research and player-mediated knowledge exchange,
not autonomous station-to-station diplomacy, patent monopolies, a technology
market simulation, or a physical research/production model. Installed station
capabilities do not regress as ship capabilities do; station demographic and
equipment models are still aggregate. All time advances on the shared clock.

## Independent freight traffic

New campaigns enable an optional autonomous freight fleet. Older saves without
Freight retain earlier behavior. At daily review an industrial settlement can
construct one permanent freight vessel using 5 tonnes of material and 500 kg
of parts, while retaining a quarter of its target reserves of those commodities.
Essential shortages and confidence emergencies prevent construction. Freighters
have a 5 tonne dry mass, 5 tonne cargo capacity, 10 tonne fuel capacity and
the same fictional 3000 s specific impulse as the player campaign.

Docked vessels review remote deficits in stable essential-first commodity
order. A shipment requires origin stock above target, a destination below
half target after accounting for incoming freight, at least 100 kg of
whole-kilogram cargo, adequate propellant, a funded destination treasury,
and no strained bilateral relationship. Existing accepted player delivery
contracts take precedence. No empty repositioning is modeled; a vessel
without a feasible shipment waits at its current port. The fleet uses a
public/common-carrier model: the current origin receives prepaid cargo
revenue at its posted price and supplies the fuel in kind, even when the
vessel is owned by another settlement. No private profit or operating
budget is modeled. Price is not guaranteed to cover fuel value.

Bookings remove actual cargo and all planned propellant from the origin.
The destination pays the origin immediately; the player's treasury is not
involved. Cargo remains aboard until the actual arrival and storage allows
unloading. A full warehouse leaves the remaining cargo aboard for daily
unloading retries. The freighter does not create or redeem a player contract.
Incoming freight reduces subsequent new delivery offers but does not alter
already accepted player contracts. The origin's treasury headroom includes
existing player reward escrow.

Freight route calculation uses the same circular, coplanar Hohmann phase
and transfer equations, sequential rocket-equation burns and whole-second
rounding as the player navigation adapter. The freighter solves the fuel
mass including the fuel's own mass; routes exceeding capacity are rejected.
The core freight calculation is separate from the Godot orbital adapter,
with a production smoke parity check for identical parameters. Departure
and arrival are exact additional boundaries on the shared simulation clock,
not rounded to daily reviews. Daily settlement consumption precedes freight
booking/unloading review; boundary arrivals are processed afterward.
A blocked player ship still pauses the shared world clock.

The campaign settlement reports expose fleet owner, current port, stage,
cargo, fuel and planned departure/arrival. The Director reports active
shipments and links to a stable vessel history covering construction,
booking, departure, arrival and complete unloading. The restore validator
checks vessel identities, route geometry and timing, fuel balance, cargo
capacity and structured history subjects. Tests cover real procurement,
mass and credit conservation, exact flight boundaries, save/reload,
time partition invariance, warehouse congestion, player contract priority,
diplomatic restrictions, lack of fuel and funding, and narrative identity.

This is an initial public freight network rather than independent merchant
firms. There is no vessel wear, named freight crew, fleet expansion beyond
one vessel per owner, commercial profitability calculation, freight
insurance, interception, cancellation, empty repositioning or physical
docking animation. Fleet hardware and consumed fuel are explicitly removed
from station stock but not simulated as separate salvageable components.
Rates, thresholds and vessel specifications are provisional scenario choices.

## Commercial freight enterprises

New campaigns enable an optional commercial layer immediately after enabling
freight, before any public hull has been constructed. Existing public freight
saves retain the prior common-carrier behavior; there is no automatic
privatization. An industrial settlement with sufficient treasury funds transfers
100,000 credits into its local enterprise at founding (scenario-configurable).
This is one-time publicly supplied capital, not newly created currency.
Each enterprise owns its own cash, construction and procurement expenditures,
earned revenue, berth fees, and liquidation proceeds. Its cash reconciles to
capital plus earned revenue and liquidation proceeds minus expenditures.

Commercial ship construction requires both the real material/parts reserves
and payment to the home settlement at its posted prices. The first hull is
funded from capital; a later hull requires positive cumulative operating
earnings (delivered revenue above procurement and berth fees), sufficient
construction stock, and cash remaining after construction of at least one
quarter of founding capital. At most two non-retired hulls and sixteen total
historical hulls are allowed per enterprise. This is a provisional bound,
not a general shipbuilding market or a full accounting depreciation model.

The prior shortage-driven booking and orbital transfer constraints still apply.
For a commercial shipment, the enterprise buys the cargo at the origin's
posted price, pays for the exact fuel rounded up to whole credits, and pays
a 100-credit origin service fee. The destination reserves the gross payment
at its own posted cargo price. Only shipments with positive immediate
transaction margin and affordable working capital are booked; the order of
candidate evaluation remains stable and essential-first, not a global
profit-optimizing route auction. The buyer's money is held in the trip until
complete unloading, including warehouse-congestion delays, and then credited
once as earned revenue. It cannot fund another purchase before receipt.
Player delivery-contract escrow is separate. All transactions preserve the
combined cash plus outstanding escrows of player, settlements and firms.

Every thirtieth simulated day a docked or mothballed hull is reviewed for a
100-credit host berth fee; no berth charge is applied while waiting for
departure, in flight, or unloading. An enterprise unable to pay attempts to
sell and dismantle the hull at the current host. Half the original material
and parts quantities become salvage stock, bought for half their current
posted value (integer rounding). Sale requires available buyer funds and
storage; otherwise the vessel becomes mothballed and cannot dispatch.
Later reviews can reactivate it if cash permits, or retry salvage. Retired
hulls persist as historical records and cannot operate. A firm without
working capital is not automatically recapitalized, and the simulation has
no debt, creditor priority, bankruptcy court, equity trading, or autonomous
private investors. Capital and construction, costs, and future proceeds are
different concepts; positive shipment margin does not guarantee full
enterprise profitability.

The campaign exposes enterprise financial ledgers and pending proceeds.
The Director reports commercial distress from actual cash and hull state.
The archive links enterprise formation to its vessels and their construction,
booking, arrival, delivery, mothballing and liquidation milestones. The
regressions test money conservation including both kinds of escrow, company
financing and affordability, save/load and exact orbital timing, profit-funded
expansion, liquidation and limited salvage, blocked warehouse revenue, and
structured enterprise/vessel history. Balance and owner records are validated
on restore. Provisional gameplay rates are deliberately documented; no
arbitrary monetary injection is required to sustain a company.

## Frontier settlement formation

New campaigns enable the optional Ceres frontier. Older saves lacking the
Frontier record keep their existing settlement registry. Ceres is modeled as
a circular coplanar heliocentric orbit at radius 413.7 million km and a
scenario-defined initial phase. It is not a trade port or selectable
navigation destination until physically founded.

At each 30-day review, the first eligible sponsor in stable ID order may
commission the single frontier expedition. A sponsor needs an operational
advanced-recycling installation, at least 20 residents, 100,000 credits,
healthy essential reserves, no actual commodity shortage or confidence
emergency, and adequate stock. The complete booking must preserve one
quarter of target stock for every commodity. The sponsor transfers four
residents, capital, five tonnes of hull material and 500 kg of hull parts,
starter stocks, and all required transit provisions and propellant.
No credit or population is generated by the booking.

The shared circular orbital planner solves the fuel mass including fuel's
own mass. Colony transport has a 5.5 tonne dry hull (material plus parts),
30 tonne cargo capacity and 30 tonne burn-fuel capacity; each settler
contributes an assumed 80 kg payload mass. The payload includes all starter
stocks and provisions for both wait and flight. Planned burns conservatively
use the loaded non-propellant mass rather than reducing it for consumed
provisions. Food and water consumption is 1 and 2 kg per resident per
started day of elapsed expedition time. The remaining supplies are derived
from elapsed time and cannot become available at a port before arrival.
Departure and arrival are exact shared-clock boundaries; the remaining
burn fuel is derived from the stage (both burns, arrival burn, or zero).

On arrival the hull is retained as abstract habitat infrastructure.
The remaining starter inventory includes 240 kg food, 480 kg water,
5 tonnes propellant, 1 tonne precursors, 2 tonnes material and 100 kg parts.
Ceres receives the four transferred residents and the full 100,000 credits.
If the commercial layer is enabled, half that capital funds the new local
enterprise, rather than injecting extra money. The outpost gains a council,
diplomatic relationships with all governed settlements, an initially empty
local research archive and aggregate production rates. Its daily output
is below gross food/water demand; it can face shortages and political
pressure like other settlements. Research is slow (20x ship timescale,
500 g material/day). The existing trade, delivery, freight, technology,
and navigation systems use the expanded registry without a special case.

The Director and campaign report the expedition, sponsor, settlers, dates,
and reserved burn fuel, and its archive preserves the commission, departure,
and founding. Snapshot validation recomputes the complete orbital/provision
plan and checks the registry and chronology. Regression coverage includes
prerequisites, funding, real stock debits, population and capital conservation
including expedition custody, exact boundaries, in-flight save/reload and
partition invariance, new governance/research/company records, and autonomous
outpost operation. The colony smoke checks dynamic destination selection.

This is one scripted frontier site with autonomous eligibility, not a
general procedural colonization network. Residents are aggregate counts,
not named migrants; there are no births or deaths at settlements, expedition
accidents, colonization competition, independent enterprise sponsorship,
additional habitat expansion, descent to the surface, or colony failure
and abandonment. Rates and requirements are provisional scenario balance.
The shared clock still stops if the player ship is blocked.

## Settlement demographics and skilled workforce

Demographics are optional per settlement. Legacy settlements without cohorts
retain their original static populations and production. New Earth and Mars
campaign stations start with their existing population totals (500 and 200)
distributed into child, working-age and retired cohorts, with housing limits
of 650 and 260 respectively. The original working population establishes a
reference staffing level for installed industry. Actual daily output is
nominal output times the lesser of actual/reference working population and
one. Births cannot create machinery by themselves. Resident food and water
demand still depends on total population, while technological research,
installation and installed technology effects require at least one skilled
working-age resident. Skill loss suspends capability without deleting knowledge.

Cohorts age by one year on the first daily review at or after each 365-day
anniversary of demographic activation; working ages are 18–64, and the
age-limit death occurs at 85. An annual healthy-reserve review permits a
deterministic birth rate of four per 100 residents aged 18–45, retaining the
fractional remainder but not births prevented by housing capacity. Any actual
essential shortage during the review period suppresses new fertility credit.
One untrained working-age resident can gain a qualification at a healthy
annual review if another trained working-age resident exists and 1 kg of
training material can be consumed above a protected reserve. There is no
training without a mentor. The model has no sex or household pairing;
fertility rates, age limit and training rate are provisional abstractions.

Essential shortages accumulate population-weighted exposure on each day of
actual unmet food or water demand. Every 120 person-days of exposure results
in one death, with older cohorts affected first and untrained residents
selected first within the cohort. This is a deterministic stress model, not
a real-world mortality estimate; shortage severity is binary and no exposure
is gained from merely low reserves. Births, deaths, and training are retained
in typed history. Population reconciles to initial residents plus births
minus deaths and emigrants. Complete depopulation preserves the settlement
registry and history but stops resident demand, industrial output, research,
new delivery offers, new freight dispatch/shipbuilding and local governance
reviews. Existing contracts, arriving freight, salvage trade, and orbital
navigation continue to reference the historical port. Bilateral standing is
frozen when either partner has no residents.

A demographic frontier sponsor must send four actual working-age adults,
one trained and three untrained, while retaining another trained adult.
Booking removes their exact age and skill counts from the sponsor, and
records emigrants. The expedition carries an immutable cohort snapshot
(age is frozen during transit in this first model). Founding transfers those
same cohorts to Ceres with a housing capacity of 12 and an independent
demographic review clock. Legacy frontier expeditions without cohort data
continue to transfer only aggregate population. Validation preserves the
founder count as the outpost's initial population rather than restricting
its later population to four. Cohort and migrant arrays are defensively
copied in saves. General voluntary migration between existing ports, housing
construction, public health, independent recovery of lost qualifications,
named residents, and recolonization of abandoned settlements remain future
work. The shared player/world clock is unchanged.

## Autonomous settlement public works

Public works are optional per demographic settlement. New campaign Earth and
Mars enable the planner, and newly founded demographic Ceres inherits it.
Older saves without a Works record retain the existing fixed infrastructure.
Every 30-day boundary a settlement with at least two working-age residents
and one qualified working-age resident reviews potential construction. Its
essential priorities compare rated daily production with normal-policy
daily demand, including installed recycling effects, not emergency-reduced
consumption. Agriculture comes before water production; if affordable,
housing and educational investment follow during healthy-reserve periods.
Housing pressure is at least 90% occupied; academy eligibility is a skilled
workforce below 10%, with one academy permitted. The planner addresses a
rated capacity deficit, not a full labor-market optimization or a forecast
of changing demographics.

The project catalog (provisional gameplay values) is:

| Project | Staffed days | Material | Parts | Installed benefit |
| --- | ---: | ---: | ---: | --- |
| Agriculture | 30 | 100 kg | 20 kg | +10 kg/day rated food output |
| Water plant | 30 | 150 kg | 30 kg | +20 kg/day rated water output |
| Housing | 60 | 200 kg | 10 kg | +8 housing spaces |
| Academy | 60 | 80 kg | 10 kg | +3 annual training places |

All construction stock is committed at the start; the project must leave
at least three quarters of target material and parts reserves. Investment
is public in-kind stock expenditure, not a monetary wage or procurement
system, and does not alter credits. One active project and at most 64
historical projects are supported per settlement. A staffed project reserves
one qualified working-age adult from normal production (rated equipment
throughput still scales to the available workforce). Research and
technology deployment pause while the construction supervisor is occupied.
The annual training review also excludes that supervisor from mentoring.
Progress is measured in staffed daily reviews and pauses if fewer than two
working adults or no qualified adult remain. Materials are not debited
again during progress or resume. Essential supply projects may proceed
during shortage; discretionary investment requires healthy reserves to start.
There is no construction cancellation, salvage, physical site plan, wage
system, building wear, or general project scheduler.

The installed benefit takes effect at completion. Agriculture and water
expansion modify rated output rather than creating stock. Housing modifies
the fertility capacity constraint. A completed academy raises annual
training capacity from one to four, still requiring unoccupied qualified
mentors, untrained candidates, a year without essential shortage and 1 kg
of material per additional qualified resident. Training is capped at four
places per available mentor. An academy cannot recreate expertise if no
qualified mentors remain. Existing plant and research capabilities retain
their original operating constraints.

Daily resolution consumes/produces supplies using the prior day's labor
allocation, resolves research and construction, reviews demographics, and
plans the next project. Thus research and colonization dates can change
when other projects consume the same material and skilled labor. The
production campaign smoke allows a bounded 1200-day opportunity for the
frontier expedition instead of requiring the old fixed 600-day schedule.

The project ledger stores the original production and housing ratings,
kind, start time, staffed days and completion time. Restore reconciles
installed capacity to completed projects and rejects invalid schedules
and overlapping work. Snapshots isolate project arrays. The Director
reports active or stalled projects with linked infrastructure and
demographic archives, and the settlement report shows recent projects and
annual training places. Regression tests cover all four project types,
material debits, production opportunity costs, research competition,
training, stalled projects, partition/save invariance and capacity
provenance. These are deliberately small deterministic abstractions rather
than full municipal planning, finance, construction, or education systems.
