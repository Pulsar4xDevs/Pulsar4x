# Recruitment

Status: direction agreed 2026-11-22 (Jon). Colony, industry, and market head *roles* (what a seated person actually does, bids, personality) remain WIP and are out of scope here. This note is about how administrators are obtained. An earlier plan, [civilian-recruitment.md](../plans/civilian-recruitment.md), shipped the candidate pool, hire command, and NPC AutoHire; this note supersedes its population floor and starting-seat rules.

Administrators should be a little hard to get: a choke on rapid colony expansion, and something the player is actively seeking. The start of the game is not that choke. Later colonies are.

## Current state (before phase 1)

Facts from the code as of 3adbb7b2, after workers became crew-style and starting populations shrank.

- **The recruit floor is 100,000 population.** `Recruitment.MinimumPopulation` is 100_000. `PoolSize` is 0 below that, 1 at the floor, then +1 per order of magnitude, capped at 5 (`MaxPoolSize`). A monthly refresh (`Refresh`, tied to the population pass) first fills the pool, then removes 0–2 unpicked candidates and adds 1–2, never a full turnover (`MaxRemoved` / `MaxAdded`).
- **Start colonies are well below that floor.** Early Tech player Earth: 8,000 people. Warp Tech Start: player Earth 8,000, Luna Concord 12,000, Mars Outpost 1,000, Ceres Depot 800. The Earth blocs are 1,000,000 and can already recruit. At roughly 10% growth a year, Earth would need decades to reach 100,000; Mars and Ceres longer. A player on Early Tech therefore never gets an industry head, and nobody can hire a market head from their own small colonies.
- **Starting seats are opt-in flags, and there is no market-head flag.** `ColonyFactory.CreateFromBlueprint` seats a city-hall chair only when `ColonyBlueprint.SeatAdministrator` is true (Ceres Depot in Warp Tech Start; Earth historically leaves it false). It seats an industry head and a market head when `ShouldSeatHeads()` is true (any NPC colony with an `OwnerFaction`; the old `SeatIndustryHead` flag was removed from the blueprint and the start files in Dec 2026). There is no `SeatMarketHead`. `Recruitment.AutoHire` (NPC factions with `FactionInfoDB.AutoHires`, which placed factions get) fills empty admin chairs, then an empty industry seat, then a lab technician if the colony has a lab and none housed. It does not fill the market seat. A player faction never auto-hires.
- **People are created like other starting civilians.** `CommanderFactory.CreateAdmin` + `CommanderFactory.Create` (random name, rank 1, `CommanderTypes.Civilian`, commissioned 10 years ago, ranked 1 year ago, a `PortraitSeed` drawn if unset). A hire from the pool copies the candidate's name and portrait. One person holds one post: city-hall chair, industry seat, or market seat.
- **City Hall crew is about 250.** The Colony Admin template has a `CrewReq` of 250 at the lowest Admin Level, plus a little for seats and Logistic Capacity. That is a large share of Ceres's 800 people, and a noticeable share of an 8,000-person Earth.
- **`FactionSpawner.SeedPeople` is 5,000.** A company spawned mid-game is founded with that many people, `SeatAdministrator` true (its `OwnerFaction` seats the heads), via `CreateFromBlueprint`.
- **`AdminSpaceProcessor.CalcEntityAdminSpace` rebuilds `CommanderSeats` from installed `AdminSpaceAtb` parts and drops existing assignments.** Installation (`AdminSpaceAtb.OnComponentInstallation`) adds seats without wiping ones already filled. The wipe is latent: it would fire if the processor ran after someone was seated. Not fixed in this plan.
- **The administrator chair still does no colony work.** Seating someone at City Hall gives no bonus and drives no bids or industry. Office space still sets the colony's hex map size, and ships share the same admin-space value for command span. The industry head runs stock-order production; the market head sets auto-prices and sells surplus. Those role designs stay WIP.

`Workforce.Civilians` is already population minus `ColonyWorkforceDB.Employed` (academy trainees have already left the population). Hires already refuse when there are no free civilians.

## Direction

1. **Start colonies come seated; the player's heads are left to the player.** At new-game start, every start colony gets its empty city-hall chairs filled for free with generated people, created the same way as existing starting civilians (portrait included). An NPC colony also gets its industry seat and market seat filled, one distinct person per post. A player colony, in every start, has both seats empty and gets two unassigned starting civilians instead, so the player can appoint them on day one (the tutorial walks it; Jon, 16 Dec 2026; `ColonyBlueprint.ShouldSeatHeads`; the old `SeatIndustryHead` flag is removed). Colonies that already define a seated person keep that person; the fill only covers empty posts. Colonies the player founds later in play (`CreateColony` / colonize) start with empty posts and need recruitment.
2. **A slow trickle from free civilians, not a 100,000 population floor.** A colony can raise candidates when it has enough unemployed residents, above a small minimum. The monthly cadence and cap of 5 stay. The pool stays small: size 1 until a much larger civilian count. Bureaucracy techs or a civilian academy may improve the trickle later; they are not in phase 1.
3. **Recruit from friendly factions.** Hire or poach from NPC blocs at good relations, for a fee or a relations cost. Their million-strong populations are the natural pool. Phase 2.
4. **Administrators travel as passengers.** Getting one to a new colony means flying them there, like any other crew, so expansion is tied to logistics. Phase 3.
5. **That trip can be a passenger haul job.** Posted on the market, so NPC or friendly freighters can deliver the administrator for a fee, and the player is not stuck flying every one. Phase 3.
6. **Later / maybe:** an occasional "experienced administrator available" event.

Softening (not decided, not in a phase yet): a free move between colonies in the same system after a short delay, or only requiring a ship for the first seating at a colony, if every reassignment by ship becomes annoying.

## Phases

### Phase 1 — start seats and the recruit floor (this change)

- In code, at blueprint colony creation (`ColonyFactory.CreateFromBlueprint`), fill every empty city-hall chair, the industry seat, and the market seat. This applies to every scenario without per-scenario JSON edits. Mid-game player colonies go through `CreateColony` and are not filled. A mid-game spawned company still goes through `CreateFromBlueprint` (and already asked for a chair and an industry head); it also gets a market head, which treats that company as a new faction's start.
- In `Recruitment`, replace the 100,000 population floor with a free-civilian floor: `Workforce.Civilians` (population − employed) must be at least 500 (`MinimumFreeCivilians`). Pool size is 1 from 500 up to (but not including) 1,000,000 free civilians (`PoolSizeSecondStep`), then +1 per order of magnitude, capped at 5. Monthly cadence unchanged. The empty-pool reason reports free civilians, not total population.

### Phase 2 — hire from friendly factions

- Candidates (or a hire action) from NPC blocs with good relations, at a fee and/or a relations cost.
- Tuning of the fee and the relations threshold is left until this phase is built.

### Phase 3 — travel and the haul job

- A hired or assigned administrator must physically travel to a colony they do not already live on, as a ship passenger, before they can sit its chair or a head post.
- The player can post that trip as a passenger haul job on the market for other factions' freighters to take.

### Later / maybe

- "Experienced administrator available" events.
- Bureaucracy techs and a civilian academy improving the trickle.
- Head-role design, as play turns up micromanagement worth automating.
- The `AdminSpaceProcessor` reseat-wipe, if it starts biting once chairs are filled at start.

## Out of scope

Personality, bids, and what the city-hall chair is *for* (see [colony-administrator.md](colony-administrator.md)). Payroll beyond the existing placeholder wage. Lab-technician sources beyond the pool that already exists. Changing City Hall's 250-crew requirement or `FactionSpawner.SeedPeople`.
