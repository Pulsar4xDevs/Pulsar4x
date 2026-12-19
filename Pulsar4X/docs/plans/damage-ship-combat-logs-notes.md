# Combat in ship logs (ADA-132)

2026-12-12. Branch `damage/ship-combat-logs`, from DamageBranch `2a39f2f9c`. Done unattended; the choices below were made without asking and are open to change. Parent: [damage-replay-viewer-notes.md](damage-replay-viewer-notes.md).

Jon: "ships logs need combat actions, eg fired x missiles on target y, I think the missiles should report back to the ship too. hits on us should definitely show up, maybe with a link to the new sandsim animation for it?"

## As built

- `GameEngine/Engine/Orders/ShipCombatLog.cs` writes every combat line, through `ShipLogBook.Add` (a new entry, written even when it repeats the last line, not routine).
- Outgoing fire, `ShipLogKind.Action`, names as the shooter's faction sees them:
  - missiles, from `MissileProcessor.LaunchMissile` with the count actually launched: `Fired 4 Hornet at MCRN Donnager.`
  - beams, one pulse per fire call (`GenericBeamWeaponAtb.FireWeapon(..., WeaponState)`, new): `Fired Laser at MCRN Donnager: 5 pulses.`
  - kinetic guns, from `KineticWeaponAtb.TryFire` when a burst really leaves: `Fired 20mm Railgun at MCRN Donnager: 12 rounds.`
  - Bursts: a shot of the same weapon (or missile design) at the same target within `ShipCombatLog.BurstGap` (60 s) of the last one adds to the same line, which keeps the time the burst began. The open bursts are kept in `ShipLogDB.Bursts`, not saved; ended ones are dropped when a new burst starts. After a load the next shot starts a new line.
- Missile reports go to `MissileGuidanceDB.LaunchedById` (a submunition carries the bus's launcher id, so it reports to the ship that fired the bus), `ShipLogKind.From`, in the `NoteOutcome` style: `From <missile name> — <outcome>`. The missile name is its NameDB name for the launcher's faction (`Hornet x4` for a salvo). A launcher that is gone or invalid gets nothing. Outcomes:
  - detonation (`DamageMissileImpactSink`): `destroyed X.`, `hit X (Contact): 2 components damaged, 1 destroyed.`, `hit X (Proximity), no damage got through.`, or `detonated (Timer) 120 m from X, no damage.`; a bomb-pumped laser bystander only when it took damage;
  - submunition release: `released 4 submunition groups at X.`;
  - point defence: `shot down by point defence of X.` or `2 shot down by point defence of X, 2 still flying.`;
  - lost target: `lost its target and self-destructed.`;
  - flight time limit: `reached its flight time limit and self-destructed short of X.`;
  - terminal overshoot (the existing self-destruct: Terminal, no burn, no orders, range opening): `missed X and self-destructed.`
  - A missile still closing is never reported, burning or not.
- Hits taken: `DamageService.ResolveAndApply` writes one `ShipLogKind.Own` line per resolved batch on the ship hit, while it still exists: `Hit by a missile from MCRN Donnager (41 impacts): 3 components damaged, 1 destroyed.` or `...: no damage got through.` ResolveAndApply has a new optional `source` (the kinetic salvo passes its weapon name, the missile sink "a missile"/"missiles"); without one it reads the hits (a beam, kinetic rounds, a blast). The attacker is named only when it is the ship's own faction or the ship's faction holds a sensor contact on it.
- Replay link: `ShipLogEntry.ReplaySequence` (long, -1 for none, left out of the JSON when -1) holds the `DamageReplayRecord.Sequence` of the hit when a replay was captured (`DamageService.Record` now returns it). Projected as `ShipLogLine.ReplaySequence` (init property, default -1). Replay data is still never saved.
- UI: `ShipLogDisplay.OpenHitReplay` (`Action<int shipId, DateTime at, long sequence>`) is set by the host in `DevToolWindows.Register` to `DamageReplayWindow.OpenAt`. A line with a sequence shows a small `Replay` button when the hook is set. `OpenAt` opens the viewer and selects the record only when its sequence, target id and game time all match the line; otherwise it says "This hit replay is no longer available." (ring buffer pushed it out, or sequences restarted after a load).

## Defaults chosen

- Burst gap 60 s. One line per weapon design (or missile design) per target per burst; two guns of the same design share a line.
- Beams count pulses (one per fire call), guns count rounds, missiles count missiles.
- The firing ship gets no line for its own beam or gun hits (only the target does); missiles report back because they are separate entities in flight.
- A ship that is destroyed by the hit gets no line (its log goes with it).
- The missile report is written by the default `DamageMissileImpactSink`; another registered sink would not report detonations.
- The Replay button is shown to any player once the host has registered the hook, though the viewer is otherwise a dev tool.

## Open questions

1. Should the firing ship also get a line when its beam or gun destroys the target ("Destroyed X.")?
2. Should the destroyed ship's fleet log get the loss line instead?
3. Is 60 s the right burst gap? Railguns with a long reload will start a new line after each reload.
4. Should hits on us name the attacker's weapon (beam info does not carry the weapon name yet), and should a missile be named by design for the target?
5. Partial point defence kills can write a line each guidance tick for a big salvo under fire. Merge them like bursts?
