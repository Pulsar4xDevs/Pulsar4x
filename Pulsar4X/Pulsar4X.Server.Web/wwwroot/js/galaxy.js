// What our faction knows of the game, kept current by the server's events (each carries the whole new state of what it is about).

import { num, seconds, time } from './format.js';
import { toConic } from './orbits.js';

const MAX_LOG = 500;

/** Snapshot to the form the UI reads: `views` by type name, and the orbit worked out once. */
export function readEntity(snapshot) {
  const views = {};
  for (const view of snapshot.Views ?? []) views[view.$type] = view;
  const orbit = views.OrbitView ?? views.NewtonMoveView?.Trajectory ?? views.NewtonSimpleMoveView?.CurrentTrajectory;
  return {
    id: snapshot.Id, factionId: snapshot.FactionId, relation: snapshot.Relation, kind: snapshot.Kind,
    name: views.NameView?.Name || views.ContactView?.Label || (views.JumpPointView ? 'Jump point' : views.GravSurveyView ? 'Anomaly' : `#${snapshot.Id}`),
    views, orbit, conic: toConic(orbit),
    // People, species and the like are entities too, but have no place on a map.
    onMap: snapshot.Kind !== 'Unknown' || ['ContactView', 'JumpPointView', 'GravSurveyView', 'ProjectileView', 'KineticSalvoView', 'BeamView'].some(v => views[v]),
  };
}

/** The system's place in the galaxy, light years, when the server sends one; null otherwise (the galaxy map then lays systems out by jumps). */
export function galacticPosition(snapshot) {
  const p = snapshot.GalacticPosition;
  return p && Number.isFinite(Number(p.X)) && Number.isFinite(Number(p.Y)) ? { x: Number(p.X), y: Number(p.Y) } : null;
}

export class Galaxy {
  constructor() {
    this.systems = new Map();
    this.fleets = [];
    this.ships = [];       // ships in no fleet
    this.faction = null;
    this.research = null;  // ResearchSnapshot: categories, techs, the tree, scientists
    this.time = null;
    this.stances = [];
    this.pause = null;
    this.pauseReceived = 0;
    this.policy = null;
    this.vote = null;
    this.voteReceived = 0;
    this.fault = null;
    this.missed = null;    // what happened while nobody played us (persistent clock)
    this.log = [];         // newest first
    this.commanders = [];  // the faction's people, and the free agents it may hire
    this.freeAgents = [];
    this.comms = null;     // the officers' messages
  }

  /** Applies one event and names the part of the UI that it changes. */
  apply(e) {
    switch (e.Type) {
      case 'TimeChanged': {
        if (!e.Time) return null;
        const at = time(e.Time.GameDateTime);
        if (e.SystemId) {
          const system = this.systems.get(e.SystemId);
          if (system) this.setClock(system, at);
          return null;
        }
        this.time = { at, running: e.Time.IsRunning, stopping: e.Time.IsStopping, step: seconds(e.Time.TickLength), every: seconds(e.Time.TickFrequency) };
        for (const system of this.systems.values()) this.setClock(system, at);
        return 'clock';
      }
      case 'PauseStatusChanged': this.pause = e.PauseStatus ?? null; this.pauseReceived = Date.now(); return 'clock';
      case 'TimePolicyChanged': this.policy = e.Policy ?? this.policy; return 'clock';
      case 'SimulationFaulted': this.fault = e.FaultReport ?? 'unknown'; return 'clock';
      case 'CaughtUp': this.missed = e.CatchUp ?? null; return 'missed';
      case 'SmConsentVote': this.vote = e.SmVote ?? null; this.voteReceived = Date.now(); return 'vote';
      case 'FleetsChanged': this.fleets = e.Fleets ?? []; this.ships = e.UnattachedShips ?? []; return 'fleets';
      case 'FactionChanged': this.faction = e.Faction ?? this.faction; return 'faction';
      case 'ResearchChanged': this.research = e.Research ?? this.research; return 'research';
      case 'StancesChanged': this.stances = e.Stances ?? []; return null;
      case 'CommandersChanged': this.commanders = e.Commanders ?? []; this.freeAgents = e.FreeAgents ?? []; return 'people';
      case 'CommsChanged': this.comms = e.Comms ?? null; return 'people';
      case 'LogEvent': {
        const lines = (e.Log ?? []).map(l => ({ ...l, at: time(l.StarDate) }));
        this.log = [...lines.reverse(), ...this.log].slice(0, MAX_LOG);
        return 'log';
      }
      case 'SystemRevealed': {
        if (!e.System) return null;
        const system = { id: e.System.SystemId, name: e.System.Name, entities: new Map(), at: galacticPosition(e.System) };
        for (const s of e.System.Entities) system.entities.set(s.Id, readEntity(s));
        this.setClock(system, time(e.System.DateTime));
        this.systems.set(system.id, system);
        return 'systems';
      }
    }

    const system = this.systems.get(e.SystemId);
    if (!system || e.EntityId == null) return null;
    if (e.Type === 'EntityRemoved' || e.Type === 'EntityHidden') return system.entities.delete(e.EntityId) ? 'entities' : null;
    if (!e.Entity) return null;
    system.entities.set(e.Entity.Id, readEntity(e.Entity));
    return 'entities';
  }

  /** The clock moves in steps. The map glides from what it shows now to the new time, over as long as the last step took. */
  setClock(system, at) {
    const now = performance.now(), c = system.clock;
    if (!c) { system.clock = { from: at, to: at, since: now, over: 1 }; return; }
    if (at === c.to) return;
    system.clock = { from: at < c.to ? at : this.shownTime(system, now), to: at, since: now, over: Math.min(1000, Math.max(30, now - c.since)) };
  }

  shownTime(system, now = performance.now()) {
    const c = system.clock;
    return c.from + (c.to - c.from) * Math.min(1, (now - c.since) / c.over);
  }

  find(id) {
    if (id == null) return null;
    for (const system of this.systems.values()) {
      const entity = system.entities.get(id);
      if (entity) return { system, entity };
    }
    return null;
  }

  systemName(id) { return this.systems.get(id)?.name ?? null; }

  factionName(id) {
    return this.stances.find(s => s.FactionId === id)?.Name ?? null;
  }

  /** Every fleet with how deep it sits in the tree, then the ships in no fleet. */
  *units() {
    function* walk(fleets, depth) {
      for (const fleet of fleets) {
        yield { type: 'fleet', depth, unit: fleet };
        for (const ship of fleet.Ships ?? []) yield { type: 'ship', depth: depth + 1, unit: ship, fleet };
        yield* walk(fleet.SubFleets ?? [], depth + 1);
      }
    }
    yield* walk(this.fleets, 0);
    for (const ship of this.ships) yield { type: 'ship', depth: 0, unit: ship };
  }

  findUnit(id) {
    for (const row of this.units()) if (row.unit.Id === id) return row;
    return null;
  }

  colonies() {
    const found = [];
    for (const system of this.systems.values())
      for (const entity of system.entities.values())
        if (entity.views.ColonyView && entity.relation === 'Owned') found.push({ system, entity });
    return found.sort((a, b) => num(b.entity.views.ColonyView.Population) - num(a.entity.views.ColonyView.Population));
  }
}

/** All the ships of a fleet and the fleets under it. */
export function shipsOf(fleet) {
  return [...(fleet.Ships ?? []), ...(fleet.SubFleets ?? []).flatMap(shipsOf)];
}
