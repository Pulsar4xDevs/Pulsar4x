// The Production panel: every production line of every colony, its jobs, and new jobs from the line's catalog.
// Orders go out as the same GameCommands the desktop ProductionPanel sends.

import { bar, h } from '../dom.js';
import { count, num, short } from '../format.js';

// What the player is typing into each line's "new job" form; kept here so a rebuild of the panel does not lose it.
const drafts = new Map();

function draft(lineKey) {
  if (!drafts.has(lineKey)) drafts.set(lineKey, { design: '', quantity: 1, repeat: false, install: false });
  return drafts.get(lineKey);
}

function kind(line) {
  if (line.IsShipyard) return line.IsOrbital ? 'Orbital shipyard' : 'Shipyard';
  if (line.Farm) return 'Farm';
  if (line.IsZeroG) return 'Zero-G line';
  return line.IsOrbital ? 'Orbital line' : 'Ground line';
}

function jobRow(colonyId, line, job, index, ctx) {
  const cmd = (type, more) => ({ $type: type, TargetEntityId: colonyId, ProductionLineId: line.Id, JobId: job.JobId, ...more });
  const missing = [...(job.MissingInputs ?? []).map(m => `${m.Name} short ${count(m.Short)}`), ...(job.MissingResources ? (job.RemainingRequirements ?? []).map(r => `${r.Name} ×${count(r.Amount)}`) : [])].filter(Boolean);
  const label = job.Refit ? 'refit' : job.Recycle ? 'recycle' : job.Repeat ? 'repeating' : `${num(job.NumberCompleted)} of ${num(job.NumberOrdered)}`;
  return h('div', { class: 'ce-job' },
    h('span', { class: 'line' }, h('span', null, job.Name), h('span', { class: 'dim' }, label)),
    bar(num(job.PercentComplete) / 100, `${Math.round(num(job.PercentComplete))}% · ${count(job.ProductionPointsLeft)} pts left`),
    job.Status && h('p', { class: 'dim' }, job.Status),
    (job.WaitReason || job.FundsReason || job.CrewWarning) && h('p', { class: 'warn' }, job.WaitReason || job.FundsReason || job.CrewWarning),
    missing.length > 0 && h('p', { class: 'warn ce-missing' }, `Missing: ${missing.join(', ')}`),
    h('div', { class: 'ce-buttons' },
      h('button', { 'data-key': `up-${job.JobId}`, disabled: index === 0, title: 'Move up',
        onclick: () => ctx.send([cmd('ChangeIndustryJobPriorityCommand', { Delta: -1 })], 'Moved up.') }, '▲'),
      h('button', { 'data-key': `down-${job.JobId}`, disabled: index === line.Jobs.length - 1, title: 'Move down',
        onclick: () => ctx.send([cmd('ChangeIndustryJobPriorityCommand', { Delta: 1 })], 'Moved down.') }, '▼'),
      !job.Refit && !job.Recycle && h('button', { 'data-key': `repeat-${job.JobId}`,
        onclick: () => ctx.send([cmd('EditIndustryJobCommand', { Quantity: num(job.NumberOrdered), Repeat: !job.Repeat })], job.Repeat ? 'It will stop repeating.' : 'It will repeat.') },
        job.Repeat ? 'Stop repeating' : 'Repeat'),
      h('button', { 'data-key': `cancel-${job.JobId}`, class: 'danger',
        onclick: () => ctx.send([cmd('CancelIndustryJobCommand')], 'The job is cancelled.') }, 'Cancel')));
}

function newJobForm(colonyId, line, ctx) {
  const key = `${colonyId}/${line.Id}`, d = draft(key);
  const items = line.Constructibles ?? [];
  if (!items.length) return h('p', { class: 'dim' }, 'Nothing this line can make.');
  if (!items.some(i => i.DesignId === d.design)) d.design = items[0].DesignId;
  const chosen = items.find(i => i.DesignId === d.design);
  return h('form', { class: 'ce-form', onsubmit: e => {
    e.preventDefault();
    ctx.send([{ $type: 'QueueIndustryJobCommand', TargetEntityId: colonyId, ProductionLineId: line.Id, DesignId: d.design,
      Quantity: Math.max(1, d.quantity | 0), Repeat: d.repeat, AutoInstall: d.install && !!chosen?.CanAutoInstall }], 'The job is queued.');
  } },
    h('select', { 'data-key': `design-${key}`, 'aria-label': 'What to make', onchange: e => { d.design = e.target.value; ctx.redraw(); } },
      items.map(i => h('option', { value: i.DesignId, selected: i.DesignId === d.design }, `${i.Name} (${short(num(i.IndustryPointsPerUnit))} pts)`))),
    h('input', { 'data-key': `qty-${key}`, type: 'number', min: 1, value: String(d.quantity), 'aria-label': 'How many', class: 'ce-num',
      oninput: e => { d.quantity = parseInt(e.target.value, 10) || 1; } }),
    h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: d.repeat, onchange: e => { d.repeat = e.target.checked; } }), ' Repeat'),
    chosen?.CanAutoInstall && h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: d.install, onchange: e => { d.install = e.target.checked; } }), ' Install'),
    h('button', { class: 'primary', type: 'submit', 'data-key': `queue-${key}` }, 'Queue'),
    chosen && num(chosen.LinePointsPerDay) > 0 && h('p', { class: 'dim' },
      `About ${short(num(chosen.IndustryPointsPerUnit) / num(chosen.LinePointsPerDay))} days each at ${short(num(chosen.LinePointsPerDay))} pts/day.`));
}

function constructionQueue(colonyId, view, ctx) {
  const queue = view?.BuildQueue ?? [];
  if (!view) return null;
  return h('details', { 'data-key': `construction-${colonyId}`, class: 'ce-section' },
    h('summary', null, `Construction queue · ${queue.length || 'empty'} · ${short(num(view.PointsPerDay))} pts/day`),
    queue.map((j, i) => h('div', { class: 'ce-job' },
      h('span', { class: 'line' }, h('span', null, j.Name), h('span', { class: 'dim' }, [j.Kind, j.TargetName].filter(Boolean).join(' · '))),
      bar(num(j.Progress), `${Math.round(num(j.Progress) * 100)}%`),
      j.DesignId && h('div', { class: 'ce-buttons' },
        h('button', { disabled: i === 0, onclick: () => ctx.send([{ $type: 'MoveConstructionJobCommand', TargetEntityId: colonyId, QueueIndex: i, MoveUp: true, DesignId: j.DesignId, ComponentId: j.ComponentId ?? null }], 'Moved up.') }, '▲'),
        h('button', { disabled: i === queue.length - 1, onclick: () => ctx.send([{ $type: 'MoveConstructionJobCommand', TargetEntityId: colonyId, QueueIndex: i, MoveUp: false, DesignId: j.DesignId, ComponentId: j.ComponentId ?? null }], 'Moved down.') }, '▼'),
        h('button', { class: 'danger', onclick: () => ctx.send([{ $type: 'RemoveConstructionJobCommand', TargetEntityId: colonyId, QueueIndex: i, DesignId: j.DesignId, ComponentId: j.ComponentId ?? null }], 'Removed.') }, 'Remove')))));
}

/** The whole panel. */
export function productionPanel(galaxy, ctx) {
  const colonies = galaxy.colonies().filter(c => c.entity.views.IndustryView || c.entity.views.ConstructionView);
  if (!colonies.length) return h('p', { class: 'empty' }, 'No colony of ours has production lines.');
  return colonies.map(({ system, entity }) => {
    const lines = entity.views.IndustryView?.ProductionLines ?? [];
    const busy = lines.filter(l => l.Jobs.length).length;
    return h('details', { 'data-key': `prod-${entity.id}`, class: 'ce-section', open: true },
      h('summary', null, `${entity.name} · ${system.name} · ${busy} of ${lines.length} lines busy`),
      entity.views.IndustryView?.IndustryHeadName && h('p', { class: 'dim' }, `Industry head: ${entity.views.IndustryView.IndustryHeadName}`),
      lines.map(line => h('details', { 'data-key': `line-${entity.id}-${line.Id}`, class: 'ce-line', open: line.Jobs.length > 0 },
        h('summary', null, `${line.Name} · ${kind(line)} · ${short(num(line.CurrentRatePerDay))} pts/day`),
        line.IsShipyard && num(line.SlipSize) > 0 && h('p', { class: 'dim' }, `Slip size ${short(num(line.SlipSize))} t`),
        line.RepeatItemName && h('p', { class: 'dim' }, `Practised at ${line.RepeatItemName}: +${Math.round(num(line.RepeatBonus) * 100)}%`),
        line.Jobs.length ? line.Jobs.map((j, i) => jobRow(entity.id, line, j, i, ctx)) : h('p', { class: 'dim' }, 'Idle.'),
        newJobForm(entity.id, line, ctx))),
      constructionQueue(entity.id, entity.views.ConstructionView, ctx));
  });
}
