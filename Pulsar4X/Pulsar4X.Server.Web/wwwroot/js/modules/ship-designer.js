// The ship designer: the component stacks of a class front to back, its armour, and the sums of what its parts give and use.
// The sums are worked out here from the component designs the faction holds (mass, volume, crew, cost, and the parts' own
// stats such as Thrust, Power Output and Power Draw); the server works the design out again when it is saved
// (SaveShipDesignCommand) and says whether it is valid. Armour types come from the design data (designData). The fuel the tanks
// hold, and so delta-v, burn time and acceleration, are worked out by the server as the class changes (previewShipDesign).

import { h, facts, table } from '../dom.js';
import { count, duration, mass, money, short, speed } from '../format.js';
import { Ship3d } from './ship-3d.js';

const ARMOR_DENSITY = 8000;   // kg/m³ when the armour's own is not known

/** A number of the part's stats whose name matches. */
function stat(design, pattern) {
  let sum = 0, found = false;
  for (const [name, value] of Object.entries(design.DisplayStats ?? {})) if (pattern.test(name) && Number.isFinite(value)) { sum += value; found = true; }
  return found ? sum : 0;
}

/** The engine's dictionaries come as JSON objects, sometimes with a "$type" key or "$values". */
function entries(dict) {
  if (!dict) return [];
  if (Array.isArray(dict.$values)) return dict.$values.map(v => [v.UniqueID, v]);
  return Object.entries(dict).filter(([k]) => !k.startsWith('$'));
}

export class ShipDesigner {
  constructor(ctx) {
    this.ctx = ctx;
    this.parts = [];          // [{ id, count }] front to back
    this.name = 'New class';
    this.designId = null;     // the design being changed, null for a new one
    this.armors = null;       // [{ id, name, density }]
    this.armorId = null;
    this.thickness = 3;       // mm, as a new class in the desktop designer
    this.topBottom = null;    // mm, the top and bottom's own thickness, null for the sides'
    this.station = false;
    this.obsolete = false;
    this.filter = '';
    this.preview = null;      // ShipDesignPreview for previewKey
    this.previewKey = null;
    this.asked = 0;
    this.view3d = new Ship3d();
    this.element = h('div', { class: 'dz-designer dz-ship' });
  }

  shown() { this.loadArmors(); this.draw(); }
  designsChanged() { this.draw(); }

  async loadArmors() {
    if (this.armors) return;
    try {
      const data = await this.ctx.request('designData');
      const json = data?.Json ? JSON.parse(data.Json) : null;
      this.byRef = new Map();
      const walk = o => { if (!o || typeof o !== 'object') return; if (o.$id) this.byRef.set(o.$id, o); for (const v of Object.values(o)) walk(v); };
      walk(json);
      this.armors = entries(json?.Data?.Armor).map(([id, a]) => [id, a?.$ref ? this.byRef.get(a.$ref) : a]).map(([id, a]) => ({ id: a?.UniqueID ?? id, name: a?.Name || a?.ResourceID || id, density: a?.Density ?? ARMOR_DENSITY }))
        .sort((a, b) => a.name.localeCompare(b.name));
      this.designJson = json;
    } catch (e) { this.armors = []; this.ctx.say(`The armour types did not come: ${e.message}`, true); }
    this.armorId ??= this.armors[0]?.id ?? null;
    if (this.pendingArmor) this.takeArmor(this.pendingArmor);
    this.draw();
  }

  /** Opens a held class: to change it (a built one is saved as a new version), or as a copy. */
  load(design, copy) {
    this.parts = (design.Parts ?? []).map(p => ({ id: p.DesignId, count: p.Count }));
    this.name = copy ? `${design.Name} copy` : design.Name;
    this.designId = copy ? null : design.Id;
    this.station = !!design.IsStation;
    this.obsolete = !copy && design.IsObsolete;
    this.pendingArmor = design.Id;
    if (this.armors) this.takeArmor(design.Id);
    this.draw();
  }

  /** A held class's armour, from the design data: Armor is a tuple (Item1 the armour, Item2 the thickness), and an object met
   * before is written as {"$ref": id}. */
  takeArmor(designId) {
    this.pendingArmor = null;
    if (!this.designJson) return;
    const real = o => (o?.$ref ? this.byRef.get(o.$ref) : o);
    const saved = real(Object.fromEntries(entries(this.designJson.ShipDesigns))[designId]);
    const armor = real(saved?.Armor);
    const id = real(armor?.Item1)?.UniqueID;
    if (id && this.armors.some(a => a.id === id)) this.armorId = id;
    if (Number.isFinite(armor?.Item2)) this.thickness = armor.Item2;
    this.topBottom = saved?.ArmorTopBottom ?? null;
  }

  component(id) { return this.ctx.designs()?.Designs.find(d => d.Id === id); }

  add(id) {
    const at = this.parts.find(p => p.id === id);
    if (at) at.count++; else this.parts.push({ id, count: 1 });
    this.draw();
  }

  move(i, by) {
    const j = i + by;
    if (j < 0 || j >= this.parts.length) return;
    [this.parts[i], this.parts[j]] = [this.parts[j], this.parts[i]];
    this.draw();
  }

  /** The sums of the class as it stands. */
  sums() {
    const s = { mass: 0, volume: 0, cost: 0, points: 0, crew: 0, berths: 0, officers: 0, bridge: false, thrust: 0, power: 0, draw: 0, heat: 0, sensor: 0, ve: 0, resources: new Map(), missing: 0 };
    let veWeight = 0;
    for (const p of this.parts) {
      const d = this.component(p.id);
      if (!d) { s.missing++; continue; }
      const n = p.count;
      s.mass += d.MassPerUnit * n; s.volume += d.VolumePerUnit * n; s.cost += d.CreditCost * n; s.points += d.IndustryPoints * n;
      s.crew += d.CrewRequired * n; s.berths += d.Berths * n; s.officers += d.OfficerSlots * n; s.bridge ||= d.IsBridge;
      const thrust = stat(d, /^thrust$/i) * n;
      s.thrust += thrust;
      const ve = stat(d, /exhaust velocity/i);
      if (thrust > 0 && ve > 0) { s.ve += ve * thrust; veWeight += thrust; }
      s.power += stat(d, /^power output$|^generatoroutput$|^coreoutput$/i) * n;
      s.draw += stat(d, /^power draw$/i) * n;
      s.heat += stat(d, /waste heat/i) * n;
      s.sensor = Math.max(s.sensor, stat(d, /sensor range|detection range/i));
      for (const r of d.ResourceCosts ?? []) s.resources.set(r.Name, (s.resources.get(r.Name) ?? 0) + r.Amount * n);
    }
    s.ve = veWeight ? s.ve / veWeight : 0;
    // Until the server answers: a skin round a cylinder of the parts' volume, three times as long as it is wide. Thickness is in mm.
    const armor = this.armors?.find(a => a.id === this.armorId);
    const radius = Math.cbrt(s.volume / (Math.PI * 6));
    const area = 2 * Math.PI * radius * (6 * radius) + 2 * Math.PI * radius * radius;
    s.armorMass = area * this.thickness * 0.001 * (armor?.density ?? ARMOR_DENSITY);
    // The server's armour mass is the engine's: its own outline and the material's density.
    if (this.preview && !this.preview.Problem && this.previewKey === JSON.stringify(this.previewSpec()) && Number.isFinite(this.preview.ArmorMassKg))
      s.armorMass = this.preview.ArmorMassKg;
    s.total = s.mass + s.armorMass;
    s.twr = s.total > 0 ? s.thrust / (s.total * 9.80665) : 0;
    s.accel = s.total > 0 ? s.thrust / s.total : 0;
    return s;
  }

  warnings(s) {
    const w = [];
    if (!this.parts.length) w.push('A class needs at least one component.');
    if (s.missing) w.push(`${s.missing} of its parts are designs we no longer hold.`);
    if (s.draw > s.power) w.push(`Power is short: the parts draw ${count(s.draw)} kW and the plants give ${count(s.power)} kW.`);
    if (!this.station && s.thrust <= 0 && this.parts.length) w.push('It has no engine. Make it a station, or add one.');
    if (this.station && s.thrust > 0) w.push('A station cannot move: its engines are wasted.');
    if (s.crew > s.berths && s.crew > 0) w.push(`It needs ${count(s.crew)} crew and has berths for ${count(s.berths)}.`);
    if (s.crew > 0 && !s.bridge) w.push('Crewed parts with no bridge: it cannot be commanded.');
    if (!this.armorId) w.push('Choose an armour.');
    return w;
  }

  async save() {
    const name = this.name.trim();
    if (!name) { this.ctx.say('Give the class a name.', true); return; }
    const result = await this.ctx.command({
      $type: 'SaveShipDesignCommand', TargetEntityId: this.ctx.factionId(), DesignId: this.designId, Name: name,
      Components: this.parts.map(p => ({ ComponentDesignId: p.id, Count: p.count })), ArmorId: this.armorId ?? '',
      ArmorThickness: this.thickness, ArmorTopBottom: this.topBottom, IsObsolete: this.obsolete, Station: this.station,
    });
    if (result?.Accepted) this.ctx.say(`${name} is saved.`);
    else this.ctx.say(result?.RejectionReason || 'The server refused.', true);
  }

  /** What the server is asked about the class: its parts, armour and whether it is a station. */
  previewSpec() {
    return { Components: this.parts.map(p => ({ ComponentDesignId: p.id, Count: p.count })), ArmorId: this.armorId ?? '', ArmorThickness: this.thickness, ArmorTopBottom: this.topBottom, Station: this.station };
  }

  /** Asks the server for the class's fuel and delta-v. The last answer wins; an older one is dropped. */
  async ask(spec, key) {
    const mine = ++this.asked;
    try {
      const answer = await this.ctx.request('previewShipDesign', spec);
      if (mine !== this.asked || key !== this.previewKey) return;
      this.preview = answer;
    } catch (e) { if (mine === this.asked) this.preview = { Problem: e.message }; }
    this.draw();
  }

  draw() {
    const focused = this.element.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    const s = this.sums();
    const spec = this.previewSpec(), key = JSON.stringify(spec);
    if (key !== this.previewKey) {
      this.previewKey = key;
      this.preview = null;
      clearTimeout(this.wait);
      if (this.parts.length && this.armorId) this.wait = setTimeout(() => this.ask(spec, key), 150);
    }
    this.element.replaceChildren(this.catalogue(), this.layout(), this.stats(s));
    this.paint(this.element.querySelector('canvas.dz-silhouette'), s);
    this.view3d.update(this);
    if (focused) this.element.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
  }

  catalogue() {
    const needle = this.filter.toLowerCase();
    const designs = (this.ctx.designs()?.Designs ?? []).filter(d => !d.IsObsolete && `${d.Name} ${d.TemplateName}`.toLowerCase().includes(needle))
      .sort((a, b) => a.TemplateName.localeCompare(b.TemplateName) || a.Name.localeCompare(b.Name));
    return h('div', { class: 'dz-pick' },
      h('input', { type: 'search', placeholder: 'Find a component', 'aria-label': 'Find a component', value: this.filter, 'data-key': 'filter',
        oninput: e => { this.filter = e.target.value; this.draw(); } }),
      h('ul', { class: 'dz-list' }, designs.length ? designs.map(d => h('li', null, h('button', { title: `${mass(d.MassPerUnit)}, ${count(d.VolumePerUnit)} m³`,
        onclick: () => this.add(d.Id) }, '+ ', d.Name, h('span', { class: 'dim' }, ` ${d.TemplateName}`), d.NeedsResearch ? h('span', { class: 'warn' }, ' (research)') : null)))
        : h('li', { class: 'empty' }, 'No component.')));
  }

  layout() {
    return h('div', { class: 'dz-form' },
      h('label', { for: 'dz-sname' }, 'Class name'),
      h('input', { id: 'dz-sname', 'data-key': 'name', maxlength: 64, value: this.name, oninput: e => { this.name = e.target.value; } }),
      this.designId ? h('p', { class: 'dim' }, 'Changing a held class. One that has been built is saved as a new version.') : null,
      this.view3d.mount(h('canvas', { class: 'dz-silhouette', width: 520, height: 150, 'aria-label': 'The class from the side, nose to the left' })),
      h('h4', null, 'Components, nose first'),
      this.parts.length ? h('ol', { class: 'dz-parts' }, this.parts.map((p, i) => {
        const d = this.component(p.id);
        return h('li', null,
          h('span', { class: d ? null : 'bad' }, d?.Name ?? 'A design we no longer hold'),
          h('input', { type: 'number', min: 1, step: 1, value: p.count, 'data-key': `n:${p.id}`, 'aria-label': `How many ${d?.Name ?? ''}`,
            onchange: e => { p.count = Math.max(1, Math.round(+e.target.value) || 1); this.draw(); } }),
          h('button', { 'aria-label': 'Towards the nose', disabled: i === 0, onclick: () => this.move(i, -1) }, '↑'),
          h('button', { 'aria-label': 'Towards the stern', disabled: i === this.parts.length - 1, onclick: () => this.move(i, 1) }, '↓'),
          h('button', { 'aria-label': 'Take it off', onclick: () => { this.parts.splice(i, 1); this.draw(); } }, '×'));
      })) : h('p', { class: 'empty' }, 'Add components from the list.'),
      h('h4', null, 'Hull'),
      h('div', { class: 'dz-field' }, h('label', { for: 'dz-armor' }, 'Armour'),
        h('select', { id: 'dz-armor', 'data-key': 'armor', onchange: e => { this.armorId = e.target.value; this.draw(); } },
          (this.armors ?? []).map(a => { const o = h('option', { value: a.id }, a.name); o.selected = a.id === this.armorId; return o; }))),
      h('div', { class: 'dz-field' }, h('label', { for: 'dz-thick' }, 'Armour thickness (mm)'),
        h('input', { id: 'dz-thick', type: 'number', min: 0, step: 1, value: this.thickness, 'data-key': 'thick',
          onchange: e => { this.thickness = Math.max(0, +e.target.value || 0); this.draw(); } })),
      h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: this.station, 'data-key': 'station', onchange: e => { this.station = e.target.checked; this.draw(); } }), ' A station (no engines, may carry orbital facilities)'),
      h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: this.obsolete, 'data-key': 'obsolete', onchange: e => { this.obsolete = e.target.checked; } }), ' Obsolete'),
      h('p', { class: 'dz-actions' },
        h('button', { class: 'primary', disabled: !this.parts.length || !this.armorId, onclick: () => this.save() }, this.designId ? 'Save changes' : 'Save class'),
        h('button', { onclick: () => { this.designId = null; this.name = `${this.name} copy`; this.obsolete = false; this.draw(); } }, 'Make it a copy'),
        h('button', { onclick: () => { Object.assign(this, { parts: [], name: 'New class', designId: null, station: false, obsolete: false }); this.draw(); } }, 'Start again')));
  }

  stats(s) {
    const balance = s.power - s.draw;
    const warnings = this.warnings(s);
    return h('div', { class: 'dz-stats' },
      h('h3', null, 'The class'),
      h('div', { class: balance < 0 ? 'dz-power short' : 'dz-power' }, h('strong', null, balance < 0 ? 'Power short' : 'Power balanced'),
        h('span', null, ` ${count(s.power)} kW made, ${count(s.draw)} kW drawn (${balance < 0 ? '' : '+'}${count(balance)} kW)`)),
      facts([
        ['Mass', mass(s.total)], ['of which armour', mass(s.armorMass)], ['Volume', `${count(s.volume)} m³`],
        ['Thrust', s.thrust ? `${count(s.thrust)} N` : 'None'], ['Acceleration', s.accel ? `${short(s.accel)} m/s²` : null],
        ['Thrust to weight', s.twr ? short(s.twr) : null], ['Exhaust velocity', s.ve ? speed(s.ve) : null],
        ['Waste heat', s.heat ? `${count(s.heat)} kW` : null], ['Best sensor', s.sensor ? count(s.sensor) : null],
        ['Crew', count(s.crew)], ['Berths', count(s.berths)], ['Officer slots', count(s.officers)],
        ['Cost', money(s.cost)], ['Build points', count(s.points)],
      ]),
      this.propulsion(),
      h('p', { class: 'dim' }, 'Worked out here from the parts; armour mass, fuel, delta-v and burn time by the server. The server works the class out again when it is saved; the Library then shows whether it is valid.'),
      s.resources.size ? [h('h4', null, 'Minerals and materials'), table(['Resource', 'Amount'], [...s.resources].sort((a, b) => b[1] - a[1]).map(([n, v]) => [n, count(v)]))] : null,
      warnings.length ? h('ul', { class: 'dz-warnings' }, warnings.map(w => h('li', null, w))) : h('p', { class: 'good' }, 'Nothing wrong that we can see here.'));
  }

  /** The server's figures: fuel, delta-v, burn time and acceleration on full tanks. */
  propulsion() {
    const p = this.preview;
    const head = h('h4', null, 'Propulsion (from the server)');
    if (!this.parts.length || !this.armorId) return [head, h('p', { class: 'empty' }, 'Add components and choose an armour to see the delta-v.')];
    if (!p) return [head, h('p', { class: 'dim' }, 'Working it out…')];
    if (p.Problem) return [head, h('p', { class: 'bad' }, p.Problem)];
    if (!p.ThrustN) return [head, h('p', { class: 'dim' }, this.station ? 'A station: no engines.' : 'No engine, so no delta-v.')];
    return [head, facts([
      ['Delta-v', speed(p.DeltaVMps)],
      ['Burn time', p.BurnTimeS > 0 ? duration(p.BurnTimeS) : 'No fuel'],
      ['Acceleration, full', `${short(p.WetAccelerationMps2)} m/s²`],
      ['Acceleration, empty (max)', `${short(p.MaxAccelerationMps2)} m/s²`],
      ['Fuel', p.FuelName ? `${p.FuelName}: ${short(p.FuelVolumeM3)} m³, ${mass(p.FuelMassKg)}` : null],
      ['Mass, full / empty', `${mass(p.WetMassKg)} / ${mass(p.DryMassKg)}`],
      ['Exhaust velocity', p.ExhaustVelocityMps ? speed(p.ExhaustVelocityMps) : null],
    ]), p.FuelVolumeM3 > 0 ? null : h('p', { class: 'warn' }, 'Its engines have no tank of their fuel: add a fuel tank.')];
  }

  /** The class from the side: each stack a section as long as its share of the volume, the armour round them. */
  paint(canvas, s) {
    if (!canvas) return;
    const g = canvas.getContext('2d'), W = canvas.width, H = canvas.height;
    g.clearRect(0, 0, W, H);
    const parts = this.parts.map(p => ({ p, d: this.component(p.id) })).filter(x => x.d);
    if (!parts.length || s.volume <= 0) return;
    const style = getComputedStyle(canvas);
    const colours = ['--dz-c1', '--dz-c2', '--dz-c3', '--dz-c4', '--dz-c5'].map(v => style.getPropertyValue(v).trim() || '#6a8caf');
    const margin = 24, length = W - 2 * margin;
    const height = Math.min(H - 30, length / 3);
    const top = (H - height) / 2;
    const skin = Math.min(10, Math.max(2, this.thickness * 0.001 * 20));
    g.fillStyle = style.getPropertyValue('--dz-armor').trim() || '#555';
    g.beginPath();
    g.moveTo(margin - skin, H / 2);
    g.lineTo(margin + height / 2, top - skin);
    g.lineTo(W - margin + skin, top - skin);
    g.lineTo(W - margin + skin, top + height + skin);
    g.lineTo(margin + height / 2, top + height + skin);
    g.closePath();
    g.fill();
    let x = margin;
    parts.forEach(({ p, d }, i) => {
      const w = length * (d.VolumePerUnit * p.count) / s.volume;
      g.fillStyle = colours[i % colours.length];
      const nose = i === 0 ? height / 2 : 0;
      g.beginPath();
      if (nose) { g.moveTo(x, H / 2); g.lineTo(x + Math.min(nose, w), top); } else g.moveTo(x, top);
      g.lineTo(x + w, top); g.lineTo(x + w, top + height);
      if (nose) g.lineTo(x + Math.min(nose, w), top + height); else g.lineTo(x, top + height);
      g.closePath();
      g.fill();
      if (w > 40) {
        g.fillStyle = style.getPropertyValue('--dz-label').trim() || '#fff';
        g.font = '11px sans-serif';
        g.fillText(d.Name.slice(0, Math.floor(w / 7)), x + 4 + nose / 2, H / 2 + 4, w - 6);
      }
      x += w;
    });
  }
}
