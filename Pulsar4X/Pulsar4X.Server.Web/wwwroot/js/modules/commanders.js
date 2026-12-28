// The People tab: the faction's officers, scientists and administrators with their rank, skills and post; every open seat on our
// ships, fleets and colonies with a one-click picker; free agents to hire; and the officers' messages.
// Seating is the server's: it says why when a seat or person does not fit.

import { facts, h, table } from '../dom.js';
import { date, time, words } from '../format.js';

const KINDS = ['Navy', 'Civilian', 'Scientist', 'Ground'];
const KIND_NAMES = { Navy: 'Naval officers', Civilian: 'Administrators', Scientist: 'Scientists', Ground: 'Ground officers' };

const ui = { kind: 'All', open: null };

/** A select showing `value`: set after its options are in, which h() cannot do. Used by the other two modules too. */
export function select(attributes, ...options) {
  const { value, ...rest } = attributes;
  const element = h('select', rest, ...options);
  if (value != null) element.value = value;
  return element;
}

function person(galaxy, id) { return galaxy.commanders.find(c => c.Id === id); }

/** A select of people of one kind, the free ones first. Choosing one sends the command made by `make`. */
function picker(galaxy, key, kind, current, label, make, ctx) {
  const people = galaxy.commanders.filter(c => c.Kind === kind)
    .sort((a, b) => Number(a.IsAssigned) - Number(b.IsAssigned) || b.Rank - a.Rank || a.Name.localeCompare(b.Name));
  return select({
    'data-key': key, 'aria-label': label, value: current != null ? String(current) : '',
    onchange: e => { const id = e.target.value === '' ? -1 : +e.target.value; const [command, done] = make(id); ctx.send([command], done); },
  },
  h('option', { value: '' }, current != null ? 'Nobody (empty the seat)' : 'Seat someone…'),
  people.map(c => h('option', { value: c.Id }, `${c.Name}${c.RankName ? `, ${c.RankName}` : ''}${c.IsAssigned && c.Id !== current ? ` (now ${c.AssignmentName ?? 'posted'})` : ''}`)));
}

/** The officer seats of a ship, station or colony, each with its picker. Also used by the ship inspector. */
export function seatRows(galaxy, entityId, seats, ctx) {
  return h('ul', { class: 'sf-seats' }, seats.map(s => h('li', { class: s.OfficerId == null ? 'sf-open' : null },
    h('span', null, h('strong', null, words(s.Role)), s.Active ? '' : ' (backup)', h('span', { class: 'dim' }, ` ${s.RoomName}${s.RoomWorking ? '' : ', room not working'}`),
      s.OfficerId != null && h('span', { class: 'dim' }, ` · skill ${s.SkillPoints}`)),
    s.Role === 'Market' || s.Role === 'Industry'
      ? picker(galaxy, `seat${entityId}-${s.SeatId}`, 'Civilian', s.OfficerId, `${s.Role} head`, id => id < 0
        ? [{ $type: s.Role === 'Market' ? 'UnseatMarketHeadCommand' : 'UnseatIndustryHeadCommand', TargetEntityId: entityId }, 'The seat is empty.']
        : [{ $type: s.Role === 'Market' ? 'SeatMarketHeadCommand' : 'SeatIndustryHeadCommand', TargetEntityId: entityId, CommanderId: id }, `${person(galaxy, id)?.Name} takes the seat.`], ctx)
      : picker(galaxy, `seat${entityId}-${s.SeatId}`, 'Navy', s.OfficerId, `${s.Role} seat`, id => [
        { $type: 'AssignOfficerSeatCommand', TargetEntityId: entityId, SeatId: s.SeatId, CommanderId: id },
        id < 0 ? 'The seat is empty.' : `${person(galaxy, id)?.Name} takes the ${words(s.Role).toLowerCase()} seat.`], ctx))));
}

/** A captain's chair: the ship's whole command, through AssignCaptainCommand. */
export function captainPicker(galaxy, shipId, current, ctx) {
  return picker(galaxy, `cap${shipId}`, 'Navy', current, 'Captain', id => [{ $type: 'AssignCaptainCommand', TargetEntityId: shipId, CommanderId: id },
    id < 0 ? 'The captain leaves the chair.' : `${person(galaxy, id)?.Name} takes command.`], ctx);
}

/** Every seat of ours with nobody in it. */
function openSeats(galaxy) {
  const rows = [];
  for (const { unit, fleet, type } of galaxy.units()) {
    if (type !== 'ship' || unit.Automated || unit.HasCaptainSeat === false) continue;
    if (unit.CommanderId == null) rows.push({ key: `c${unit.Id}`, what: `Captain of ${unit.Name}`, where: fleet ? fleet.Name : 'no fleet', kind: 'Navy', ship: unit });
  }
  for (const system of galaxy.systems.values())
    for (const e of system.entities.values()) {
      if (e.relation !== 'Owned') continue;
      for (const s of e.views.OfficerSeatsView?.Seats ?? [])
        if (s.OfficerId == null && !(s.Role === 'Captain' && s.Active)) rows.push({ key: `s${e.id}-${s.SeatId}`, what: `${words(s.Role)} on ${e.name}`, where: s.RoomName, entity: e, seat: s });
      const c = e.views.ColonyView;
      if (!c) continue;
      if (c.HasAdministrativePost && c.AdministratorId < 0) rows.push({ key: `a${e.id}`, what: `Administrator of ${e.name}`, where: system.name, kind: 'Civilian', colony: e, post: 'admin' });
      if (!c.IndustrySeatRefusal && c.IndustryHeadId < 0 && !(e.views.OfficerSeatsView?.Seats ?? []).some(s => s.Role === 'Industry'))
        rows.push({ key: `i${e.id}`, what: `Industry head of ${e.name}`, where: system.name, kind: 'Civilian', colony: e, post: 'industry' });
      if (!c.MarketSeatRefusal && c.MarketHeadId < 0 && !(e.views.OfficerSeatsView?.Seats ?? []).some(s => s.Role === 'Market'))
        rows.push({ key: `m${e.id}`, what: `Market head of ${e.name}`, where: system.name, kind: 'Civilian', colony: e, post: 'market' });
    }
  return rows;
}

function colonyPost(galaxy, row, ctx) {
  const id = row.colony.id;
  const make = { admin: p => ({ $type: 'AssignAdministratorCommand', TargetEntityId: id, CommanderId: p }), industry: p => ({ $type: 'SeatIndustryHeadCommand', TargetEntityId: id, CommanderId: p }), market: p => ({ $type: 'SeatMarketHeadCommand', TargetEntityId: id, CommanderId: p }) }[row.post];
  return picker(galaxy, row.key, 'Civilian', null, row.what, p => [make(p), `${person(galaxy, p)?.Name} is the new ${row.what.split(' of ')[0].toLowerCase()}.`], ctx);
}

/** What a person can be given from their card: the seats of their kind that are open. */
function postsFor(galaxy, c, seats, ctx) {
  const fit = seats.filter(s => (s.kind ?? 'Navy') === c.Kind);
  if (!fit.length || (c.Kind !== 'Navy' && c.Kind !== 'Civilian')) return null;
  const key = `post${c.Id}`;
  return h('div', { class: 'pair' },
    select({ 'data-key': key, 'aria-label': `Post for ${c.Name}`, onchange: e => {
      const row = fit.find(s => s.key === e.target.value);
      if (!row) return;
      const command = row.ship ? { $type: 'AssignCaptainCommand', TargetEntityId: row.ship.Id, CommanderId: c.Id }
        : row.seat ? { $type: 'AssignOfficerSeatCommand', TargetEntityId: row.entity.id, SeatId: row.seat.SeatId, CommanderId: c.Id }
        : { $type: { admin: 'AssignAdministratorCommand', industry: 'SeatIndustryHeadCommand', market: 'SeatMarketHeadCommand' }[row.post], TargetEntityId: row.colony.id, CommanderId: c.Id };
      ctx.send([command], `${c.Name}: ${row.what}.`);
    } }, h('option', { value: '' }, c.IsAssigned ? 'Move to an open seat…' : 'Give a post…'), fit.map(s => h('option', { value: s.key }, s.what))));
}

function card(galaxy, c, seats, ctx) {
  return h('details', { 'data-key': `p${c.Id}`, class: 'sf-person' },
    h('summary', null, h('span', { class: 'line' },
      h('span', null, c.Name, h('span', { class: 'dim' }, ` ${c.RankName ?? `rank ${c.Rank}`}`)),
      h('span', { class: c.IsAssigned ? 'dim' : 'warn' }, c.IsAssigned ? (c.AssignmentName ?? 'Posted') : 'Unassigned'))),
    facts([
      ['Kind', words(c.Kind)],
      ['Experience', `${c.Experience} of ${c.ExperienceCap}`],
      ['Commissioned', date(time(c.CommissionedOn)).slice(0, 10)],
      ['Ranked', date(time(c.RankedOn)).slice(0, 10)],
    ]),
    (c.Domains ?? []).length > 0 && table(['Skill', 'Points', 'Cap'], c.Domains.map(d => [d.Line ? `${d.Name}: ${d.Line}` : d.Name, String(d.Points), String(d.Cap)])),
    (c.Bonuses ?? []).length > 0 && h('ul', { class: 'plain' }, c.Bonuses.map(b => h('li', null, `${b.Name}${b.FilterName ? ` (${b.FilterName})` : ''}: ${b.Value >= 0 ? '+' : ''}${b.IsPercentage ? `${Math.round(b.Value * 100)}%` : b.Value}`))),
    (c.Skills ?? []).length > 0 && h('ul', { class: 'plain' }, c.Skills.map(s => h('li', null, h('strong', null, s.Name), ` ${s.Line}`))),
    (c.Doctrine ?? []).length > 0 && h('ul', { class: 'plain dim' }, c.Doctrine.map(d => h('li', null, `${d.Axis}: ${d.Label}. ${d.Line}`))),
    postsFor(galaxy, c, seats, ctx),
    h('p', { class: 'buttons' }, h('button', { class: 'quiet', 'data-key': `dismiss${c.Id}`, onclick: () => {
      if (confirm(`Dismiss ${c.Name}? They leave every post and our service at once.`)) ctx.send([{ $type: 'DismissCommanderCommand', TargetEntityId: c.Id }], `${c.Name} is dismissed.`);
    } }, 'Dismiss')));
}

export function peoplePanel(galaxy, ctx) {
  const all = galaxy.commanders ?? [], seats = openSeats(galaxy);
  const shown = all.filter(c => ui.kind === 'All' || c.Kind === ui.kind)
    .sort((a, b) => a.Kind.localeCompare(b.Kind) || b.Rank - a.Rank || a.Name.localeCompare(b.Name));
  const comms = (galaxy.comms?.Messages ?? []).filter(m => !m.Dismissed).slice().reverse();
  const free = all.filter(c => !c.IsAssigned).length;
  return [
    h('header', { class: 'title' }, h('h3', null, 'People'), h('span', { class: 'dim' }, `${all.length} in service, ${free} free`)),

    h('details', { 'data-key': 'seats', open: true }, h('summary', null, 'Open seats', h('span', { class: seats.length ? 'warn' : 'dim' }, seats.length ? `${seats.length}` : 'none')),
      seats.length ? h('ul', { class: 'sf-seats' }, seats.map(s => h('li', { class: 'sf-open' },
        h('span', null, h('strong', null, s.what), h('span', { class: 'dim' }, ` ${s.where}`)),
        s.ship ? captainPicker(galaxy, s.ship.Id, null, ctx)
          : s.seat ? seatRows(galaxy, s.entity.id, [s.seat], ctx).firstChild.lastChild
          : colonyPost(galaxy, s, ctx))))
        : h('p', { class: 'dim' }, 'Every seat on our ships and colonies is filled.')),

    h('details', { 'data-key': 'roster', open: true }, h('summary', null, 'Roster', h('span', { class: 'dim' }, `${shown.length}`)),
      h('div', { class: 'pair' }, h('label', { for: 'people-kind' }, 'Show'),
        select({ id: 'people-kind', 'data-key': 'kind', value: ui.kind, onchange: e => { ui.kind = e.target.value; ctx.refresh(); } },
          h('option', { value: 'All' }, 'Everyone'), KINDS.map(k => h('option', { value: k }, KIND_NAMES[k])))),
      shown.length ? shown.map(c => card(galaxy, c, seats, ctx)) : h('p', { class: 'empty' }, 'Nobody of this kind is in our service.')),

    (galaxy.freeAgents ?? []).length > 0 && h('details', { 'data-key': 'agents' }, h('summary', null, 'Free agents', h('span', { class: 'dim' }, `${galaxy.freeAgents.length}`)),
      h('ul', { class: 'sf-seats' }, galaxy.freeAgents.map(a => h('li', null,
        h('span', null, h('strong', null, a.Name), h('span', { class: 'dim' }, ` ${a.RankName ?? words(a.Kind)}, from ${a.FormerFactionName || 'unknown'}, until ${date(time(a.AvailableUntil)).slice(0, 10)}`)),
        h('button', { 'data-key': `hire${a.Id}`, onclick: () => ctx.send([{ $type: 'HireFreeAgentCommand', TargetEntityId: ctx.factionId(), CommanderId: a.Id }], `${a.Name} joins us.`) }, 'Hire'))))),

    academies(galaxy, ctx),

    h('details', { 'data-key': 'comms' }, h('summary', null, 'Officers’ messages', h('span', { class: comms.some(m => !m.Read) ? 'warn' : 'dim' }, `${comms.filter(m => !m.Read).length} unread`)),
      comms.length ? h('ul', { class: 'sf-comms' }, comms.map(m => h('li', { class: m.Read ? 'dim' : null },
        h('span', { class: 'line' }, h('strong', null, m.Title), h('time', null, date(time(m.PostedOn)))),
        h('p', null, `${m.SpeakerName}${m.SpeakerTitle ? `, ${m.SpeakerTitle}` : ''}: ${m.Body}`),
        m.ActionHint && h('p', { class: 'dim' }, m.ActionHint),
        h('p', { class: 'buttons' },
          m.FocusEntityId != null && h('button', { class: 'quiet', 'data-key': `focus${m.Id}`, onclick: () => ctx.goTo(m.FocusSystemId, m.FocusEntityId) }, m.FocusName ? `Show ${m.FocusName}` : 'Show'),
          !m.Read && h('button', { class: 'quiet', 'data-key': `read${m.Id}`, onclick: () => ctx.send([{ $type: 'MarkCommsReadCommand', TargetEntityId: ctx.factionId(), MessageId: m.Id }], 'Marked read.') }, 'Mark read'),
          h('button', { class: 'quiet', 'data-key': `ack${m.Id}`, onclick: () => ctx.send([{ $type: 'DismissCommsCommand', TargetEntityId: ctx.factionId(), MessageId: m.Id }], 'Acknowledged.') }, 'Acknowledge')))))
        : h('p', { class: 'dim' }, 'No messages.')),
  ];
}

/** Naval academies on our colonies: their classes, and sending a free officer through the command course. */
function academies(galaxy, ctx) {
  const rows = [];
  for (const { entity } of galaxy.colonies())
    for (const a of entity.views.NavalAcademyView?.Academies ?? []) rows.push({ colony: entity, academy: a });
  if (!rows.length) return null;
  const freeNavy = galaxy.commanders.filter(c => c.Kind === 'Navy' && !c.IsAssigned);
  return h('details', { 'data-key': 'academies' }, h('summary', null, 'Academies', h('span', { class: 'dim' }, `${rows.length}`)),
    rows.map(({ colony, academy: a }) => h('div', { class: 'block' },
      h('h5', null, colony.name, h('span', { class: 'dim' }, ` ${a.SeatsInUse} of ${a.ClassSize} officer seats, ${a.CrewSeatsInUse} of ${a.CrewSeats} crew seats`)),
      a.Cohorts.length > 0 && table(['Course', 'People', 'Graduates'], a.Cohorts.map(c => [words(c.Course), String(c.Count), date(time(c.Graduation)).slice(0, 10)])),
      a.FundsReason && h('p', { class: 'warn' }, a.FundsReason),
      h('p', { class: 'buttons' },
        h('button', { 'data-key': `class${a.ComponentId}`, onclick: () => ctx.send([{ $type: 'TrainAcademyClassCommand', TargetEntityId: colony.id, ComponentId: a.ComponentId, Count: Math.max(1, a.ClassSize - a.SeatsInUse) }], 'A class of recruits starts.') }, 'Train recruits'),
        a.CrewSeats > a.CrewSeatsInUse && h('button', { 'data-key': `crew${a.ComponentId}`, title: a.CrewCourseReason || null, onclick: () => ctx.send([{ $type: 'TrainAcademyCrewCommand', TargetEntityId: colony.id, ComponentId: a.ComponentId, Count: a.CrewSeats - a.CrewSeatsInUse }], 'A crew course starts.') }, 'Train crew')),
      freeNavy.length > 0 && select({ 'data-key': `course${a.ComponentId}`, 'aria-label': 'Command course', onchange: e => e.target.value && ctx.send([{ $type: 'AcademyCommandCourseCommand', TargetEntityId: colony.id, ComponentId: a.ComponentId, CommanderId: +e.target.value }], 'The officer starts the command course.') },
        h('option', { value: '' }, 'Command course for…'), freeNavy.map(c => h('option', { value: c.Id }, c.Name))))));
}
