// Ordnance, and ground forces.
// Ordnance (warheads, missile engines, fuel, guidance and seekers) are component templates that mount in a missile: the Design
// window shows them in a component designer of their own (isOrdnance). The ground designer makes unit designs from the parts
// the faction has (previewGroundDesign, SaveGroundDesignCommand) and ground kit (weapons and engines) from its templates
// (previewGroundKit, SaveGroundKitCommand), the same queries and commands as the desktop ground designers.

import { h, facts, table } from '../dom.js';
import { count } from '../format.js';
import { Ground3d } from './ground-3d.js';

const MISSILE_MOUNT = 1 << 5;   // ComponentMountFlags.Missile

/** A template for missiles: it mounts in one (warheads, missile engines and boosters, guidance suites). Its mounts say so, as the
 * desktop's design filter reads them, not its ComponentType: the warheads are of type "Weapon", as the ship guns are. MountFlags
 * comes as the flag names ("ShipComponent, Missile") or, from an older server, as the number. */
export function isOrdnance(template) {
  const flags = template?.MountFlags;
  if (typeof flags === 'number') return (flags & MISSILE_MOUNT) !== 0;
  return String(flags ?? '').split(',').some(f => f.trim() === 'Missile');
}

const KINDS = ['PoweredFrame', 'PowerPack', 'Actuators', 'PoweredShell', 'WornArmour', 'Crew', 'Engine', 'FuelTank', 'PowerSupply', 'RunningGear', 'Lift', 'Propulsion', 'Gun', 'WeaponMount', 'Cargo', 'Sensor', 'Equipment', 'LifeSupport'];
const KIND_NAMES = { WornArmour: 'Worn armour', RunningGear: 'Running gear', PoweredFrame: 'Powered frame', PowerPack: 'Power pack', PoweredShell: 'Powered shell', LifeSupport: 'Life support',
  WeaponMount: 'Weapon mount', FuelTank: 'Fuel tank', PowerSupply: 'Power supply' };
const ONLY_POWERED = ['PoweredFrame', 'PowerPack', 'Actuators', 'PoweredShell', 'LifeSupport', 'WeaponMount'];
const CLASSES = ['Soldier', 'Power armour', 'Vehicle', 'Aircraft'];
const HINTS = { Soldier: 'worn armour and a weapon', 'Power armour': 'a frame, a power pack, actuators and a weapon', Vehicle: 'a crew, an engine with its fuel or power, and running gear', Aircraft: 'a crew, lift, an engine with its fuel or power, and what pushes it along' };
/** The armour of a hull: what a plate looks to, and its field in the GroundCustomHullSpec. */
const PLATES = [['Front', 'FrontMm'], ['Sides', 'SidesMm'], ['Rear', 'RearMm'], ['Roof', 'RoofMm'], ['Belly', 'BellyMm']];
const NEEDS_RESEARCH = ' (needs research)';

const isPerson = kind => kind === 'Soldier' || kind === 'Power armour';
const classOf = design => design.PowerArmour ? 'Power armour' : design.Species ? 'Soldier' : design.Flies ? 'Aircraft' : 'Vehicle';

/** A unit has room for one of these two, and not for both (the desktop's GroundPartRules.Rivals). */
function rivals(kind, a, b) {
  if (a.Id === b.Id || a.Kind !== b.Kind) return false;
  // A person has one in the hands, and power armour one on a mount beside it; a vehicle one main gun and one machine gun. An aircraft has several.
  if (a.Kind === 'Gun') return kind === 'Aircraft' ? false : kind === 'Vehicle' ? a.Secondary === b.Secondary : a.ForSoldiers === b.ForSoldiers;
  if (a.Kind === 'PoweredShell') return a.Covers.some(c => b.Covers.includes(c));
  return ONLY_POWERED.includes(a.Kind);
}

/** Stats by section. What belongs under another stat folds out of that. */
function statTable(stats) {
  if (!stats?.length) return null;
  const title = s => s.Title || s.Name, place = s => s.Place || s.Section, sections = new Map(), under = new Map();
  const own = stats.filter(s => !s.Under || !stats.some(o => !o.Under && title(o) === s.Under));
  for (const s of stats) if (!own.includes(s) && !s.Repeats) { if (!under.has(s.Under)) under.set(s.Under, []); under.get(s.Under).push(s); }
  for (const s of own) { if (!sections.has(place(s))) sections.set(place(s), []); sections.get(place(s)).push(s); }
  const value = s => h('dd', { class: s.Warns ? 'warn' : null }, s.Value);
  return [...sections].map(([section, rows]) => h('div', null, section ? h('h4', null, section) : null,
    h('dl', { class: 'facts' }, rows.map(r => {
      const more = [...(r.Brief && r.Brief !== r.Value ? [r] : []), ...(under.get(title(r)) ?? [])];
      return [h('dt', { title: r.Tip || null }, title(r)), !more.length ? value(r)
        : h('dd', { class: r.Warns ? 'warn' : null }, h('details', { 'data-key': `stat:${section}:${title(r)}` }, h('summary', null, r.Brief || r.Value),
          h('dl', { class: 'facts' }, more.map(m => [h('dt', { title: m.Tip || null }, m.Name), value(m)]))))];
    }))));
}

const lockOf = (p, value, reached = () => true) => p.Locks?.find(l => reached(l) && (l.Option != null ? value === l.Option : value > l.Over));
/** Why a value cannot be built yet, and whether it cannot even be set. */
const lockedAt = (p, value) => lockOf(p, value)?.Reason ?? '';
const outOfSightAt = (p, value) => !!lockOf(p, value, l => !l.InSight);

function goods(map, names) {
  const rows = Object.entries(map ?? {}).filter(([, kg]) => kg > 0).sort((a, b) => b[1] - a[1]);
  return rows.length ? [h('h4', null, 'What it takes to build'), table(['Good', 'kg'], rows.map(([id, kg]) => [names?.[id] ?? id, count(kg)]))] : null;
}

export class GroundDesigner {
  constructor(ctx) {
    this.ctx = ctx;
    this.forces = null;           // GroundForcesView
    this.mode = 'unit';
    this.unit = this.newUnit('Soldier');
    this.unitStats = null;
    this.kit = { name: 'New kit', template: null, values: {} };
    this.kitStats = null;
    this.filter = '';
    this.asked = 0;
    this.view3d = new Ground3d();
    this.element = h('div', { class: 'dz-designer dz-ground' });
  }

  async shown() {
    try { this.forces = await this.ctx.request('groundForces'); } catch (e) { this.ctx.say(e.message, true); }
    // One that was begun before the lists were here gets its species.
    if (!this.unit.parts.length) this.unit = { ...this.newUnit(this.unit.kind), name: this.unit.name };
    this.draw();
    if (this.unit.parts.length) this.previewUnit();
  }

  designsChanged() { /* ground designs are not in the component event; reopened on shown() */ }

  /** An empty one of a class. `picked` are the guns whose ammunition the player has set: any other gets its standard load. */
  newUnit(kind) {
    const person = isPerson(kind), steel = this.forces?.HullMaterials ?? [], best = kind === 'Aircraft' ? 'aluminium' : 'armour-steel';
    const material = !steel.length || steel.some(m => m.Item1 === best && !m.Item3) ? best : 'steel';
    return { kind, name: `New ${kind.toLowerCase()}`, species: person ? this.unit?.species || this.forces?.Species?.[0]?.Item1 || '' : '', members: 1, parts: [], fittings: {}, picked: [],
      hull: person ? null : { Material: material, ...(kind === 'Aircraft' ? Object.fromEntries(PLATES.map(([, field]) => [field, 0])) : {}) } };
  }

  /** A saved design on the table, under its own name to change it or as the start of another one. */
  openUnit(design, name) {
    // What was called a chassis is wrapped round the parts now, and is no part any more.
    const chassis = new Set(this.forces.Components.filter(c => c.Kind === 'Hull').map(c => c.Id));
    this.unit = { kind: classOf(design), name, species: design.Species, members: design.Members, parts: design.Components.filter(id => !chassis.has(id)), picked: [],
      fittings: structuredClone(design.Fittings ?? {}), hull: design.Species ? null : structuredClone(design.CustomHull ?? {}) };
    this.unitStats = null;
    this.mode = 'unit';
    this.draw();
    this.previewUnit();
  }

  spec() {
    const u = this.unit, count = id => u.parts.filter(p => p === id).length;
    const spec = { Name: u.name.trim(), Species: u.species, Components: u.parts, Members: Math.max(1, u.members | 0), AmmoPickedFor: u.picked,
      Fittings: Object.fromEntries(Object.entries(u.fittings).filter(([id, values]) => count(id) && Object.keys(values).length)) };
    // The places of parts that were taken off go with them. A set of tracks has two.
    const sets = id => (this.fittingOf(this.part(id))?.InSets ? 2 : 1) * count(id);
    if (u.hull) spec.CustomHull = { ...u.hull, Places: (u.hull.Places ?? []).filter(p => p.Number <= sets(p.Component)) };
    return spec;
  }

  async previewUnit() {
    const mine = ++this.asked;
    try {
      const stats = await this.ctx.request('previewGroundDesign', { Design: this.spec() });
      if (mine === this.asked) { this.unitStats = stats; this.draw(); }
    } catch (e) { this.ctx.say(e.message, true); }
  }

  async previewKit() {
    if (!this.kit.template) return;
    const mine = ++this.asked;
    try {
      const stats = await this.ctx.request('previewGroundKit', { Kit: { Name: this.kit.name.trim(), Template: this.kit.template, Values: this.kit.values } });
      if (mine === this.asked) { this.kitStats = stats; this.draw(); }
    } catch (e) { this.ctx.say(e.message, true); }
  }

  async run(command, done) {
    const result = await this.ctx.command(command);
    if (result?.Accepted) { this.ctx.say(done); await this.shown(); }
    else this.ctx.say(result?.RejectionReason || 'The server refused.', true);
  }

  draw() {
    const focused = this.element.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    const open = new Map([...this.element.querySelectorAll('details[data-key]')].map(d => [d.dataset.key, d.open]));
    const modes = h('div', { class: 'dz-kinds' }, [['unit', 'Unit designer'], ['kit', 'Kit designer'], ['saved', 'Saved designs']].map(([id, name]) =>
      h('button', { 'aria-pressed': String(id === this.mode), onclick: () => { this.mode = id; this.draw(); } }, name)));
    const body = !this.forces ? h('p', { class: 'empty' }, 'Asking the server…')
      : this.forces.Reason && !this.forces.Components?.length ? h('p', { class: 'empty' }, this.forces.Reason)
      : this.mode === 'unit' ? this.unitForm() : this.mode === 'kit' ? this.kitForm() : this.saved();
    this.element.replaceChildren(modes, body);
    for (const d of this.element.querySelectorAll('details[data-key]')) if (open.has(d.dataset.key)) d.open = open.get(d.dataset.key);
    if (this.forces && this.mode === 'unit') this.view3d.update(this);
    if (focused) this.element.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
  }

  // ---- Units ----

  part(id) { return this.forces.Components.find(c => c.Id === id); }

  /** It is for a soldier, for power armour, or for a vehicle or an aircraft, as what is on the table is. */
  fits(c) {
    const { kind } = this.unit;
    if (kind === 'Power armour') return c.ForPowerArmour;
    if (c.ForSoldiers !== isPerson(kind) || ONLY_POWERED.includes(c.Kind)) return false;
    const air = ['Jet', 'Turboshaft', 'Rocket'].includes(c.Drive);
    return kind === 'Vehicle' ? c.Kind !== 'Lift' && !(c.Kind === 'Engine' && air) && !(c.Kind === 'Propulsion' && !c.ForWater)
      : kind !== 'Aircraft' || c.Kind !== 'RunningGear' && !(c.Kind === 'Propulsion' && c.ForWater);
  }

  fittingOf(c) { return c?.Fitting ? this.forces.Fittings.find(f => f.Id === c.Fitting) : null; }

  /** What a soldier puts on goes over the rest, and takes the place of what there can be only one of. */
  add(c) {
    const u = this.unit;
    u.parts = [c.Id, ...u.parts.filter(id => { const p = this.part(id); return !p || !rivals(u.kind, p, c); })];
    this.dropLostAmmo();
  }

  /** The ammunition of a gun goes with it. */
  dropLostAmmo() {
    const u = this.unit, guns = u.parts.map(id => this.part(id)).filter(c => c?.Kind === 'Gun'), fired = new Set(guns.flatMap(c => c.Ammunition));
    u.parts = u.parts.filter(id => !this.part(id)?.ComesWithGun || fired.has(id));
    u.picked = u.picked.filter(id => u.parts.includes(id));
  }

  canAdd(c) {
    const u = this.unit, has = u.parts.filter(id => id === c.Id).length, most = this.fittingOf(c)?.Most;
    if (most != null && has >= most) return false;
    // What is worn or held is there once, but supplies add up.
    return !has || !(['WornArmour', 'Gun', 'Equipment'].includes(c.Kind) && !c.SupplyPoints) && !ONLY_POWERED.includes(c.Kind);
  }

  unitForm() {
    const u = this.unit, f = this.forces, needle = this.filter.toLowerCase(), person = isPerson(u.kind);
    const offered = f.Components.filter(c => !c.Deleted && !c.Superseded && !c.OutOfSight && !c.ComesWithGun && (this.fits(c) || u.parts.includes(c.Id)) && (!c.Obsolete || u.parts.includes(c.Id)) && `${c.Name} ${KIND_NAMES[c.Kind] ?? c.Kind}`.toLowerCase().includes(needle));
    const byKind = KINDS.map(k => [k, offered.filter(c => c.Kind === k).sort((a, b) => a.MassKg - b.MassKg)]).filter(([, list]) => list.length);
    const changed = () => { this.draw(); clearTimeout(this.wait); this.wait = setTimeout(() => this.previewUnit(), 150); };
    const s = this.unitStats, own = f.Designs.find(d => d.Yours && !d.Deleted && d.Name === u.name.trim());
    const table_ = [...new Set(u.parts)].map(id => ({ id, part: this.part(id), count: u.parts.filter(p => p === id).length })).filter(t => !t.part?.ComesWithGun);
    const obsolete = table_.filter(t => t.part?.Obsolete).map(t => t.part.Name);
    return h('div', { class: 'dz-columns' },
      h('div', { class: 'dz-pick' },
        h('input', { type: 'search', placeholder: 'Find a part', 'aria-label': 'Find a part', value: this.filter, 'data-key': 'gfilter',
          oninput: e => { this.filter = e.target.value; this.draw(); } }),
        h('div', { class: 'dz-list' }, byKind.map(([kind, list]) => h('details', { open: true, 'data-key': `kind:${kind}` }, h('summary', null, KIND_NAMES[kind] ?? kind),
          h('ul', null, list.map(c => h('li', null, h('button', { title: [c.Text, c.Locked].filter(Boolean).join('\n'), 'data-key': `add:${c.Id}`, disabled: !this.canAdd(c), onclick: () => { this.add(c); changed(); } },
            '+ ', c.Name, h('span', { class: 'dim' }, ` ${count(c.MassKg)} kg${c.WornOn ? `, ${c.WornOn.toLowerCase()}` : ''}${c.Locked ? NEEDS_RESEARCH : ''}`))))))))),
      h('div', { class: 'dz-form' },
        h('div', { class: 'dz-kinds' }, CLASSES.map(kind => h('button', { 'aria-pressed': String(kind === u.kind), 'data-key': `class:${kind}`, title: 'Begins a new design of this class',
          onclick: () => { if (kind !== u.kind && (!u.parts.length || confirm('Begin a new design? What is on the table is lost.'))) { this.unit = this.newUnit(kind); this.unitStats = null; this.draw(); } } }, kind))),
        h('label', { for: 'dz-gname' }, 'Unit name'),
        h('input', { id: 'dz-gname', 'data-key': 'gname', maxlength: 64, value: u.name, oninput: e => { u.name = e.target.value; }, onchange: () => this.draw() }),
        this.view3d.mount(),
        person ? h('div', { class: 'dz-field' }, h('label', { for: 'dz-species' }, 'Species'),
          h('select', { id: 'dz-species', 'data-key': 'species', onchange: e => { u.species = e.target.value; changed(); } },
            (f.Species ?? []).map(sp => { const o = h('option', { value: sp.Item1 }, sp.Item2); o.selected = sp.Item1 === u.species; return o; }))) : null,
        h('div', { class: 'dz-field' }, h('label', { for: 'dz-members', title: 'A group of so many of it is saved with it' }, 'How many in its group'),
          h('input', { id: 'dz-members', type: 'number', min: 1, step: 1, value: u.members, 'data-key': 'members',
            onchange: e => { u.members = Math.max(1, Math.round(+e.target.value) || 1); changed(); } })),
        h('h4', null, 'Parts'),
        table_.length ? h('ol', { class: 'dz-parts' }, table_.map(t => this.partRow(t, changed)))
          : h('p', { class: 'empty' }, `Add parts from the list. ${u.kind === 'Aircraft' ? 'An aircraft' : u.kind === 'Power armour' ? 'Power armour' : `A ${u.kind.toLowerCase()}`} needs ${HINTS[u.kind]}.`),
        this.ammunition(s, changed), this.armour(changed),
        s?.Problem ? h('p', { class: 'bad' }, s.Problem) : null,
        s?.NeedsResearch && s.NeedsResearch !== s.Problem ? h('p', { class: 'warn' }, `${s.NeedsResearch} It can be saved, and raised once that is researched.`) : null,
        obsolete.length ? h('p', { class: 'warn' }, `Obsolete: ${obsolete.join(', ')}.`) : null,
        h('p', { class: 'dz-actions' },
          h('button', { class: 'primary', disabled: !u.parts.length || !!s?.Problem || !u.name.trim(), title: own ? `Replaces our ${own.Name}. Armies that have it keep the old one.` : null,
            onclick: () => this.run({ $type: 'SaveGroundDesignCommand', TargetEntityId: this.ctx.factionId(), Design: this.spec() }, `${u.name.trim()} is saved.`) }, own ? 'Save changes' : 'Save unit'),
          h('button', { onclick: () => { this.unit = this.newUnit(u.kind); this.unitStats = null; this.draw(); } }, 'Start again'))),
      h('div', { class: 'dz-stats' }, h('h3', null, 'The unit'),
        s ? [facts([['People', count(s.People)], ['Kit', `${count(s.KitKg)} kg`], ['Load', s.AmmoRoom || null]]), statTable(s.Stats),
          s.Mobility?.Going?.length ? h('details', { 'data-key': 'going' }, h('summary', null, 'Over the ground'), h('p', { class: 'dim' }, s.Mobility.Note), facts(s.Mobility.Going.map(g => [g.Ground, `${Math.round(100 * g.Share)}%`]))) : null,
          goods(s.Goods, f.GoodNames)]
          : h('p', { class: 'empty' }, 'Its stats show here.')));
  }

  /** A part of the unit, how many there are of it, and what can be set on it. */
  partRow({ id, part, count: number }, changed) {
    const u = this.unit, fitting = this.fittingOf(part), fitted = this.unitStats?.Fitted?.find(x => x.Id === id);
    const take = () => {
      u.parts.splice(u.parts.indexOf(id), 1);
      // What only the last one had goes with it.
      for (const key of Object.keys(u.fittings[id] ?? {})) if (+key.split('.')[1] >= number) delete u.fittings[id][key];
      this.dropLostAmmo();
      changed();
    };
    const several = fitting?.CountName && fitting.Most > 1;
    return h('li', null, h('span', null, part?.Name ?? id, number > 1 ? ` × ${number}` : '', h('span', { class: 'dim' }, ` ${KIND_NAMES[part?.Kind] ?? part?.Kind ?? ''}${fitted?.Text ? `, ${fitted.Text}` : ''}${part?.Locked ? NEEDS_RESEARCH : ''}`),
      fitting ? h('details', { 'data-key': `fit:${id}` }, h('summary', null, 'Adjust'), h('p', { class: 'dim' }, fitting.Description),
        several ? h('div', { class: 'dz-field', title: fitting.CountText || null }, h('label', { for: `n:${id}` }, fitting.CountName),
          h('input', { type: 'number', id: `n:${id}`, 'data-key': `n:${id}`, min: 1, max: fitting.Most, step: 1, value: number, onchange: e => {
            const wanted = Math.min(fitting.Most, Math.max(1, Math.round(+e.target.value) || 1));
            u.parts = [...Array(wanted).fill(id), ...u.parts.filter(p => p !== id)];
            changed();
          } })) : null,
        fitting.InSets ? Array.from({ length: number }, (_, i) => [number > 1 ? h('h4', null, `Set ${i + 1}`) : null, this.adjustments(part, fitting, changed, i + 1)]) : this.adjustments(part, fitting, changed)) : null),
    part && this.canAdd(part) ? h('button', { 'aria-label': `One more ${part.Name}`, 'data-key': `more:${id}`, onclick: () => { this.add(part); changed(); } }, '+') : null,
    h('button', { 'aria-label': `Take off ${part?.Name ?? id}`, 'data-key': `less:${id}`, onclick: take }, '×'));
  }

  /** What is set on a part for this unit. What is as it comes is not kept; a value here goes for all of its kind, or with a number for that set of tracks alone. */
  adjustments(part, fitting, changed, number = 0) {
    const u = this.unit, set = u.fittings[part.Id] ?? {};
    const properties = fitting.Properties.map(p => ({ ...p, Default: part.TemplateValues?.[p.Id] ?? p.Default }));
    const put = (p, v) => {
      const values = u.fittings[part.Id] ??= {};
      if (number) {
        if (v !== (values[p.Id] ?? p.Default)) values[`${p.Id}.${number}`] = v; else delete values[`${p.Id}.${number}`];
        if (!Object.keys(values).length) delete u.fittings[part.Id];
        return;
      }
      for (const key of Object.keys(values)) if (key === p.Id || key.startsWith(`${p.Id}.`)) delete values[key];
      if (v !== p.Default) values[p.Id] = v;
      if (!Object.keys(values).length) delete u.fittings[part.Id];
    };
    if (number) {
      const its = Object.fromEntries(properties.map(p => [p.Id, set[`${p.Id}.${number}`] ?? set[p.Id] ?? p.Default]));
      return [properties.map(p => this.kitControl(p, { values: its }, changed, `f:${part.Id}:${number}`, v => put(p, v))),
        properties.some(p => its[p.Id] !== p.Default) ? h('button', { onclick: () => { properties.forEach(p => put(p, p.Default)); changed(); } }, 'As it comes') : null];
    }
    return [fitting.Presets?.length ? this.presets(`fp:${part.Id}`, fitting, preset => { properties.forEach((p, i) => put(p, preset.Values[p.Id] ?? fitting.Properties[i].Default)); changed(); }) : null,
      properties.map(p => this.kitControl(p, { values: set }, changed, `f:${part.Id}`, v => put(p, v), Object.keys(set).some(key => key.startsWith(`${p.Id}.`)))),
      Object.keys(set).length ? h('button', { onclick: () => { delete u.fittings[part.Id]; changed(); } }, 'As it comes') : null];
  }

  ammunition(s, changed) {
    if (!s?.Ammo?.length) return null;
    const u = this.unit;
    return h('details', { open: true, 'data-key': 'ammo' }, h('summary', null, 'Ammunition'), s.Ammo.map(gun => h('div', null, h('p', { class: 'dim' }, gun.GunName),
      gun.Packs.map(pack => h('div', { class: 'dz-field' }, h('label', { for: `a:${pack.Id}` }, pack.Name, h('span', { class: 'dim' }, ` ${pack.RoundsEach} rounds, ${count(pack.MassKg)} kg`)),
        h('input', { type: 'number', id: `a:${pack.Id}`, 'data-key': `a:${pack.Id}`, min: 0, max: Math.max(pack.Most, pack.Count), step: 1, value: pack.Count, onchange: e => {
          const wanted = Math.max(0, Math.round(+e.target.value) || 0), packs = new Set(gun.Packs.map(p => p.Id));
          u.parts = [...u.parts.filter(id => !packs.has(id)), ...gun.Packs.flatMap(p => Array(p.Id === pack.Id ? wanted : p.Count).fill(p.Id))];
          if (!u.picked.includes(gun.GunId)) u.picked.push(gun.GunId);
          changed();
        } }))))));
  }

  /** The hull that is wrapped round the parts of a vehicle or an aircraft. */
  armour(changed) {
    const { hull } = this.unit;
    if (!hull) return null;
    const usual = { FrontMm: 60, SidesMm: 30, RearMm: 25, RoofMm: 15, BellyMm: 15 }, material = hull.Material ?? 'armour-steel';
    return h('details', { 'data-key': 'armour' }, h('summary', null, 'Armour of the hull'),
      h('div', { class: 'dz-field' }, h('label', { for: 'dz-steel' }, 'Material'), h('select', { id: 'dz-steel', 'data-key': 'steel', onchange: e => { hull.Material = e.target.value; changed(); } },
        this.forces.HullMaterials.filter(m => !m.Item4 || m.Item1 === material).map(m => { const o = h('option', { value: m.Item1, title: m.Item3 || null }, m.Item2 + (m.Item3 ? NEEDS_RESEARCH : '')); o.selected = m.Item1 === material; return o; }))),
      PLATES.map(([name, field]) => h('div', { class: 'dz-field' }, h('label', { for: `h:${field}` }, `${name} (mm)`),
        h('input', { type: 'number', id: `h:${field}`, 'data-key': `h:${field}`, min: 0, max: 400, step: 0.5, value: hull[field] ?? usual[field], onchange: e => { hull[field] = Math.min(400, Math.max(0, +e.target.value || 0)); changed(); } }))),
      h('div', { class: 'dz-field' }, h('label', { for: 'h:slope' }, 'Slope of the front (°)'),
        h('input', { type: 'number', id: 'h:slope', 'data-key': 'h:slope', min: 0, max: 65, step: 1, value: hull.FrontSlopeDeg ?? 50, onchange: e => { hull.FrontSlopeDeg = Math.min(65, Math.max(0, +e.target.value || 0)); changed(); } })));
  }

  // ---- Kit ----

  kitForm() {
    const f = this.forces, k = this.kit;
    const template = f.KitTemplates?.find(t => t.Id === k.template), own = f.Components.find(c => c.Yours && !c.Deleted && c.Template && c.Name === k.name.trim());
    const changed = () => { clearTimeout(this.wait); this.wait = setTimeout(() => this.previewKit(), 150); };
    const s = this.kitStats;
    return h('div', { class: 'dz-columns' },
      h('div', { class: 'dz-pick' }, h('ul', { class: 'dz-list' }, (f.KitTemplates ?? []).filter(t => !t.OutOfSight).map(t => h('li', null, h('button', { 'aria-pressed': String(t.Id === k.template), title: [t.Description, t.Locked].filter(Boolean).join('\n'),
        onclick: () => { this.kit = { name: `New ${t.Name}`, template: t.Id, values: Object.fromEntries(t.Properties.map(p => [p.Id, p.Default])) }; this.kitStats = null; this.draw(); this.previewKit(); } },
        t.Name, h('span', { class: 'dim' }, ` ${t.Kind}${t.Locked ? NEEDS_RESEARCH : ''}`)))))),
      template ? h('div', { class: 'dz-form' },
        h('h3', null, template.Name), h('p', { class: 'dim' }, template.Description),
        h('label', { for: 'dz-kname' }, 'Name'),
        h('input', { id: 'dz-kname', 'data-key': 'kname', maxlength: 64, value: k.name, oninput: e => { k.name = e.target.value; }, onchange: () => this.draw() }),
        template.Presets?.length ? this.presets('kpreset', template, p => { Object.assign(k.values, p.Values); this.draw(); changed(); }) : null,
        // Such as the scope of a gun that no soldier can carry.
        template.Properties.filter(p => !s?.Hidden?.includes(p.Id)).map(p => this.kitControl(p, k, changed)),
        s?.Problem ? h('p', { class: 'bad' }, s.Problem) : null,
        s?.NeedsResearch && s.NeedsResearch !== s.Problem ? h('p', { class: 'warn' }, `${s.NeedsResearch} It can be saved and put on a unit now, and built once that is researched.`) : null,
        h('p', { class: 'dz-actions' }, h('button', { class: 'primary', title: own ? `Replaces our ${own.Name}. Units that have it keep the old one.` : null, disabled: !s || !!s.Problem || !k.name.trim(),
          onclick: () => this.run({ $type: 'SaveGroundKitCommand', TargetEntityId: this.ctx.factionId(), Kit: { Name: k.name.trim(), Template: k.template, Values: k.values } }, `${k.name.trim()} is saved.`) }, own ? 'Save changes' : 'Save kit')))
        : h('p', { class: 'empty' }, 'Choose what to make.'),
      h('div', { class: 'dz-stats' }, h('h3', null, 'The kit'),
        s ? [facts([['Mass', `${count(s.MassKg)} kg`], ['Carried by', s.ForSoldiers ? 'A soldier' : 'A vehicle']]), statTable(s.Stats), statTable(s.Facts), goods(s.Goods, f.GoodNames)]
          : h('p', { class: 'empty' }, 'Its stats show here.')));
  }

  presets(key, template, use) {
    return h('div', { class: 'dz-field' }, h('label', { for: key }, 'Start from'),
      h('select', { id: key, 'data-key': key, onchange: e => { const p = template.Presets[e.target.value]; if (p) use(p); } },
        h('option', { value: '' }, 'Choose a preset'), template.Presets.map((p, i) => h('option', { value: i }, p.Name))));
  }

  /** One setting of a kit or of a part on a unit. A value that waits for research can be set when the tech is in our list, and otherwise not. */
  kitControl(p, k, changed, prefix = 'k', put = v => { k.values[p.Id] = v; }, each = false) {
    const key = `${prefix}:${p.Id}`, value = k.values[p.Id] ?? p.Default;
    const label = h('label', { for: key, title: p.Description }, p.Name, p.Unit ? h('span', { class: 'dim' }, ` (${p.Unit})`) : null, each ? h('span', { class: 'dim' }, ' not all alike') : null);
    const now = lockedAt(p, value), notes = [...(p.Locks ?? [])].reverse().map(l => h('p', { class: l.Reason === now ? 'warn' : 'dim' }, l.Reason));
    const set = v => { put(v); this.draw(); changed(); };
    if (p.Toggle) return [h('label', { class: 'check', title: p.Description }, h('input', { type: 'checkbox', checked: value >= 1, disabled: value < 1 && outOfSightAt(p, 1), 'data-key': key, onchange: e => set(e.target.checked ? 1 : 0) }), ` ${p.Name}`), notes];
    if (p.Options?.length) return [h('div', { class: 'dz-field' }, label, h('select', { id: key, 'data-key': key, onchange: e => set(+e.target.value) },
      p.Options.map((o, i) => { const opt = h('option', { value: i, disabled: i !== Math.round(value) && outOfSightAt(p, i) }, o + (lockedAt(p, i) ? NEEDS_RESEARCH : '')); opt.selected = i === Math.round(value); return opt; }))), notes];
    const step = p.Step > 0 ? p.Step : 'any';
    // As far as a tech that we know of can take it.
    const max = Math.max(value, Math.min(p.Max, ...(p.Locks ?? []).filter(l => !l.InSight && l.Option == null).map(l => l.Over)));
    const range = h('input', { type: 'range', id: key, 'data-key': key, min: p.Min, max, step }), box = h('input', { type: 'number', 'data-key': `${key}:n`, min: p.Min, max, step, 'aria-label': `${p.Name}, exact` });
    range.value = box.value = value;
    range.oninput = e => { box.value = e.target.value; };
    range.onchange = e => set(+e.target.value);
    box.onchange = e => set(Math.min(max, Math.max(p.Min, +e.target.value || 0)));
    return [h('div', { class: 'dz-field', title: p.Description }, label, h('div', { class: 'dz-slider' }, range, box)), notes];
  }

  // ---- Saved ----

  saved() {
    const f = this.forces, faction = this.ctx.factionId();
    const shown = list => list.filter(d => !d.Deleted && !d.OutOfSight).sort((a, b) => a.Obsolete - b.Obsolete || a.Name.localeCompare(b.Name));
    const units = shown(f.Designs), kits = shown(f.Components.filter(c => c.Template && f.KitTemplates.some(t => t.Id === c.Template)));
    const label = d => [d.Name, d.Obsolete ? h('span', { class: 'dim' }, ' (obsolete)') : null, d.Locked ? h('span', { class: 'dim', title: d.Locked }, NEEDS_RESEARCH) : null];
    // What its own faction can do with one: change it, put it aside, and delete it for good.
    const buttons = (d, open, [obsoleteCommand, deleteCommand, id], keeps) => h('span', null,
      d.Yours ? h('button', { 'data-key': `edit:${d.Id}`, onclick: () => open(d.Name) }, 'Edit') : null,
      h('button', { 'data-key': `copy:${d.Id}`, onclick: () => open(`${d.Name} copy`) }, 'Copy'),
      d.Yours ? [h('button', { 'data-key': `old:${d.Id}`, title: 'No list offers one that is obsolete. What there is of it stays, and it can be brought back.',
        onclick: () => this.run({ $type: obsoleteCommand, TargetEntityId: faction, [id]: d.Id, Obsolete: !d.Obsolete }, d.Obsolete ? `${d.Name} is back in use.` : `${d.Name} is obsolete.`) }, d.Obsolete ? 'Back in use' : 'Obsolete'),
      h('button', { class: 'danger', 'data-key': `delete:${d.Id}`, onclick: () => { if (confirm(`Delete ${d.Name}? ${keeps}`)) this.run({ $type: deleteCommand, TargetEntityId: faction, [id]: d.Id }, 'Deleted.'); } }, 'Delete')] : null);
    const openKit = c => name => {
      const template = f.KitTemplates.find(t => t.Id === c.Template);
      this.kit = { name, template: c.Template, values: { ...Object.fromEntries(template.Properties.map(p => [p.Id, p.Default])), ...c.TemplateValues } };
      this.kitStats = null;
      this.mode = 'kit';
      this.draw();
      this.previewKit();
    };
    const parts = d => [...new Set(d.Components)].map(id => this.part(id)).filter(c => c && !c.ComesWithGun).map(c => c.Name).join(', ');
    const unitRow = d => [label(d), `${classOf(d)}: ${parts(d)}`, buttons(d, name => this.openUnit(d, name), ['SetGroundDesignObsoleteCommand', 'DeleteGroundDesignCommand', 'DesignId'], 'Armies and groups that have it keep it.')];
    const kitRow = c => [label(c), c.Text, buttons(c, openKit(c), ['SetGroundKitDesignObsoleteCommand', 'DeleteGroundKitDesignCommand', 'KitId'], 'Units that have it keep it.')];
    const section = (name, list, row, none) => [h('h3', null, `Our ${name}`), list.some(d => d.Yours) ? table(['Design', 'What it is', ''], list.filter(d => d.Yours).map(row)) : h('p', { class: 'empty' }, none),
      list.some(d => !d.Yours) ? h('details', { 'data-key': `stock:${name}` }, h('summary', null, `Stock ${name} to start from`), table(['Design', 'What it is', ''], list.filter(d => !d.Yours).map(row))) : null];
    return h('div', { class: 'dz-saved' }, section('unit designs', units, unitRow, 'We have no unit design of our own yet.'), section('weapons and engines', kits, kitRow, 'We have no kit of our own yet.'));
  }
}
