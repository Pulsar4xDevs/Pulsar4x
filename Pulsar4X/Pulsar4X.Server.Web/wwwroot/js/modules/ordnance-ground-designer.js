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

const KINDS = ['Hull', 'WornArmour', 'Engine', 'RunningGear', 'Gun', 'Ammunition', 'Crew', 'Cargo', 'Sensor', 'Equipment', 'Lift', 'Propulsion'];
const KIND_NAMES = { WornArmour: 'Worn armour', RunningGear: 'Running gear' };

function statTable(stats) {
  if (!stats?.length) return null;
  const sections = new Map();
  for (const s of stats) { if (!sections.has(s.Section)) sections.set(s.Section, []); sections.get(s.Section).push(s); }
  return [...sections].map(([section, rows]) => h('div', null, section ? h('h4', null, section) : null,
    h('dl', { class: 'facts' }, rows.map(r => [h('dt', { title: r.Tip || null }, r.Name), h('dd', null, r.Value)]))));
}

function goods(map, names) {
  const rows = Object.entries(map ?? {}).filter(([, kg]) => kg > 0).sort((a, b) => b[1] - a[1]);
  return rows.length ? [h('h4', null, 'What it takes to build'), table(['Good', 'kg'], rows.map(([id, kg]) => [names?.[id] ?? id, count(kg)]))] : null;
}

export class GroundDesigner {
  constructor(ctx) {
    this.ctx = ctx;
    this.forces = null;           // GroundForcesView
    this.mode = 'unit';
    this.unit = { name: 'New unit', species: null, members: 1, parts: [] };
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
    this.unit.species ??= this.forces?.Species?.[0]?.Item1 ?? '';
    this.draw();
    if (this.unit.parts.length) this.previewUnit();
  }

  designsChanged() { /* ground designs are not in the component event; reopened on shown() */ }

  spec() {
    const u = this.unit;
    return { Name: u.name.trim(), Species: u.species, Components: u.parts, Members: Math.max(1, u.members | 0) };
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
    const modes = h('div', { class: 'dz-kinds' }, [['unit', 'Unit designer'], ['kit', 'Kit designer'], ['saved', 'Saved designs']].map(([id, name]) =>
      h('button', { 'aria-pressed': String(id === this.mode), onclick: () => { this.mode = id; this.draw(); } }, name)));
    const body = !this.forces ? h('p', { class: 'empty' }, 'Asking the server…')
      : this.forces.Reason && !this.forces.Components?.length ? h('p', { class: 'empty' }, this.forces.Reason)
      : this.mode === 'unit' ? this.unitForm() : this.mode === 'kit' ? this.kitForm() : this.saved();
    this.element.replaceChildren(modes, body);
    if (this.forces && this.mode === 'unit') this.view3d.update(this);
    if (focused) this.element.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
  }

  // ---- Units ----

  unitForm() {
    const u = this.unit, f = this.forces, needle = this.filter.toLowerCase();
    const part = id => f.Components.find(c => c.Id === id);
    const offered = f.Components.filter(c => `${c.Name} ${c.Kind}`.toLowerCase().includes(needle));
    const byKind = KINDS.map(k => [k, offered.filter(c => c.Kind === k)]).filter(([, list]) => list.length);
    const changed = () => { this.draw(); clearTimeout(this.wait); this.wait = setTimeout(() => this.previewUnit(), 150); };
    const s = this.unitStats;
    return h('div', { class: 'dz-columns' },
      h('div', { class: 'dz-pick' },
        h('input', { type: 'search', placeholder: 'Find a part', 'aria-label': 'Find a part', value: this.filter, 'data-key': 'gfilter',
          oninput: e => { this.filter = e.target.value; this.draw(); } }),
        h('div', { class: 'dz-list' }, byKind.map(([kind, list]) => h('details', { open: true }, h('summary', null, KIND_NAMES[kind] ?? kind),
          h('ul', null, list.map(c => h('li', null, h('button', { title: c.Text, onclick: () => { u.parts.push(c.Id); changed(); } },
            '+ ', c.Name, h('span', { class: 'dim' }, ` ${count(c.MassKg)} kg${c.ForSoldiers ? ', worn' : ''}`))))))))),
      h('div', { class: 'dz-form' },
        h('label', { for: 'dz-gname' }, 'Unit name'),
        h('input', { id: 'dz-gname', 'data-key': 'gname', maxlength: 64, value: u.name, oninput: e => { u.name = e.target.value; } }),
        this.view3d.mount(),
        h('div', { class: 'dz-field' }, h('label', { for: 'dz-species' }, 'Species'),
          h('select', { id: 'dz-species', 'data-key': 'species', onchange: e => { u.species = e.target.value; changed(); } },
            [...(f.Species ?? []), { Item1: '', Item2: 'None: a vehicle or aircraft' }].map(sp => { const o = h('option', { value: sp.Item1 }, sp.Item2); o.selected = sp.Item1 === u.species; return o; }))),
        h('div', { class: 'dz-field' }, h('label', { for: 'dz-members' }, 'Soldiers or crew in it'),
          h('input', { id: 'dz-members', type: 'number', min: 1, step: 1, value: u.members, 'data-key': 'members',
            onchange: e => { u.members = Math.max(1, Math.round(+e.target.value) || 1); changed(); } })),
        h('h4', null, 'Parts'),
        u.parts.length ? h('ol', { class: 'dz-parts' }, u.parts.map((id, i) => h('li', null,
          h('span', null, part(id)?.Name ?? id, h('span', { class: 'dim' }, ` ${KIND_NAMES[part(id)?.Kind] ?? part(id)?.Kind ?? ''}`)),
          h('button', { 'aria-label': 'Take it off', onclick: () => { u.parts.splice(i, 1); changed(); } }, '×')))) : h('p', { class: 'empty' }, 'Add parts from the list: a hull and running gear for a vehicle, worn armour and a gun for a soldier.'),
        s?.Problem ? h('p', { class: 'bad' }, s.Problem) : null,
        h('p', { class: 'dz-actions' },
          h('button', { class: 'primary', disabled: !u.parts.length || !!s?.Problem || !u.name.trim(),
            onclick: () => this.run({ $type: 'SaveGroundDesignCommand', TargetEntityId: this.ctx.factionId(), Design: this.spec() }, `${u.name.trim()} is saved.`) }, 'Save unit'),
          h('button', { onclick: () => { this.unit = { ...u, name: 'New unit', parts: [] }; this.unitStats = null; this.draw(); } }, 'Start again'))),
      h('div', { class: 'dz-stats' }, h('h3', null, 'The unit'),
        s ? [facts([['People', count(s.People)], ['Kit', `${count(s.KitKg)} kg`], ['Ammunition', s.AmmoRoom || null]]), statTable(s.Stats), goods(s.Goods, f.GoodNames)]
          : h('p', { class: 'empty' }, 'Its stats show here.')));
  }

  // ---- Kit ----

  kitForm() {
    const f = this.forces, k = this.kit;
    const template = f.KitTemplates?.find(t => t.Id === k.template);
    const changed = () => { clearTimeout(this.wait); this.wait = setTimeout(() => this.previewKit(), 150); };
    const s = this.kitStats;
    return h('div', { class: 'dz-columns' },
      h('div', { class: 'dz-pick' }, h('ul', { class: 'dz-list' }, (f.KitTemplates ?? []).map(t => h('li', null, h('button', { 'aria-pressed': String(t.Id === k.template), title: t.Description,
        onclick: () => { this.kit = { name: `New ${t.Name}`, template: t.Id, values: Object.fromEntries(t.Properties.map(p => [p.Id, p.Default])) }; this.kitStats = null; this.draw(); this.previewKit(); } },
        t.Name, h('span', { class: 'dim' }, ` ${t.Kind}`)))))),
      template ? h('div', { class: 'dz-form' },
        h('h3', null, template.Name), h('p', { class: 'dim' }, template.Description),
        h('label', { for: 'dz-kname' }, 'Name'),
        h('input', { id: 'dz-kname', 'data-key': 'kname', maxlength: 64, value: k.name, oninput: e => { k.name = e.target.value; } }),
        template.Presets?.length ? h('div', { class: 'dz-field' }, h('label', { for: 'dz-preset' }, 'Start from'),
          h('select', { id: 'dz-preset', onchange: e => { const p = template.Presets[+e.target.value]; if (p) { Object.assign(k.values, p.Values); this.draw(); changed(); } } },
            h('option', { value: '' }, 'Choose a preset'), template.Presets.map((p, i) => h('option', { value: i }, p.Name)))) : null,
        template.Properties.map(p => this.kitControl(p, k, changed)),
        s?.Problem ? h('p', { class: 'bad' }, s.Problem) : null,
        h('p', { class: 'dz-actions' }, h('button', { class: 'primary', disabled: !s || !!s.Problem || !k.name.trim(),
          onclick: () => this.run({ $type: 'SaveGroundKitCommand', TargetEntityId: this.ctx.factionId(), Kit: { Name: k.name.trim(), Template: k.template, Values: k.values } }, `${k.name.trim()} is saved.`) }, 'Save kit')))
        : h('p', { class: 'empty' }, 'Choose what to make.'),
      h('div', { class: 'dz-stats' }, h('h3', null, 'The kit'),
        s ? [facts([['Mass', `${count(s.MassKg)} kg`], ['Carried by', s.ForSoldiers ? 'A soldier' : 'A vehicle']]), statTable(s.Stats), statTable(s.Facts), goods(s.Goods, f.GoodNames)]
          : h('p', { class: 'empty' }, 'Its stats show here.')));
  }

  kitControl(p, k, changed) {
    const key = `k:${p.Id}`, value = k.values[p.Id] ?? p.Default;
    const label = h('label', { for: key, title: p.Description }, p.Name, p.Unit ? h('span', { class: 'dim' }, ` (${p.Unit})`) : null);
    const set = v => { k.values[p.Id] = v; changed(); };
    if (p.Toggle) return h('label', { class: 'check', title: p.Description }, h('input', { type: 'checkbox', checked: value >= 1, 'data-key': key, onchange: e => set(e.target.checked ? 1 : 0) }), ` ${p.Name}`);
    if (p.Options?.length) return h('div', { class: 'dz-field' }, label, h('select', { id: key, 'data-key': key, onchange: e => set(+e.target.value) },
      p.Options.map((o, i) => { const opt = h('option', { value: i }, o); opt.selected = i === Math.round(value); return opt; })));
    const step = p.Step > 0 ? p.Step : 'any';
    const range = h('input', { type: 'range', id: key, 'data-key': key, min: p.Min, max: p.Max, step, value });
    const box = h('input', { type: 'number', 'data-key': `${key}:n`, min: p.Min, max: p.Max, step, value, 'aria-label': `${p.Name}, exact` });
    range.oninput = e => { box.value = e.target.value; };
    range.onchange = e => { box.value = e.target.value; set(+e.target.value); };
    box.onchange = e => { range.value = e.target.value; set(+e.target.value); };
    return h('div', { class: 'dz-field', title: p.Description }, label, h('div', { class: 'dz-slider' }, range, box));
  }

  // ---- Saved ----

  saved() {
    const f = this.forces, faction = this.ctx.factionId();
    const designs = (f.Designs ?? []).filter(d => d.Yours && !d.Deleted);
    const part = id => f.Components.find(c => c.Id === id)?.Name ?? id;
    return h('div', { class: 'dz-saved' },
      h('h3', null, 'Unit designs'),
      designs.length ? table(['Design', 'Parts', ''], designs.map(d => [d.Name, d.Components.map(part).join(', '), h('span', null,
        h('button', { onclick: () => { this.unit = { name: `${d.Name} copy`, species: d.Species, members: d.Members, parts: [...d.Components] }; this.mode = 'unit'; this.draw(); this.previewUnit(); } }, 'Copy'),
        h('button', { class: 'danger', onclick: () => { if (confirm(`Delete ${d.Name}?`)) this.run({ $type: 'DeleteGroundDesignCommand', TargetEntityId: faction, DesignId: d.Id }, 'Deleted.'); } }, 'Delete'))]))
        : h('p', { class: 'empty' }, 'We have no unit design of our own yet.'));
  }
}
