// The Design window: the faction's designs by kind, and the designers for components, ships, ordnance and ground forces.
// The lists come from the ComponentDesignsChanged event; every write is a GameCommand the server checks again.

import { $, h, facts, table } from '../dom.js';
import { count, mass, money } from '../format.js';
import { ComponentDesigner } from '/js/modules/component-designer.js';
import { ShipDesigner } from '/js/modules/ship-designer.js';
import { GroundDesigner, isOrdnance } from '/js/modules/ordnance-ground-designer.js';

const TABS = [['library', 'Library'], ['component', 'Components'], ['ship', 'Ships'], ['ordnance', 'Ordnance'], ['ground', 'Ground forces']];
const KINDS = [['ships', 'Ships'], ['stations', 'Stations'], ['components', 'Components'], ['facilities', 'Facilities'], ['ordnance', 'Ordnance'], ['missiles', 'Missiles']];

/** The window. `host` gives it the connection: request(op, body), command(cmd) → result, factionId(), say(text, bad). */
export class Designers {
  constructor(root, host) {
    this.root = root;
    this.host = host;
    this.designs = null;          // ComponentDesignsSnapshot
    this.tab = 'library';
    this.kind = 'ships';
    this.filter = '';
    this.showObsolete = false;
    this.picked = null;
    const ctx = { ...host, designs: () => this.designs, open: (tab, then) => { this.show(tab); then?.(this.views[tab]); } };
    this.views = {
      component: new ComponentDesigner(ctx, t => !isOrdnance(t)),
      ordnance: new ComponentDesigner(ctx, isOrdnance),
      ship: new ShipDesigner(ctx),
      ground: new GroundDesigner(ctx),
    };
    this.body = h('div', { class: 'dz-body' });
    this.tabs = h('nav', { class: 'dz-tabs', 'aria-label': 'Designers' }, TABS.map(([id, name]) =>
      h('button', { 'data-dz': id, onclick: () => this.show(id) }, name)));
    root.replaceChildren(
      h('header', { class: 'dz-head' }, h('h2', null, 'Design'), this.tabs, h('button', { onclick: () => this.close() }, 'Close')),
      this.body);
    root.addEventListener('keydown', e => { if (e.key === 'Escape') this.close(); });
  }

  /** Every event goes by; we keep the designs. */
  onEvent(e) {
    if (e?.Type !== 'ComponentDesignsChanged' || !e.ComponentDesigns) return;
    this.designs = e.ComponentDesigns;
    if (!this.root.hidden) this.refresh();
  }

  open() { this.root.hidden = false; this.show(this.tab); }
  close() { this.root.hidden = true; }

  show(tab) {
    this.tab = tab;
    for (const b of this.tabs.querySelectorAll('button')) b.setAttribute('aria-pressed', String(b.dataset.dz === tab));
    if (tab === 'library') this.body.replaceChildren(this.library());
    else { this.body.replaceChildren(this.views[tab].element); this.views[tab].shown(); }
  }

  refresh() {
    if (this.tab === 'library') this.body.replaceChildren(this.library());
    else this.views[this.tab].designsChanged?.();
  }

  // ---- The library ----

  rows(kind) {
    const d = this.designs;
    if (!d) return [];
    const template = id => d.Templates.find(t => t.Id === id);
    switch (kind) {
      case 'ships': return d.ShipDesigns.filter(s => !s.IsStation).map(s => ({ kind, item: s }));
      case 'stations': return d.ShipDesigns.filter(s => s.IsStation).map(s => ({ kind, item: s }));
      case 'missiles': return d.MissileDesigns.map(s => ({ kind, item: s }));
      default: return d.Designs.filter(c => {
        const t = template(c.TemplateId);
        const ord = t ? isOrdnance(t) : false;
        if (kind === 'ordnance') return ord;
        const facility = !ord && (c.IsCrate || c.IsSiteOnly || c.IsPrefab);
        return kind === 'facilities' ? facility : !ord && !facility;
      }).map(c => ({ kind, item: c }));
    }
  }

  library() {
    if (!this.designs) return h('p', { class: 'empty' }, 'The designs have not come yet.');
    const needle = this.filter.toLowerCase();
    const rows = this.rows(this.kind).filter(r => (this.showObsolete || !r.item.IsObsolete) && r.item.Name.toLowerCase().includes(needle))
      .sort((a, b) => a.item.Name.localeCompare(b.item.Name));
    const picked = rows.find(r => r.item.Id === this.picked)?.item;
    const search = h('input', { type: 'search', placeholder: 'Search designs', 'aria-label': 'Search designs', value: this.filter,
      oninput: e => { this.filter = e.target.value; const at = e.target.selectionStart; this.show('library'); const s = this.body.querySelector('input[type=search]'); s.focus(); s.setSelectionRange(at, at); } });
    return h('div', { class: 'dz-library' },
      h('div', { class: 'dz-kinds' }, KINDS.map(([id, name]) => h('button', { 'aria-pressed': String(id === this.kind),
        onclick: () => { this.kind = id; this.picked = null; this.show('library'); } }, `${name} (${this.rows(id).length})`))),
      h('div', { class: 'dz-tools' }, search,
        h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: this.showObsolete,
          onchange: e => { this.showObsolete = e.target.checked; this.show('library'); } }), ' Show obsolete')),
      h('div', { class: 'dz-split' },
        h('ul', { class: 'dz-list' }, rows.length ? rows.map(r => h('li', null, h('button', {
          class: r.item.IsObsolete ? 'dim' : null, 'aria-pressed': String(r.item.Id === this.picked),
          onclick: () => { this.picked = r.item.Id; this.show('library'); } }, r.item.Name, r.item.IsObsolete ? ' (obsolete)' : ''))) : h('li', { class: 'empty' }, 'None.')),
        h('div', { class: 'dz-card' }, picked ? this.card(this.kind, picked) : h('p', { class: 'empty' }, 'Choose a design to see it.'))));
  }

  card(kind, d) {
    const faction = this.host.factionId();
    const obsolete = !d.IsObsolete;
    const actions = [];
    if (kind === 'ships' || kind === 'stations') {
      actions.push(h('button', { class: 'primary', onclick: () => this.edit('ship', v => v.load(d, false)) }, 'Open in designer'));
      actions.push(h('button', { onclick: () => this.edit('ship', v => v.load(d, true)) }, 'Copy'));
      actions.push(h('button', { onclick: () => this.act({ $type: 'SetShipDesignObsoleteCommand', TargetEntityId: faction, DesignId: d.Id, Obsolete: obsolete }, obsolete ? 'Marked obsolete.' : 'In use again.') }, obsolete ? 'Mark obsolete' : 'Use again'));
      actions.push(h('button', { class: 'danger', onclick: () => this.confirmDelete(d, { $type: 'DeleteShipDesignCommand', TargetEntityId: faction, DesignId: d.Id }) }, 'Delete'));
      return [h('h3', null, d.Name), facts([
        ['Version', d.Version], ['Valid', d.IsValid ? 'Yes' : 'No — open it to see why'], ['Mass', mass(d.MassPerUnit)],
        ['Cost', money(d.CreditCost)], ['Build points', count(d.IndustryPoints)], ['Crew', count(d.CrewRequired)], ['Components', count(d.ComponentCount)],
      ]), d.Parts?.length ? table(['Part', 'Count'], d.Parts.map(p => [p.Name, count(p.Count)])) : null, h('p', { class: 'dz-actions' }, actions)];
    }
    if (kind === 'missiles')
      return [h('h3', null, d.Name), facts([['Version', d.Version], ['Mass', mass(d.MassPerUnit)], ['Obsolete', d.IsObsolete ? 'Yes' : 'No']]),
        h('p', { class: 'dim' }, 'A missile is built from ordnance components: design those under Ordnance.')];
    const tab = kind === 'ordnance' ? 'ordnance' : 'component';
    actions.push(h('button', { class: 'primary', onclick: () => this.edit(tab, v => v.load(d)) }, 'Copy into designer'));
    actions.push(h('button', { onclick: () => this.act({ $type: 'SetComponentDesignObsoleteCommand', TargetEntityId: faction, DesignId: d.Id, Obsolete: obsolete }, obsolete ? 'Marked obsolete.' : 'In use again.') }, obsolete ? 'Mark obsolete' : 'Use again'));
    actions.push(h('button', { class: 'danger', onclick: () => this.confirmDelete(d, { $type: 'DeleteComponentDesignCommand', TargetEntityId: faction, DesignId: d.Id }) }, 'Delete'));
    return [h('h3', null, d.Name), h('p', { class: 'dim' }, d.TemplateName), componentFacts(d),
      Object.keys(d.DisplayStats ?? {}).length ? table(['Stat', 'Value'], Object.entries(d.DisplayStats).map(([k, v]) => [k, count(v)])) : null,
      d.ResourceCosts?.length ? table(['Resource', 'Amount'], d.ResourceCosts.map(r => [r.Name, count(r.Amount)])) : null,
      h('p', { class: 'dz-actions' }, actions)];
  }

  edit(tab, then) { this.show(tab); then(this.views[tab]); }

  confirmDelete(d, command) {
    if (confirm(`Delete ${d.Name}? Ships and parts already built keep it.`)) this.act(command, 'Deleted.');
  }

  async act(command, done) {
    const result = await this.host.command(command);
    if (result?.Accepted) { this.host.say(done); this.picked = command.$type.startsWith('Delete') ? null : this.picked; }
    else this.host.say(result?.RejectionReason || 'The server refused.', true);
  }
}

export function componentFacts(d) {
  return facts([
    ['Mass', mass(d.MassPerUnit)], ['Volume', d.VolumePerUnit != null ? `${count(d.VolumePerUnit)} m³` : null],
    ['Cost', money(d.CreditCost)], ['Build points', count(d.IndustryPoints)], ['Research', count(d.ResearchCost)],
    ['Crew', d.CrewRequired ? count(d.CrewRequired) : null], ['Berths', d.Berths ? count(d.Berths) : null],
    ['Officer slots', d.OfficerSlots ? count(d.OfficerSlots) : null], ['Build energy', d.EnergyCost ? `${count(d.EnergyCost)} kWh` : null],
    ['Needs research', d.NeedsResearch ? 'Yes' : null],
  ]);
}

export function designersButton() { return $('designers-open'); }
