// The order form for the chosen fleet or ship: a destination from the list, the map or the inspector, and what to do there.
// The server decides whether an order is allowed; a refusal comes back in words and is shown as it is.

import { h, render } from './dom.js';
import { distance, duration, num, speed } from './format.js';
import { shipsOf } from './galaxy.js';
import { destinations } from './panels.js';

export class OrderForm {
  /** @param {{send: (commands: object[], done: string) => void, preview: (ship: number, body: number, options: object) => Promise<object>, startPick: () => void, stopPick: () => void}} actions */
  constructor(part, galaxy, actions) {
    this.part = part;
    this.galaxy = galaxy;
    this.actions = actions;
    this.row = null;
    this.target = null;        // an entity id
    this.point = null;         // or a place on the map
    this.altitude = '';        // km above the surface; empty lets the captain choose
    this.trip = null;
    this.previewing = 0;
  }

  setUnit(row) {
    if (row?.unit.Id !== this.row?.unit.Id) { this.target = null; this.point = null; this.altitude = ''; this.trip = null; }
    this.row = row;
    this.draw();
  }

  /** The system the unit is in, where its destinations are. */
  get system() {
    if (!this.row) return null;
    return this.galaxy.systems.get(this.row.unit.SystemId) ?? this.galaxy.find(this.row.unit.Id)?.system ?? null;
  }

  canTarget(id) {
    const e = this.system?.entities.get(id);
    return !!e && (!!e.conic || !!e.views.BodyView || !!e.views.StarView || !!e.views.JumpPointView || !!e.views.GravSurveyView) && e.kind !== 'Ship';
  }

  setTarget(id) {
    const e = this.system?.entities.get(id);
    this.target = e?.views.ColonyView ? e.views.ColonyView.PlanetEntityId : id;
    this.point = null;
    this.draw();
    this.askPreview();
  }

  setPoint(at) {
    this.point = at;
    this.target = null;
    this.trip = null;
    this.draw();
  }

  /** The lead ship's own plan for the trip: how long, how much Δv, or why not. */
  async askPreview() {
    this.trip = null;
    const asked = ++this.previewing, { row, target } = this;
    const ship = row?.type === 'ship' ? row.unit.Id : row?.unit.FlagshipId ?? shipsOf(row?.unit ?? {})[0]?.Id;
    if (target == null || ship == null) return;
    const radius = this.arrivalRadius();
    const trip = await this.actions.preview(ship, target, radius ? { Periapsis: radius, Apoapsis: radius } : {}).catch(() => null);
    if (asked !== this.previewing) return;
    this.trip = trip;
    this.draw();
  }

  /** The orbit asked for, from the body's centre, or 0 to let the captain choose. */
  arrivalRadius() {
    const km = parseFloat(this.altitude), body = this.system?.entities.get(this.target);
    return km > 0 && body ? km * 1000 + (num(body.views.MassVolumeView?.RadiusMetres) || 0) : 0;
  }

  draw() {
    const { row, system } = this;
    if (!row || !system) { render(this.part, 'none', () => row && h('p', { class: 'empty' }, 'It is between systems and takes orders again when it arrives.')); return; }
    const { unit, type } = row;
    const groups = destinations(system), target = system.entities.get(this.target);
    const key = JSON.stringify([unit.Id, system.id, this.target, this.point, this.trip, unit.CommanderId, unit.Command?.FleetGoalRefusal, shipsOf(unit).map(s => s.Id), unit.CanGeoSurvey, unit.CanGravSurvey, unit.Automated,
      Object.values(groups).map(g => g.map(e => [e.id, e.name])), !!target?.views.GeoSurveyView?.IsSurveyComplete, !!target?.views.GravSurveyView?.IsSurveyComplete]);
    render(this.part, key, () => this.build(unit, type, system, groups, target));
  }

  build(unit, type, system, groups, target) {
    if (unit.Automated) return h('p', { class: 'empty' }, 'An automated ship takes no orders of its own. It follows its fleet.');
    // A fleet takes a goal only with somebody in command. Without one we give each of its ships the order.
    const alone = type === 'fleet' && !!unit.Command?.FleetGoalRefusal;
    const takers = (alone ? shipsOf(unit).filter(s => !s.Automated) : [unit]);
    const order = ($type, fields, done) => this.actions.send(takers.map(t => ({ $type, TargetEntityId: t.Id, ...fields })), done);
    const colony = target && [...system.entities.values()].find(e => e.views.ColonyView?.PlanetEntityId === target.id && e.relation === 'Owned');
    const jump = target?.views.JumpPointView, grav = target?.views.GravSurveyView, body = target && !jump && !grav;
    const name = target?.name;

    // A captain or a fleet is told where to go and plans the flight; an empty chair is flown by hand.
    const byHand = alone || (type === 'ship' && unit.CommanderId == null);
    const move = radius => order(byHand ? 'GoToBodyCommand' : 'MoveToBodyCommand', { BodyId: target.id, ArrivalPeriapsis: radius, ArrivalApoapsis: radius },
      radius ? `${unit.Name} will orbit ${name} at ${distance(parseFloat(this.altitude) * 1000)}.` : `${unit.Name} is ordered to ${name}.`);

    const options = Object.entries(groups).filter(([, list]) => list.length)
      .map(([label, list]) => h('optgroup', { label }, list.map(e => h('option', { value: e.id }, e.name))));
    const select = h('select', { id: 'order-target', 'data-key': 'target', onchange: e => e.target.value ? this.setTarget(+e.target.value) : this.setPoint(null) }, h('option', { value: '' }, this.point ? 'A point on the map' : 'Choose…'), options);
    select.value = this.target ?? '';

    return [
      h('h4', null, 'New order'),
      alone && h('p', { class: 'dim' }, 'Nobody commands this fleet, so each ship gets the order by itself.'),
      h('label', { for: 'order-target' }, 'Destination'),
      h('div', { class: 'pair' }, select, h('button', { type: 'button', 'data-key': 'pick', onclick: () => this.actions.startPick() }, 'Pick on map')),
      target && h('p', { class: this.trip && !this.trip.Feasible ? 'warn' : 'dim' }, this.tripText()),
      body && [
        h('p', { class: 'buttons' },
          h('button', { class: 'primary', 'data-key': 'move', onclick: () => move(0) }, 'Move to'),
          colony && h('button', { 'data-key': 'refuel', onclick: () => this.actions.send([{ $type: 'RefuelAtCommand', TargetEntityId: unit.Id, ColonyId: colony.id }], `${unit.Name} will refuel at ${colony.name}.`) }, 'Refuel here'),
          unit.CanGeoSurvey && target.views.GeoSurveyView && !target.views.GeoSurveyView.IsSurveyComplete
            && h('button', { 'data-key': 'geo', onclick: () => order('GeoSurveyCommand', { BodyId: target.id }, `${unit.Name} will survey ${name}.`) }, 'Survey')),
        h('label', { for: 'order-altitude' }, 'Orbit at an altitude of, km'),
        h('div', { class: 'pair' },
          h('input', { id: 'order-altitude', 'data-key': 'altitude', type: 'number', min: 1, step: 'any', value: this.altitude, oninput: e => { this.altitude = e.target.value; } }),
          h('button', { 'data-key': 'orbit', onclick: () => { const radius = this.arrivalRadius(); if (radius) { move(radius); this.askPreview(); } else this.actions.say('Give the altitude in kilometres first.', true); } }, 'Orbit')),
      ],
      jump && h('p', { class: 'buttons' },
        h('button', { class: 'primary', 'data-key': 'jump', onclick: () => order('JumpCommand', { JumpPointId: target.id }, `${unit.Name} will jump through ${name}.`) }, 'Transit'),
        h('button', { 'data-key': 'move', onclick: () => move(0) }, 'Move to')),
      grav && !jump && h('p', { class: 'buttons' },
        unit.CanGravSurvey && !grav.IsSurveyComplete && h('button', { class: 'primary', 'data-key': 'grav', onclick: () => order('GravSurveyCommand', { LocationId: target.id }, `${unit.Name} will survey ${name}.`) }, 'Survey'),
        h('button', { 'data-key': 'move', onclick: () => move(0) }, 'Move to')),
      this.point && this.buildPoint(unit, type, system),
      (unit.CanGeoSurvey || unit.CanGravSurvey) && type === 'fleet' && !alone && h('p', { class: 'buttons' },
        h('button', { 'data-key': 'all', onclick: () => order('SurveySystemCommand', {}, `${unit.Name} will survey the ${system.name} system.`) }, 'Survey the whole system')),
    ];
  }

  buildPoint(unit, type, system) {
    // A point is given to a ship as an offset from the star.
    const star = [...system.entities.values()].find(e => e.kind === 'Star');
    const at = star?.views.PositionView?.AbsolutePosition;
    if (type !== 'ship' || !at) return h('p', { class: 'warn' }, 'Only a single ship can be sent to an empty point. Choose one of the fleet’s ships, or a body.');
    if (!system.entities.get(unit.Id)?.views.WarpAbilityView) return h('p', { class: 'warn' }, 'This ship has no warp drive, so it can only be sent to a body.');
    const offset = { X: this.point.x - num(at.X), Y: this.point.y - num(at.Y), Z: 0 };
    return h('p', { class: 'buttons' }, h('button', {
      class: 'primary', 'data-key': 'point',
      onclick: () => this.actions.send([{ $type: 'WarpMoveCommand', TargetEntityId: unit.Id, DestinationId: star.id, InsertionPointRelative: offset }], `${unit.Name} will warp to the point.`),
    }, `Warp to this point, ${distance(Math.hypot(offset.X, offset.Y))} from ${star.name}`));
  }

  tripText() {
    const t = this.trip;
    if (!t) return ' ';
    if (!t.Feasible) return t.Reason || 'The lead ship cannot make this trip.';
    const parts = [t.Mode, num(t.EtaSeconds) > 0 && `arrives in ${duration(num(t.EtaSeconds))}`, num(t.DeltaV) > 0 && `uses ${speed(t.DeltaV)} of ${speed(t.Have)}`];
    return parts.filter(Boolean).join(', ');
  }
}
