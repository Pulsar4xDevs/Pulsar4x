# Space combat and movement optimisation, 30 Dec 2026

We measured a fleet fight in Release: the Expanse Flashpoint scenario (seed 12345) with two extra copies of each side's task force, the sides six times further apart, stepped one second at a time for 90 seconds. 222 missiles flew, up to 138 at once. Most of the time went to damage: the DamageSim3D plugin itself, and building each ship's damage scene. Movement and sensors were a small share.

## What we changed

- We keep a ship scene's shaped hull (wrap, slopes and moulding) for its layout and use it again while every input is the same.
- We keep a ship scene's structure hash the same way, comparing every value the hash reads. If we add a value to `ShipSceneBuilder.Hash`, we must compare it in `ShipSceneCache.Hash` too.
- We keep a component zone's structure materials for its mod data while each resource's profile is unchanged.
- We speed up the hull moulding's sampling and edge lookups.
- The planet scan looks up each body and works out its signal once per pass for all of a scanner's receivers.
- A Newtonian movement pass looks up each body's sphere of influence and its children's positions once for all the movers.

The caches hang off the layout or mod data they belong to and are bounded: 8 hulls and 8 hashes per layout, 4096 zones per mod data set. The movement lookups last for one pass only.

## Results

On the fight, CPU time went from about 9.3 s to 7.1 s and allocations from about 376 MB to 250 MB. The RNG state, the missiles' tracks and the saved game came out the same before and after.

## Left for later

The DamageSim3D plugin's gas and fire refinement is now the largest cost of the fight. We could also look at `CombatOrbits.ShipsInCombat`, which walks every component of every ship each second, and at caching the missile scene's hash.
