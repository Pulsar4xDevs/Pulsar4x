# Goals: memory and convenience

Status: **design, 2026-12-23. The open questions were settled on 2026-12-24** ([answers](#settled-questions)). Phases 1 to 7 are built; phases 4 and 6 still need a playtest. It extends [agents-and-goals.md](agents-and-goals.md) and the [AI faction goals spec](../plans/ai-faction-goals-proposal.md).

Paths are relative to `Pulsar4X/`. The statements about how things were before come from reading the code, not from a playtest. All numbers are starting values to tune.

## What we want

1. Units and factions stop repeating what just failed, and lean towards what worked.
2. A job that is easy right now gets done on the way, without starving the jobs that matter.
3. Every choice can be explained in one sentence to the player and in one line of numbers to us.

```
score = base × urgency × convenience × memory × neglect × commitment
```

Units and factions share this formula and one small memory class. They keep their separate enums (`GoalType`, `FactionGoalType`) and planners.

## What happened before (2026-12-23)

### Units

| Finding | Where |
|---|---|
| Autonomous pick is wired but does not run in a real game. Only `AgentProcessor.AssignGoal` creates a `GoalsDB`, and it sets `GivenGoal`; an idle unit with a `GivenGoal` returns before the pick. No commander is given an `AgentDB` either. | `AgentProcessor.ProcessEntityStatic` |
| A pick would happen only once. It is stored in `GivenGoal`, so once finished it looks like a finished player order. | same |
| The pick chooses a type with no target. For a survey ship the first 0.5 weight is `ExploreJP` or `SurveySystem`, which have no planner. `ServeyBodies` would fail with "Not a valid target". | `GoalWeighting.PickAutonomousTask` |
| The refuel interrupt needs a `RefuelAt` weight of 2.0. The most it reaches at Caution 1 is 0.2 × 3.5 = 0.7. If it did fire, the plan would fail with "low on fuel"; nothing refuels. | `GoalWeighting.ShouldInterruptForRefuel` and the logistics plans |
| One real refuel stop exists: a `MoveTo` goal that is short of fuel flies to one of our colonies, fills up and then plans the trip, all inside the same goal. Only `MoveTo` uses it, it always fills the tank, and it keeps a flat 15 % of the tank in reserve. | `MoveRefuelStop` |
| Caution and Greed are multiplied in twice: once in the context, once in `PersonalityMultiplier`. | `GoalWeighting` |

The goldfish loop is already possible in the **standing fleet jobs**. `SurveyStandingPlan` hands a ship the nearest unscanned rock. If that goal fails, the ship is free again, so the next recheck (about 30 minutes) hands it the same rock. `MineStandingPlan` can do the same through `MineAsteroidsPlan.NearestRock`.

### Factions

| Finding | Where |
|---|---|
| Weight is `profile.Weight(goal) × Urgency(ctx)`. It only sets the order in which goals spend the pass's commands. | `FactionAi.RunPass` |
| Urgency already mixes "how much we need it" with "can we do it now". `ExplorePlanner` returns 1 with an idle surveyor and 0.2 without. | the planners' `Urgency` |
| Only refusals teach the brain anything (`Cooldowns`, 90 days). An accepted order that fails later leaves no trace, and a failed ship counts as idle, so it can get the same order next pass. | `FactionAiContext.Issue`, `FactionAiTools.IsIdle` |
| `DefendPlanner` is urgent only while a hostile is in the system at the moment of the pass. A raid between passes is never noticed. | `FactionSituation.Threats` |
| A bloc has 2 commands a pass. One missing material can use both (the buy and the bid), leaving none for the other goals. | `EconomyPlanner.RaiseSupply` |

## 1. Memory

### Data model

One new file, `GameEngine/Engine/Orders/MemoryBook.cs`, used at both levels:

```csharp
public enum MemoryKind
{
    Unreachable, Failed, Dry, RouteClosed, GoodRoute, Danger,   // units and fleets
    Raided, ShipLost, Shortage, BuildStarved,                  // factions
}

public class MemoryEntry
{
    public MemoryKind Kind;
    public int SubjectId = -1;   // body, depot, colony, or the source of a route
    public int OtherId = -1;     // destination of a route, or the attacker's faction
    public string Text = "";     // cargo id, or a system id when there is no body to name
    public float Strength;       // 0 to 1, as it was at At
    public DateTime At;
    public int Times;            // for the text: "failed 3 times"
}
```

- `GoalsDB.Memory` (`MemoryBook?`, saved): at most **12** entries per ship or fleet.
- `FactionAiDB.Memory` (`MemoryBook?`, saved): at most **24** entries per brain.
- An entry is keyed by `(Kind, SubjectId, OtherId, Text)`. It is a plain list with a linear search: it is short, and it avoids composite dictionary keys in the JSON.
- The book stays null until something is remembered. Default-valued fields are not written, as on `ShipLogEntry`.
- `GoalsDB.Clone` must copy `Memory`. It also drops `GivenGoal` today (an open TODO in agents-and-goals); we fix both together.

No migration is needed: old saves do not have to load.

### Decay and pruning

Strength is worked out when it is read, so nothing ticks:

```
now       = Strength × 0.5 ^ (days since At / half-life)
remember  : Strength = now + gain × (1 − now);  At = today;  Times++
```

It can never pass 1. We prune on write only: entries under 0.05 go first (a full-strength entry gets there in about 4.3 half-lives), then the weakest over the cap. Ties go to the oldest entry, then the lowest key, so replays match.

| Kind | Written when | Half-life (days) | Gain | Effect |
|---|---|---|---|---|
| `Unreachable` | no route, or not enough Δv | 30 | 0.7 | blocks |
| `Failed` | any other failure at a target | 5 | 0.7 | blocks |
| `Dry` | the depot had no fuel, or the source no goods | 20 | 0.7 | blocks |
| `RouteClosed` | "listing gone", or trade refused | 20 | 0.7 | blocks |
| `GoodRoute` | a haul or trade completed | 60 | 0.3 | factor, up |
| `Danger` | the ship took a hit near this body | 60 | 0.5 | factor, down |
| `Raided` | a colony of ours was hit | 180 | 0.5 | faction priorities |
| `ShipLost` | a ship of ours was wrecked | 365 | 0.5 | faction priorities |
| `Shortage` | a colony ran short of food or water | 180 | 0.4 | faction priorities |
| `BuildStarved` | a building was given up for lack of a material | 180 | 0.5 | faction priorities |

Faction half-lives are long because a bloc thinks only every 120 days.

**Blocking.** At strength 0.5 or more, the target is left out when a unit or planner *chooses* one. A low factor would not be enough: if the bad rock is the only rock, it still wins. The first `Unreachable` blocks for about 15 days. Failing again on each retry settles at about 23 days. That is our backoff, with no retry counter.

**Clearing.** Success at a target removes its blocking entries. Taking on fuel (a completed `RefuelAt` or `BuyFuel`, or a [refuel stop](#refuelling-at-move-boundaries)) removes all of that ship's `Unreachable` entries, since more fuel changes the answer.

**Direct orders ignore memory.** If the player names a target, the ship tries it.

### Writing unit memories

There is one write point: the end of `AgentProcessor.ProcessEntityStatic`, where `ShipLogBook.NoteOutcome` already runs once per finished goal. Player cancels and replaced orders end elsewhere, so they are not remembered.

Failures are only strings today. We should not parse them. We add a cause beside the message:

```csharp
public enum FailCause { Other, Unit, Unreachable, Dry, RouteClosed }

PlanResult.Fail(string message, FailCause cause = FailCause.Other)
```

- `Unit` means the ship itself is the problem (no scanner, no berths). It is not held against the target.
- `Other` with a target becomes `Failed`, so planners can be tagged one at a time.
- `PlanResult.WithRoute` and `WithMessage` copy fields by hand and must copy the cause.
- A failed *action* has only `FailureMessage`, so it counts as `Other` for now.

`Danger` is written in `DamageService`, beside the `ShipCombatLog.NoteHitTaken` call. The subject is the body the ship orbits. We skip it when that body is the star, otherwise one skirmish would mark a whole system.

**Ship or fleet.** `Unreachable` and `Failed` depend on the ship, so they stay on it. `Dry`, `RouteClosed` and `GoodRoute` are facts about the world, so the issuing fleet (`Goal.IssuerEntityId`) gets a copy when it is in the same system. A fleet planner checks the child's book, then its own.

### Reading unit memories

| Reader | Change |
|---|---|
| `SurveyStandingPlan.NearestUnscanned`, `MineAsteroidsPlan.NearestRock` | skip blocked rocks |
| `ServeyBodyPlanner.PlanSubGoals` | skip ship and body pairs that are blocked. A player's survey order finishes the rest and reports how many bodies it skipped ([question 3](#settled-questions)) |
| `TradePlan` and `FreighterPlan` `TryChooseRoute`, `FleetParcel` | skip blocked routes; apply the memory factor to the rest |
| `MoveRefuelStop.Candidates` | skip `Dry` depots |

The memory factor for a candidate that is not blocked:

```
memory = clamp(1 + 0.25 × GoodRoute − 0.8 × Danger, 0.2, 1.25)
```

`GoodRoute` is weak on purpose. It should break ties, not hold a ship on a route after the price has moved.

### Faction memory

At the start of `FactionAi.RunPass`, before `Survive`, the brain reads its own `FactionInfoDB.EventLog` for events dated since its last look:

| Event | Test | Memory |
|---|---|---|
| `TargetHit`, `TargetDestroyed` | `TargetFactionId` is us, the target is a colony | `Raided`, with the shooter's faction |
| `ShipWrecked` | `FactionId` is us | `ShipLost`, at the wreck's parent body, or its system if the wreck is gone |
| `SupplyShortage`, `PopulationStarved` | `FactionId` is us | `Shortage` |

We read the log rather than subscribe to `EventManager`, because combat events are published from system threads. The brain already runs on the simulation thread after every system has stepped. Events from parallel systems can arrive in any order, so we group by memory key first and count **one** memory per key per pass. A 200-round burst is one raid.

`BuildStarved` is written where `EconomyPlanner.Continue` gives a building up.

The brain does not copy what its ships learned. `ExplorePlanner`, `ProspectPlanner` and `SurvivePlanner.Feed` already look at the ship they are about to send, so they check its book.

`Cooldowns` stay as they are: "this exact command was refused, do not send it before this date". Memory is "this went badly, prefer something else".

### How memory changes a faction's priorities

`m` is the strongest matching entry, 0 to 1. The profile stays the character of the faction; memory only bends it.

| Memory | Change |
|---|---|
| `Raided`, `ShipLost` | `Defend` urgency is at least 0.6 × m with no threat in sight. An idle armed ship is stationed at the raided colony. Only trouble at or near a colony of our own counts, and only while no armed ship of ours stands there. |
| `Raided`, `ShipLost` | `Explore`, `Expand` and `Prospect` multiply candidates at that body by 1 − 0.8 × m |
| `Shortage` | the food and water target (`FoodWaterDays`) for that colony rises by up to 50 %, so `Survive` and the farm option act earlier |
| `BuildStarved` | `EconomyPlanner.Choose` tries designs that need that material last |

The rules that do not scale with `m` (the guard ship, and "tries last") hold while `m` is at least 0.25.

Defence stays defence. No stance changes and no attacks (decision Q11 of the AI spec).

## 2. Urgency × convenience

### The factors

| Factor | Meaning | Range |
|---|---|---|
| `base` | role, orders and personality (each trait applied once) | 0 to about 1 |
| `urgency` | how badly it is needed; ignores how easy it is | 0 to 3 |
| `convenience` | how easy it is right now; ignores need | 0.25 to 1.5 |
| `memory` | how it went lately | 0.2 to 1.25 |
| `neglect` | how often it was wanted and passed over | 1 and up |
| `commitment` | already doing it | 1 or 1.25 |

`CapabilityModifiers` keeps its one job: −1 means impossible, and the type is not scored. Convenience never reaches 0, so "far" and "impossible" stay different.

### Units: score offers, not types

Convenience needs a target, so the agent has to compare concrete jobs. `IGoalPlanner` gets a second method with a default body, as `Cancel` has:

```csharp
/// <summary>The best job of this type this unit could start now, or false.</summary>
bool TryOffer(Entity unit, DateTime at, out GoalOffer offer) { offer = default; return false; }

public readonly record struct GoalOffer(Goal Goal, double Hours, double FuelShare);
```

The `Goal` comes back with its target or route filled in. A type with no offer cannot win, which fixes the pick with no target and the pick with no planner. `Trade`, `Freighter`, `Passengers`, `RefuelAt` and `ServeyBodies` come first. The first three already have the search in their route choosers. `RefuelAt` finds only a fleet tanker by itself today, so its offer reuses `MoveRefuelStop.Candidates`, which also knows our own colonies.

```
cost        = Hours / 120 + FuelShare / 0.5
convenience = 0.25 + 1.25 / (1 + cost)
```

`Hours` is the whole job, including the wait for a window. `FuelShare` is the Δv needed over the Δv aboard, 0 for warp. `MoveOption` already has both (`EtaSeconds`, `DeltaV`). `TravelTime` is cheaper but works only for warp ships.

| Job | cost | convenience |
|---|---|---|
| already alongside | 0 | 1.50 |
| 5 days by warp | 1 | 0.88 |
| 5 days, and all the fuel aboard | 3 | 0.56 |
| 200-day transfer | 40 | 0.28 |

`MovePlanner.Evaluate` is expensive, so each planner shortlists at most 8 candidates by straight-line distance first, as `MoveRefuelStop.MaxCandidates` does.

Rules that keep the offers sensible (`Engine/Orders/OwnWork.cs`):

- A self-chosen job is **one trip** or one body. Then the captain looks again; with nothing to do, once a day.
- A captain surveys only bodies within 0.2 AU, the neighborhood a survey fleet works, and none that another of our ships is on.
- With more than half a tank, `RefuelAt` is offered only alongside a depot. Otherwise an idle ship with no other work would cross the system to add a few percent.
- A job must leave the ship a way out: enough Δv for another leg like the last one, or fuel to be had where the job ends. Otherwise two ordinary hauls leave a freighter in low Earth orbit with an empty tank.
- A trade the captain chose buys only what the buyer still wants. A `Trade` order fills the hold, as before.
- A ship whose fleet order is still open waits for the fleet's next share.
- The haul of a trade is an estimate until the ship is at the source: a transfer cannot be planned from there yet.

**Example.** An idle freighter has a 5-day warp haul: 0.40 × 1 × 0.88 = **0.35**. Its tank is at 30 %, so refuel urgency is 1.5.

- Depot in the same orbit: 0.20 × 1.5 × 1.50 = **0.45**. It tops up first, then hauls.
- Depot 20 days away (convenience 0.5): 0.20 × 1.5 × 0.50 = **0.15**. It hauls.
- Same orbit, tank at 40 % (urgency 1.0): **0.30**. It hauls.

No special rule for "opportunistic refuelling" is needed. The same holds for surveying a nearby moon. These scores only order the choices of an *idle* ship. Whether a ship has the fuel for a trip is a separate question, answered next.

### Refuelling at move boundaries

We do not refuel at a percentage of the tank. A ship in Newtonian flight cannot turn aside halfway through a transfer, and the same tank fraction is plenty for one leg and hopeless for another. So a ship decides about fuel only at a **move boundary**: before it departs on a leg, and after it arrives. The numbers come from the leg.

**What the leg needs.** With `dry` the mass without usable fuel but *with* the cargo (including cargo about to be loaded), and `ve` the exhaust velocity:

```
fuel(Δv) = dry × (e^(Δv / ve) − 1)
need     = fuel(leg Δv × 1.10)
```

The 10 % margin is on the Δv of the leg, not on the tank. A warp leg needs no reaction mass and never stops.

**How much to take.** Fuel carried to the destination costs fuel to carry: 1 kg there takes `e^(leg Δv / ve)` kg here.

| Destination | We leave with |
|---|---|
| has plenty of our fuel, and it costs no more there than `price here × e^(leg Δv / ve)` | just `need`: a partial load, which saves the reaction mass that would haul the rest |
| has no fuel, too little, or dearer fuel | enough to get there and back. If we have to load at all, we fill the tank |

Our own warehouses and a fleet tanker cost 0. A market we may trade with costs its ask. So between two of our own colonies a ship takes only what the leg needs, and before flying to a dear market it fills up at home.

| Boundary | Rule |
|---|---|
| Before departing, alongside fuel | Load what the table says. At a cargo pickup it loads beside the cargo (`FuelTopOff`), counting the mass of the cargo |
| Before departing, away from fuel | Stop only if the fuel aboard does not cover the leg and its margin, and a stop would fix that: fly to a source we *can* reach, load there, then plan the leg again from there |
| After arriving | A `MoveTo` order that ends beside our own fuel fills the tank, since the next leg is not known. So does a ship unloading beside our own fuel (`FuelTopOff`). Every other order decides at its next departure, when the leg is known |

A detour picks the source with the lowest total cost: the fuel burnt to get there, at the lowest market price we see, plus the price of the fuel we take on. A `Dry` depot is skipped. A fleet-mate gives fuel only when the leg is not covered, so ships do not drain each other to top up. A departure window the player picked is not put off for fuel the leg does not need. At a cargo pickup, a ship whose next leg is a warp or a jump still fills up: that costs no time, and it has no leg to count from.

**The order is never swapped out.** The stop is part of the order's own plan, as in `MoveRefuelStop` today: each finished step plans the same goal again from where the ship now is. The order keeps its id, a fleet still sees its child working, and there is nothing to restore. The ship log names each stop, and the captain reports a detour in Officer Comms. If no fuel can be reached, the ship flies the leg if it can. If it cannot, the order fails and says how much Δv it lacked.

### Factions: readiness

`IFactionGoalPlanner` gets `double Readiness(FactionAiContext ctx)`, and `Urgency` goes back to meaning need only.

| Readiness | Meaning | Examples |
|---|---|---|
| 1.25 | can finish the step this pass | every material in the warehouse and the site idle; an idle captained surveyor |
| 1.0 | can start it now | site idle, materials for sale; a yard that can build the ship and `Spendable` cash |
| 0.5 | something is in the way | site busy; every suitable ship is out |
| 0.25 | nothing useful to do yet | no yard, no design, runway under `BuildRunwayMonths` |

`Survive` stays a gate that runs first. It gets no readiness.

### Starvation

- **Units.** `GoalsDB.PassedOver` counts, per `GoalType`, how many decisions in a row that type had an offer and lost. `neglect = 1 + 0.25 × count`. It resets when the job is chosen.
- **Factions.** `FactionAiDB.PassedOver` counts passes where a goal wanted a turn and the command budget ran out first. The formula is the same. It resets when the planner runs with commands left.

We count decisions, not ticks, so the recheck interval does not matter. There is no cap: a cap lets a small base weight lose forever. With everything else equal to Economy at 1.0, a bloc's Research (0.6) gets first call after 3 passes, and Explore (0.2) after 17, about 5.5 years. That suits a slow bureaucracy.

Because `neglect` is uncapped, **survival cannot be just another score**. A job is offered only if the ship can fly its next leg, directly or with a refuel stop, and can come away again from where the job ends. A ship therefore cannot choose its way into being stranded, whatever the scores say, and no separate fuel gate is needed.

### Thrashing

1. **Rechecks do not re-decide.** The 30-minute recheck only looks after the job in hand. A full comparison happens when the unit is idle or a self-chosen job reaches a step boundary (the `boundary` branch in `AgentProcessor`).
2. **Commitment.** The current self-chosen job scores × 1.25, so a rival must be clearly better. Keeping the job is not a new decision: only a job that is taken up adds to the others' neglect. At its work site the ship finishes.
3. **Cargo aboard locks the job.** A ship that has loaded finishes the delivery. A refuel stop on the way is part of the delivery.
4. **Given orders are never compared.** A refuel stop is a step inside the order, not a rival to it ([question 2](#settled-questions)).

### The record of a decision

Each decision leaves a small `GoalChoice` on the goal: the six factors, the score, and the runner-up's name and score.

```
RefuelAt Ceres Depot 0.45 = base 0.20 × urgency 1.50 × ease 1.50 × memory 1.00 × neglect 1.00 × commit 1.00 | next: Freighter 0.35
```

The player's sentence is built from the factor furthest from 1 (the largest `|ln factor|`), plus the runner-up when it is close. `base` is left out: it is what the unit is like, the same every time, so it is the reason only when no other factor stands out. Text and numbers come from the same record, so they cannot disagree.

## 3. Telling the player why

`Goal.Message` cannot carry the reason, because planners overwrite it with route text. We add `GoalSnapshot.Why`, filled in `GameProjector.ProjectGoals`. `OrdersView` is already projected to the owner only.

| Surface | What it shows |
|---|---|
| Ship and fleet status: `FleetWindow.NowLine`, `FleetWindow.RowInfo`, the `EntityCard` state line | the tooltip gains the reason: "Refuelling first: Ceres Depot is alongside and the tank is at 30 %." |
| Same tooltips, when something is blocked | "Skipping Ellie: could not reach it, 2 tries. Will try again about 14 March." The date follows from the decay. |
| Ship log (`ShipLogBook`, `ShipLogKind.Own`) | one line per changed decision: "Chose the Luna run over Mars: it paid off twice lately." |
| Officer Comms (`FactionComms.PostFromCaptain`, `CommsCategory.Event`) | only what the player can act on; see below |
| Dev tools: `AgentDebugDisplay`, `FactionAiWindow` | the full number line, the memory book with current strengths, the passed-over counts |

**Officer Comms stays rare.** `OfficerCommsWindow` opens itself for tutorial and alert messages only, so `Event` does not interrupt. We post when:

- a target fails for the third time: "We have tried Ellie three times and cannot make the burn. I would like a tanker or a different rock.";
- a ship detours for fuel on a given order, and when it lacks the fuel and cannot find any;
- a ship has nothing left to do because everything is blocked.

The limit is one message per unit per 30 days. The dedupe key includes the month, because `FactionComms.Post` never repeats a key that is still in the inbox.

**Other factions.** Decision Q8 of the AI spec says AI decisions show only in the dev panel and the SpaceMaster log. The plan respects that: the reasons go into `FactionAiDecision.Reason` and `FactionAiWindow`. We keep Q8 as it is ([question 4](#settled-questions)).

## 4. Phases

Each phase builds, passes its tests and is useful alone. Phases 1 and 2 fix the loop that can happen today.

### Phase 1: the memory book
- **Files:** new `Engine/Orders/MemoryBook.cs`; `Engine/Orders/GoalsDB.cs` (`Memory`, `Clone`).
- **Tests:** new `MemoryBookTests`: half-life; repeats never pass 1; cap and prune order; an empty book stays null. In `SaveRoundTripTests`: memory and `GivenGoal` survive a save and a clone.

### Phase 2: units remember
- **Files:** `AgentProcessor.cs` (`FailCause`, the write point); `SurveyStandingPlan.cs`, `GeoServeyPlanners.cs`, `MineAsteroidsPlan.cs`, `TradePlan.cs`, `FreighterPlan.cs`, `FleetParcel.cs`, `MarketRun.cs`, `StoragePlanners.cs`, `MoveRefuelStop.cs`; `DamageService.cs` (`Danger`).
- **Tests:** new `GoalMemoryTests`: a standing survey fleet whose nearest rock is unreachable takes the next one, and retries the first after the block fades; success clears a block; a full tank clears `Unreachable`; a direct order ignores memory; a cancel writes nothing; a player's survey order skips an unreachable body, surveys the rest and says how many it skipped. `CeresStandingJobTests` still passes.

### Phase 3: the record and the reason
- **Files:** `GoalWeighting.cs` (named factors, each trait once); new `Engine/Orders/GoalChoice.cs`; `Pulsar4X.Api/Snapshots.cs`; `GameProjector.cs`; `FleetWindow.cs`, `FleetWindow.Shell.cs`, `EntityCard.cs`; `AgentDebugDisplay.cs`. Delete the unused `AgentProcessor.RecalculateEffectiveGoals` and its helpers.
- **Tests:** new `GoalChoiceTests`: the product equals the score; the sentence names the dominant factor; another faction never receives `Why`. `AutonomousTradeTests`, `TradePlannerTests` and `PassengerMigrationGoalTests` still pass.

### Phase 4: offers, convenience and self-chosen work
- **Settled by:** question 1.
- **Files:** `AgentProcessor.cs` (`TryOffer`, `Goal.SelfChosen`, idle wake, commitment, cargo lock); `GoalWeighting.cs`; the five planners above; `GoalsDB.cs` (`PassedOver`, the initiative switch); `FactionAiTools.IsIdle` (a self-chosen job counts as idle, or the brain could no longer command its own ships); `Commands.cs`, `CommandTranslator.cs`, `CommandGate.cs` and `FleetWindow.cs` for the switch.
- **Tests:** new `GoalConvenienceTests`: the three freighter cases above; a far job wins within a bounded number of decisions; two near-equal jobs do not alternate over 100 rechecks; a loaded ship delivers; a ship finishes one job and picks another; a cancelled self-chosen job stays cancelled.

### Phase 5: refuelling at move boundaries
- **Settled by:** question 2. This replaces TODO item 5 in agents-and-goals: nothing is interrupted and nothing needs resuming, because the stop is part of the order.
- **Files:** new `Movement/LegFuel.cs` (the rocket equation and the "how much to take" table, no entities); `MoveRefuelStop.cs` (the leg rule instead of the 15 % reserve, partial loads, market sources, prices, `Dry` depots); every planner that flies a leg (`MoveToPlanners.cs`, `MarketRun.cs`, `MoveGoodsPlan.cs`, `DeliverShipmentPlan.cs`, `PassengerPlan.cs`, `JumpRoute.cs`, `GeoServeyPlanners.cs`, `GravServeyPlanners.cs`, `MineAsteroidsPlan.cs`); `FuelTopOff.cs`. Delete `GoalWeighting.ShouldInterruptForRefuel` and the "low on fuel" failures.
- **Tests:** new `LegFuelTests`: need grows with cargo mass; plenty at the destination gives a partial load; none or dearer fuel there gives a full tank. New `RefuelStopTests`: a leg the ship cannot make goes by way of fuel, and the same goal id then flies the trip; the fleet order neither completes nor fails during the stop; with no reachable fuel the order says so; a warp leg never stops. The refuel tests in `PlaytestMovementTests` still pass, reworded for the margin.
- **Left alone:** the Ceres standing fleets top up between jobs through `BuyFuelPlan.Consider`, which has its own low-tank test. That is an idle top-up at the depot, not a decision about a leg. We can fold it in later.

### Phase 6: faction memory, readiness and neglect
- **Settled by:** question 5. A raid stations idle armed ships; it orders no warships.
- **Files:** `FactionAiDB.cs` (`Memory`, `PassedOver`, last look, copy constructor); new `Factions/Ai/FactionMemory.cs`; `FactionAi.cs`; every `IFactionGoalPlanner`; `FactionAiWindow.cs`.
- **Tests:** new `FactionAiMemoryTests`: a raid between passes raises `Defend`; a burst counts once; a shortage raises that colony's target and then fades; Research gets a turn within the expected passes. `FactionAiTests` still passes (it pins the `FactionGoalType` names and bars `GoalType` from `FactionAiDB`). `ReplayDeterminismTests` still passes. We compare a one-year run before and after, for growth and pass cost.

### Phase 7: Officer Comms
- **Files:** new `Comms/CaptainReports.cs` (reports wait here, because units plan on several threads, and go out after the step); `CommsBriefings.cs`, `GoalMemory.cs`, `OwnWork.cs`, `AgentProcessor.cs`, `MoveRefuelStop.cs`; `Game.cs`, `MasterTimePulse.cs` and `EngineGameServer.cs` send them. No foreign faction lines (question 4).
- **Tests:** in `OfficerCommsTests`: the third failure posts once; the 30-day limit holds; computer factions get no messages.

### Cost and risk
- **Save size:** an entry should be about 200 bytes of raw JSON (an estimate; phase 1 measures it). The worst case is then about 2.5 KB per unit and 5 KB per faction, and most books stay empty.
- **Determinism:** entries are saved, there is no randomness, and ties break on ids. Unit memory is written on the unit's own system thread.
- **Balance:** phases 4 and 6 change what NPCs do. Those two need a playtest, not only tests.

### Not in this design
Warship orders after a raid, reasons for rival factions shown to players, memories attached to a person rather than a ship, sharing memories between factions, new military goals, price finding, and colony administrator personality (see [colony-administrator.md](colony-administrator.md)).

## Settled questions

Settled on 2026-12-24.

1. **Which ships may choose their own work?** A "Captain's initiative" switch on each captained ship, off for player ships and on for NPC ships. The brain sets it with the same command the player uses, which keeps decision Q1 of the AI spec.

2. **May a ship leave a player's order to refuel?** Yes, at a move boundary, and never because of a tank percentage. A ship decides before it departs (for example beside a cargo pickup) and after it arrives (if there is fuel there). The decision uses the Δv the leg needs with its cargo aboard plus a margin, whether the destination has fuel, and what fuel costs at each end. It may load only part of a tank when the destination has plenty of fuel or cheaper fuel, which saves the reaction mass that would carry the rest. It may make a refuel stop before a leg it could not otherwise fly; the order then carries on, and the captain reports the stop. See [Refuelling at move boundaries](#refuelling-at-move-boundaries).

3. **What does a player's survey order do about a body no ship can reach?** It skips the body, finishes the rest, and completes with "2 bodies skipped: could not reach them".

4. **Should players see why another faction acts?** No. We keep Q8: a computer faction's reasons show only in the dev panel and the SpaceMaster log.

5. **May raids change what a faction builds?** Not yet. In phase 6 a raid stations idle armed ships. Warship build orders wait for a later pass, once we have watched a few raids.
