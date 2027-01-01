// The Research panel: the labs with their scientists, funding and queues, and the tech tree with what each tech opens.
// Labs are entities carrying a ResearcherView; the techs come in the ResearchChanged event.

import { bar, facts, h } from '../dom.js';
import { count, money, num } from '../format.js';
import { techGraph } from './tech-graph.js';

const ui = { lab: null, category: '', tech: null, filter: '', view: 'list' };

/** Every lab of ours the faction knows of. */
export function labs(galaxy) {
  const found = [];
  for (const system of galaxy.systems.values())
    for (const entity of system.entities.values())
      if (entity.views.ResearcherView && entity.relation === 'Owned') found.push(entity);
  return found.sort((a, b) => a.views.ResearcherView.LocationName.localeCompare(b.views.ResearcherView.LocationName) || a.id - b.id);
}

function state(tech, entry, queued) {
  if (entry?.Locked) return 'locked';
  if (tech && num(tech.Level) >= num(tech.MaxLevel)) return 'done';
  if (queued.has(entry?.Id ?? tech?.Id)) return 'queued';
  if (tech && num(tech.ResearchProgress) > 0) return 'progress';
  return 'open';
}

const STATE_TEXT = { locked: 'Locked', done: 'Done', queued: 'Queued', progress: 'In progress', open: 'Available' };

function labBlock(lab, research, ctx) {
  const v = lab.views.ResearcherView, techs = new Map((research?.Techs ?? []).map(t => [t.Id, t]));
  const cmd = (type, more) => ({ $type: type, TargetEntityId: lab.id, ...more });
  const free = (research?.Scientists ?? []).filter(s => !labsOf(ctx).some(l => l.views.ResearcherView.ScientistId === s.Id));
  return h('details', { 'data-key': `lab-${lab.id}`, class: 'ce-section', open: ui.lab === lab.id },
    h('summary', { onclick: () => { ui.lab = ui.lab === lab.id ? null : lab.id; } }, `${v.DesignName} · ${v.LocationName} · ${v.TechQueue.length} queued`),
    facts([
      ['Scientist', v.ScientistName || 'Nobody'],
      ['Points a day', v.PointsPerDay && num(v.PointsPerDay.Value).toFixed(1)],
      ['Cost a month', v.CostPerMonth != null ? money(v.CostPerMonth) : null],
      ['Funding', `${v.FundingLevel} of 5`],
    ]),
    h('div', { class: 'ce-buttons' },
      h('label', { for: `fund-${lab.id}` }, 'Funding'),
      h('select', { id: `fund-${lab.id}`, 'data-key': `fund-${lab.id}`, onchange: e => ctx.send([cmd('SetResearchFundingCommand', { FundingLevel: Number(e.target.value) })], 'Funding changed.') },
        [0, 1, 2, 3, 4, 5].map(n => h('option', { value: n, selected: n === num(v.FundingLevel) }, String(n)))),
      v.ScientistId != null
        ? h('button', { onclick: () => ctx.send([cmd('UnassignScientistCommand', { ScientistId: v.ScientistId })], 'The scientist has left the lab.') }, 'Remove scientist')
        : free.length > 0 && h('select', { 'data-key': `sci-${lab.id}`, 'aria-label': 'Assign a scientist',
          onchange: e => e.target.value && ctx.send([cmd('AssignScientistCommand', { ScientistId: Number(e.target.value) })], 'The scientist is assigned.') },
          h('option', { value: '' }, 'Assign a scientist…'), free.map(s => h('option', { value: s.Id }, s.Name)))),
    v.TechQueue.length === 0 ? h('p', { class: 'dim' }, 'The queue is empty. Choose a tech below and add it.')
      : h('ol', { class: 'ce-queue' }, v.TechQueue.map((id, i) => {
        const t = techs.get(id);
        return h('li', null,
          h('span', { class: 'line' }, h('span', null, t?.DisplayName ?? id), h('span', { class: 'dim' }, i === 0 ? 'active' : '')),
          t && bar(num(t.ResearchProgress) / Math.max(1, num(t.ResearchCost)), `${count(t.ResearchProgress)} of ${count(t.ResearchCost)}`),
          h('div', { class: 'ce-buttons' },
            h('button', { disabled: i === 0, onclick: () => ctx.send([cmd('MoveTechInQueueCommand', { TechId: id, MoveUp: true })], 'Moved up.') }, '▲'),
            h('button', { disabled: i === v.TechQueue.length - 1, onclick: () => ctx.send([cmd('MoveTechInQueueCommand', { TechId: id, MoveUp: false })], 'Moved down.') }, '▼'),
            h('button', { class: 'danger', onclick: () => ctx.send([cmd('RemoveTechFromQueueCommand', { TechId: id })], 'Removed from the queue.') }, 'Remove')));
      })));
}

let labsOf = () => [];

function treeView(research, allLabs, ctx) {
  const tree = research.Tree?.length ? research.Tree : (research.Techs ?? []).map(t => ({ ...t, Name: t.DisplayName, Locked: false, Opens: [] }));
  const techs = new Map((research.Techs ?? []).map(t => [t.Id, t]));
  const queued = new Set(allLabs.flatMap(l => l.views.ResearcherView.TechQueue));
  const openedBy = new Map();
  for (const e of tree) for (const o of e.Opens ?? []) { if (!openedBy.has(o.Id)) openedBy.set(o.Id, []); openedBy.get(o.Id).push({ from: e, level: o.Level }); }
  const categories = research.Categories ?? [];
  const filter = ui.filter.toLowerCase();
  const shown = tree.filter(e => (!ui.category || e.CategoryId === ui.category) && (!filter || e.Name.toLowerCase().includes(filter)));
  const chosen = tree.find(e => e.Id === ui.tech);
  const counts = { done: 0, progress: 0, open: 0, locked: 0, queued: 0 };
  for (const e of tree) counts[state(techs.get(e.Id), e, queued)]++;
  return [
    h('p', { class: 'dim' }, `${counts.done} done, ${counts.progress} in progress, ${counts.queued} queued, ${counts.open} available, ${counts.locked} locked.`),
    h('div', { class: 'ev-toggle', role: 'group', 'aria-label': 'Tech view' }, [['list', 'List'], ['graph', 'Graph']].map(([key, label]) =>
      h('button', { 'data-key': `tech-view-${key}`, class: ui.view === key ? 'primary' : null, 'aria-pressed': String(ui.view === key), onclick: () => { ui.view = key; ctx.redraw(); } }, label))),
    ui.view === 'graph' && techGraph({ tree, techs, categories, stateOf: e => state(techs.get(e.Id), e, queued), chosen: ui.tech,
      choose: id => { ui.tech = id; ctx.redraw(); }, redraw: ctx.redraw }),
    ui.view === 'list' && h('div', { class: 'ce-buttons' },
      h('select', { 'data-key': 'tech-cat', 'aria-label': 'Category', onchange: e => { ui.category = e.target.value; ctx.redraw(); } },
        h('option', { value: '' }, 'All categories'), categories.map(c => h('option', { value: c.Id, selected: c.Id === ui.category }, c.Name))),
      h('input', { 'data-key': 'tech-filter', type: 'search', placeholder: 'Find a tech', value: ui.filter, oninput: e => { ui.filter = e.target.value; ctx.redraw(); } })),
    ui.view === 'list' && h('ul', { class: 'ce-tree' }, shown.map(e => {
      const s = state(techs.get(e.Id), e, queued);
      return h('li', { class: `ce-tech ce-${s}${e.Id === ui.tech ? ' ce-chosen' : ''}` },
        h('button', { 'data-key': `tech-${e.Id}`, onclick: () => { ui.tech = e.Id === ui.tech ? null : e.Id; ctx.redraw(); } },
          `${e.Name} ${num(e.Level)}/${num(e.MaxLevel)}`),
        h('span', { class: 'dim' }, ` ${STATE_TEXT[s]}`));
    })),
    chosen && techDetail(chosen, techs.get(chosen.Id), openedBy.get(chosen.Id) ?? [], allLabs, state(techs.get(chosen.Id), chosen, queued), ctx),
  ];
}

function techDetail(entry, tech, from, allLabs, s, ctx) {
  const lab = allLabs.find(l => l.id === ui.lab) ?? allLabs[0];
  return h('div', { class: 'ce-techcard' },
    h('h4', null, entry.Name),
    h('p', null, tech?.Description || entry.Description || ''),
    facts([
      ['Category', entry.CategoryName],
      ['Level', `${num(entry.Level)} of ${num(entry.MaxLevel)}`],
      ['Cost', tech && count(tech.ResearchCost)],
      ['Progress', tech && num(tech.ResearchProgress) > 0 && count(tech.ResearchProgress)],
    ]),
    from.length > 0 && h('p', null, 'Opened by: ', from.map((f, i) => [i ? ', ' : '', h('button', { class: 'link', onclick: () => { ui.tech = f.from.Id; ctx.redraw(); } }, `${f.from.Name} ${f.level}`)])),
    (entry.Opens ?? []).length > 0 && h('p', null, 'Opens: ', entry.Opens.map((o, i) => `${i ? ', ' : ''}${o.Name} (at ${o.Level})`).join('')),
    tech?.NextLevelUnlocks?.length > 0 && h('p', { class: 'dim' }, `Next level unlocks: ${tech.NextLevelUnlocks.join(', ')}`),
    lab && s !== 'locked' && s !== 'done' && h('button', { class: 'primary', 'data-key': 'tech-add',
      onclick: () => ctx.send([{ $type: 'AddTechToQueueCommand', TargetEntityId: lab.id, TechId: entry.Id }], `Queued at ${lab.views.ResearcherView.DesignName}.`) },
    `Add to ${lab.views.ResearcherView.DesignName} at ${lab.views.ResearcherView.LocationName}`));
}

/** The whole panel. */
export function researchPanel(galaxy, ctx) {
  const all = labs(galaxy);
  labsOf = () => all;
  const research = galaxy.research;
  return [
    h('h3', null, 'Labs'),
    all.length ? all.map(l => labBlock(l, research, ctx)) : h('p', { class: 'empty' }, 'We have no research labs.'),
    h('h3', null, 'Technologies'),
    research ? treeView(research, all, ctx) : h('p', { class: 'empty' }, 'Waiting for the research state.'),
  ];
}
