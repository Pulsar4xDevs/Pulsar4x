// The component designer: a template, its properties, and the design the server works out from them as they change
// (previewComponentDesign: the browser cannot run the template formulas). Saving sends CreateComponentDesignCommand.
// The ordnance designer is this designer showing only the ordnance templates.

import { h, facts, table } from '../dom.js';
import { count, mass, money } from '../format.js';

const NUMERIC = new Set(['GuiSelectionMaxMin', 'GuiSelectionMaxMinInt', 'GuiSelectionMinMaxRange']);
const LISTS = new Set(['GuiTextSelectionFormula', 'GuiTechSelectionList', 'GuiEnumSelectionList']);

export class ComponentDesigner {
  /** @param ctx the Design window's connection; @param accepts which templates this designer offers */
  constructor(ctx, accepts) {
    this.ctx = ctx;
    this.accepts = accepts;
    this.templateId = null;
    this.inputs = [];           // DesignerInput[] as the server last gave them back
    this.preview = null;
    this.name = '';
    this.templateFilter = '';
    this.asked = 0;
    this.element = h('div', { class: 'dz-designer' });
  }

  templates() {
    return (this.ctx.designs()?.Templates ?? []).filter(this.accepts).sort((a, b) => a.Name.localeCompare(b.Name));
  }

  shown() { this.draw(); }
  designsChanged() { this.draw(); }

  /** Copies a saved design in: its template and inputs, and a new name. */
  load(design) {
    this.templateId = design.TemplateId;
    this.inputs = design.PropertyValues ?? [];
    this.name = `${design.Name} copy`;
    this.ask();
  }

  choose(templateId) {
    this.templateId = templateId;
    this.inputs = [];
    this.name = '';
    this.preview = null;
    this.ask();
  }

  /** Sets one input and asks again. The last answer wins; an older one is dropped. */
  set(name, value) {
    const input = typeof value === 'number' ? { PropertyName: name, NumericValue: value } : { PropertyName: name, StringValue: value };
    this.inputs = [...this.inputs.filter(i => i.PropertyName !== name), input];
    clearTimeout(this.wait);
    this.wait = setTimeout(() => this.ask(), 120);
  }

  async ask() {
    if (!this.templateId) { this.draw(); return; }
    const mine = ++this.asked;
    try {
      const answer = await this.ctx.request('previewComponentDesign', { TemplateId: this.templateId, Inputs: this.inputs });
      if (mine !== this.asked) return;
      this.preview = answer;
      if (answer?.Inputs?.length) this.inputs = answer.Inputs;
      if (!this.name && answer?.Name) this.name = answer.Name;
    } catch (e) { this.ctx.say(e.message, true); }
    this.draw();
  }

  async save() {
    const name = this.name.trim();
    if (!name) { this.ctx.say('Give the design a name.', true); return; }
    const result = await this.ctx.command({ $type: 'CreateComponentDesignCommand', TargetEntityId: this.ctx.factionId(), TemplateId: this.templateId, Name: name, Inputs: this.inputs });
    if (result?.Accepted) this.ctx.say(`${name} is saved. Research it before it can be built.`);
    else this.ctx.say(result?.RejectionReason || 'The server refused.', true);
  }

  draw() {
    const focused = this.element.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    const needle = this.templateFilter.toLowerCase();
    const templates = this.templates().filter(t => !needle || `${t.Name} ${t.ComponentType}`.toLowerCase().includes(needle));
    const template = this.templates().find(t => t.Id === this.templateId);
    // replaceChildren writes a null as the text "null": the parts left out are dropped first.
    this.element.replaceChildren(...[
      h('div', { class: 'dz-pick' },
        h('input', { type: 'search', placeholder: 'Find a template', 'aria-label': 'Find a template', value: this.templateFilter, 'data-key': 'filter',
          oninput: e => { this.templateFilter = e.target.value; this.draw(); } }),
        h('ul', { class: 'dz-list' }, templates.length ? templates.map(t => h('li', null, h('button', { 'aria-pressed': String(t.Id === this.templateId),
          title: t.Description, onclick: () => this.choose(t.Id) }, t.Name, h('span', { class: 'dim' }, ` ${t.ComponentType}`))))
          : h('li', { class: 'empty' }, this.templates().length ? 'No template matches.' : 'The faction has no template of this kind yet: research unlocks them.'))),
      template ? this.form(template) : h('p', { class: 'empty' }, 'Choose a template to design from.'),
      template && this.preview ? this.stats() : null,
    ].filter(c => c != null && c !== false));
    if (focused) this.element.querySelector(`[data-key="${CSS.escape(focused)}"]`)?.focus({ preventScroll: true });
  }

  form(template) {
    const p = this.preview;
    const props = (p?.Properties ?? []).filter(x => x.Enabled && x.Hint !== 'GuiTextDisplay');
    return h('div', { class: 'dz-form' },
      h('h3', null, template.Name),
      template.Description ? h('p', { class: 'dim' }, template.Description) : null,
      h('label', { for: 'dz-cname' }, 'Name'),
      h('input', { id: 'dz-cname', 'data-key': 'name', maxlength: 64, value: this.name, oninput: e => { this.name = e.target.value; } }),
      p ? props.map(x => this.control(x)) : h('p', { class: 'dim' }, 'Working it out…'),
      p?.Problem ? h('p', { class: 'bad' }, p.Problem) : null,
      h('p', { class: 'dz-actions' }, h('button', { class: 'primary', disabled: !p || !!p.Problem, onclick: () => this.save() }, 'Save design')));
  }

  control(x) {
    const key = `p:${x.Name}`;
    const label = h('label', { for: key, title: x.Description }, x.Name, x.Unit ? h('span', { class: 'dim' }, ` (${x.Unit})`) : null);
    if (x.Hint === 'GuiCheckbox')
      return h('label', { class: 'check', title: x.Description }, h('input', { type: 'checkbox', 'data-key': key, checked: x.Value === 1,
        onchange: e => this.set(x.Name, e.target.checked ? 1 : 0) }), ` ${x.Name}`);
    if (LISTS.has(x.Hint) && x.Options.length) {
      const current = x.Hint === 'GuiEnumSelectionList' ? String(x.Value ?? '') : x.Text;
      return h('div', { class: 'dz-field' }, label, h('select', { id: key, 'data-key': key,
        onchange: e => this.set(x.Name, x.Hint === 'GuiEnumSelectionList' ? Number(e.target.value) : e.target.value) },
        x.Options.map(o => { const opt = h('option', { value: o.Value }, o.Label); opt.selected = o.Value === current; return opt; })));
    }
    if (NUMERIC.has(x.Hint) && x.Value != null) {
      const step = x.Step > 0 ? x.Step : x.Hint === 'GuiSelectionMaxMinInt' ? 1 : (x.Max - x.Min) / 100 || 'any';
      const fields = [this.number(x.Name, key, x.Value, x.Min, x.Max, step)];
      const paired = x.PairedName && this.inputs.find(i => i.PropertyName === x.PairedName);
      if (paired) fields.push(h('span', { class: 'dim' }, ' to '), this.number(x.PairedName, `${key}:hi`, paired.NumericValue, x.Min, x.Max, step));
      return h('div', { class: 'dz-field', title: x.Description }, label, h('div', { class: 'dz-slider' }, fields));
    }
    return h('div', { class: 'dz-field', title: x.Description }, label, h('span', null, x.Text || (x.Value != null ? count(x.Value) : '-')));
  }

  /** A slider with the number beside it; both send the value. */
  number(name, key, value, min, max, step) {
    const sync = (e, other) => { other.value = e.target.value; this.set(name, Number(e.target.value)); };
    const range = h('input', { type: 'range', id: key, 'data-key': key, min, max, step, value, 'aria-label': name });
    const box = h('input', { type: 'number', 'data-key': `${key}:n`, min, max, step, value, 'aria-label': `${name}, exact` });
    // The slider asks when it is let go: the answer redraws the form, which would end a drag.
    range.oninput = e => { box.value = e.target.value; };
    range.onchange = e => sync(e, box);
    box.onchange = e => sync(e, range);
    return [range, box];
  }

  stats() {
    const p = this.preview;
    const shown = (p.Properties ?? []).filter(x => x.Enabled && x.Hint === 'GuiTextDisplay');
    return h('div', { class: 'dz-stats' },
      h('h3', null, 'The design'),
      facts([
        ['Mass', mass(p.MassPerUnit)], ['Volume', `${count(p.VolumePerUnit)} m³`], ['Cost', money(p.CreditCost)],
        ['Build points', count(p.IndustryPoints)], ['Research', count(p.ResearchCost)], ['Crew', count(p.CrewRequired)],
        ['Build energy', p.EnergyCost ? `${count(p.EnergyCost)} kWh` : null],
      ]),
      shown.length ? table(['Stat', 'Value'], shown.map(x => [x.Name, `${x.Text || (x.Value != null ? count(x.Value) : '-')}${x.Unit ? ` ${x.Unit}` : ''}`])) : null,
      p.ResourceCosts?.length ? [h('h4', null, 'Minerals and materials'), table(['Resource', 'Amount'], p.ResourceCosts.map(r => [r.Name, count(r.Amount)]))] : null,
      p.Description ? h('p', { class: 'dim' }, p.Description) : null);
  }
}
