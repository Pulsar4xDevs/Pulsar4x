# Fleet Survey Escort & Officer Doctrine

**Status:** All three slices built (24 Dec 2026). Section 9 says where the build differs from the sketch.  
**Area:** Fleet goals (`GoalType.SurveySystem`), escort delegation, officer skills & personality

---

## 1. Problem & Goal

When we send a mixed fleet into a new or unsecured star system with a survey order, only the survey ships currently have survey planners (`ServeyBodies`, `ScanAnomalies`). Any warships in the same fleet sit idle at the entry jump point instead of screening, escorting, or clearing targets ahead of the surveyors.

We want a fleet-level `SurveySystem` goal planner that:
1. Automatically assigns the fleet's warships to protect or scout ahead of its survey ships.
2. Weights escort assignment by how well-armed and survivable each survey ship already is.
3. Lets the Flag Officer's existing skills (`Command`, `Nav`, `Survey`) and a small set of personality/doctrine traits visibly shape *how* the fleet runs the survey.

---

## 2. How It Fits the Existing Goal System

`GoalType.SurveySystem` already exists in `GoalsDB.cs` (with no `IGoalPlanner` yet), and fleet logistics planners (`FleetFreighterPlan`, `FleetBootstrapPlan`, `FleetDeliverShipmentPlan`) already establish the pattern of a fleet goal delegating per-ship child goals to member ships.

### Fleet Role Partitioning
On each planning pass, the `SurveySystem` planner classifies the fleet's available ships by capability (derived from datablobs so custom designs work without manual tags):
- **Surveyors:** ships with geo-survey (`GeoSurveyAbilityDB`) or grav-survey capability.
- **Combatants / Escorts:** ships with weapons / fire control (`FireControlAbilityDB`) that are not acting purely as surveyors.
- **Support / Logistics:** unarmed tankers, colliers, or auxiliaries. These hold at the entry jump point (or a designated rally body) as a refuel and fallback point.

### Child Goals Issued to Member Ships
- **Surveyors** receive `ServeyBodies` or `ScanAnomalies` for their assigned target body / anomaly.
- **Close Escorts** receive an escort child goal (`Defend` targeting a specific surveyor, or a dedicated `Escort` goal) that follows the surveyor between bodies and stays within weapon/sensor cover.
- **Vanguard / Sweep Patrols** receive `Scout` or `Patrol` targeting the next body before the surveyor commits.
- **Jump-Gate Picket** (optional, when spare warships exist) holds `Defend` at the entry jump point to guard support ships and keep the exit open.

---

## 3. Weighting by Surveyor Armament & Survivability

Not every survey ship needs the same protection. A bare civilian-grade survey hull and a heavily armed survey cruiser should not get identical escort budgets.

For each surveyor, the planner computes an **escort demand weight** from its own combat capability:
- **Unarmed surveyor** (no fire control / weapons): high demand (e.g. `1.0–1.5` escorts preferred). A cautious Flag Officer will not dispatch it unescorted while warships are available.
- **Lightly armed scout/surveyor** (light weapons or point defense only): moderate demand (e.g. `0.5–1.0`). Can share an escort screen or accept a single light escort.
- **Armed survey cruiser** (substantial weapon loadout / fire control / armor): low or zero demand (e.g. `0.0–0.25`). Can survey independently or act as its own escort while dedicated warships protect softer ships, run vanguard sweeps, or hold the jump point.

Warships are allocated to surveyors in descending order of escort demand, with any surplus warships assigned to vanguard sweeps, wide screening patrols, or the entry jump-gate picket depending on officer skill and doctrine.

---

## 4. Officer Skills & Personality / Doctrine

`CommanderDB` currently tracks `Rank`, `Experience`, and five skill domains (`Command`, `Nav`, `Survey`, `Industry`, `Trade`), with no personality traits yet. Combining the existing skills with a small, readable set of personality axes gives Flag Officers distinct operational styles.

### A. Existing Skills (How Well They Execute)
- **`Command` (coordination & tactical depth):**
  - *Low `Command`:* keeps the fleet in a single slow group (one body at a time) or pairs escorts unevenly.
  - *Mid `Command`:* runs multiple independent surveyor + escort pairs cleanly and maintains a jump-gate picket when spare warships exist.
  - *High `Command` (experienced Flag Officer) + sufficient warships:* unlocks **vanguard pre-sweeps** — dispatches a larger combat patrol to sweep a target body/sector *before* the survey ship warps in. The surveyor holds at a safe staging point (or finishes the previous body) until the patrol reports the target clear, then moves in while the patrol leapfrogs to the next body.
- **`Nav` (transit pacing):** coordinates departure/arrival timing so escorts arrive with—or slightly ahead of—the surveyor rather than straggling behind in warp.
- **`Survey` (route & target priority):** prioritizes high-value bodies, habitable candidates, and jump-point anomalies first while minimizing total transit distance.

### B. Proposed Personality / Doctrine Axes (How They Choose)
A small set of 2–3 traits on `CommanderDB` (generated deterministically in `CommanderFactory`, visible in `CommanderWindow`, and reusable across other fleet/colony goals later):

1. **Caution (`Cautious` ↔ `Bold`)**
   - *Cautious:* enforces full escort ratios before splitting surveyors; prefers vanguard pre-sweeps when ship count allows; leaves a picket on the entry jump point; immediately recalls unarmed surveyors on `ContactGained` or `BeingPainted`.
   - *Bold:* fans surveyors out in parallel to finish the system quickly; accepts thinner escort coverage (especially for armed surveyors); sends warships on wider offensive patrols or moves to investigate/intercept unknown contacts.
2. **Sensor Doctrine (`Silent / EMCON` ↔ `Active`)**
   - *Silent:* enters on passive sensors and holds warships at standoff overwatch until a contact lights up.
   - *Active:* sweeps early with active sensors so threats are detected before surveyors commit to a body.
3. **Initiative (`By-the-Book` ↔ `Independent`)**
   - *By-the-Book:* pauses/holds and reports to the player on unexpected contacts.
   - *Independent:* autonomously re-tasks nearby escorts to screen, shifts surveyors away from the contact bearing, and resumes once the threat clears.

---

## 5. Combat & Enemy Intel Memory

An officer's expectations shouldn't reset to zero on every system. Both faction-level intel and the commander's own combat history should weight how much threat they expect and what escort strength they demand:

### Two Layers of Memory
- **Faction / theatre intel:** Previously observed hostile ship strength, tonnage, weapon profiles (e.g. long-range missiles vs. short-range beams), engagement ranges, and recent hostile sightings in this system or neighbouring systems (building on `GoalMemory` and sensor/combat records).
- **Officer combat memory:** Engagements this specific commander has personally fought — enemy strength faced, weapons encountered, and outcomes (clean win vs. heavy losses or forced retreat), decaying gradually over time unless reinforced.

### How Memory Weights Planning
- **Expected threat level:** An unknown system in a quiet region starts near baseline; a system bordering known hostiles or with prior ambush history raises expected threat and tightens escort rules.
- **Escort sizing & composition:** Scales the escort demand multiplier and prefers matching counters (e.g. heavier screen or point-defense coverage if prior combat saw missile-armed enemies, rather than sending a single light gunboat).
- **Personality interaction:** A *Cautious* officer who took heavy losses in a past ambush will over-insure with heavier escorts and vanguard flyby sweeps; a *Bold* officer with easy prior wins may commit faster with lighter cover until new intel proves them wrong.
- **Readable in Officer Comms:** Lets the Flag Officer explain *why* they're bringing extra muscle (*"Last contact in this sector carried long-range missiles — keeping Guardian and Sentinel on close screen before we leave the gate."*).

---

## 6. Threat Reaction & Officer Comms

Because `OfficerCommsWindow` already exists, the Flag Officer should post concise one-line doctrine notes at key moments so the player can *read* why the fleet is behaving the way it is:
- Forming task groups: *"Detaching Sentinel to escort Vigilant; Resolute surveying independently; Guardian holding the Zubenelgenubi gate."*
- Launching a vanguard sweep: *"Sending Destroyer Division 1 ahead to sweep Zubenelgenubi II before committing survey ships."*
- Reacting to a contact: *"Unknown contact on bearing 042 — pulling unarmed surveyors back to the gate, screening with Guardian and Sentinel."*

---

## 7. Suggested Phased Implementation

- **Slice 1 — Core Fleet `SurveySystem` + Escort Weighting:**
  Implement `FleetSurveySystemPlan` for `GoalType.SurveySystem`, ship-role partitioning, surveyor self-armament escort demand weighting, and basic close-escort (`Defend` surveyor) child goal. Uses existing `Command` / `Nav` / `Survey` skills only.
- **Slice 2 — Officer Personality Traits & Comms:**
  Add the 2–3 personality axes to `CommanderDB` / `CommanderFactory` / `CommanderWindow`, wire them into `FleetSurveySystemPlan` doctrine choices, and emit concise `OfficerCommsWindow` notes.
- **Slice 3 — Experienced Officer Pre-Sweep & Leapfrog:**
  Add the high-`Command` vanguard patrol pre-sweep (clear target before surveyor commits, leapfrog patrol to next target), jump-gate picket assignment, `ContactGained` / `BeingPainted` reaction policies, and combat/enemy-intel memory weighting on threat expectations.

---

## 8. Decisions (Agreed 24 Dec 2026)

1. **Personality traits on every `CommanderDB`:** Personality axes live on every commander record (not Navy-only) so the data model stays clean and we can expand them to combat fleets, patrols, and colony/market heads later.
2. **Flag Officer is the main lever:** No per-fleet doctrine override toggle — choosing the right Flag Officer for the mission is how we steer how cautious, fast, or stealthy a fleet operates.
3. **Flyby pre-sweep (with high-`Nav` slingshot chaining):** A vanguard sweep clears a body with a flyby sensor pass (no unknown/hostile contacts inside the safety radius) rather than holding a long orbit. With high `Nav` skill, the patrol can use the flyby as a slingshot maneuver and time its next warp straight toward the following target body.

4. **Combat & enemy-intel memory weights expectations:** Both faction-level intel (observed enemy strength, weapon types, prior sightings in the area) and the officer's own combat history feed into expected threat, escort sizing, and comms rationale.

---

## 9. As Built

Code: `FleetSurveySystemPlan`, `SurveyDoctrine`, `SurveyNotes` (GeoSurveys), `EscortPlan`, `SweepPlan`, `CombatIntel` (Engine/Orders), `OfficerDoctrine` (People). Tests: `FleetSurvey*Tests`.

Where we took a simpler route than the sketch:
- A sweep needs `Command` 25 or more, and chaining passes needs `Nav` 25 or more. A ship at rest (off a jump point) has no speed for a flyby, so it parks at the first body and passes the ones after. It also parks at the last one.
- Low `Command` does not hold the fleet in one slow group; it only goes without the sweep.
- Surveyors take the nearest body first. The `Survey` skill does not reorder targets by value yet.
- Bold officers press on past a contact, but do not send warships to intercept it.
- Intel remembers faction, system and weapon class, not tonnage or engagement ranges.
