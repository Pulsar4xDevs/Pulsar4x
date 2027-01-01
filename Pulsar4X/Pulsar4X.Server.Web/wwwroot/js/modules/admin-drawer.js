// The Host / Admin drawer: the clock and the live time rules, a 15-minute join code, the seats, and named save snapshots.
// Anyone may open it and read; only the host's browser may act (the server checks the chat key, see AdminAndSaveView.cs).
import { h } from '../dom.js';

const TRIGGERS = ['Any', 'Majority', 'Host'];
const RESPONSES = ['Pause', 'Slowdown'];

/** "mm:ss" until the expiry, or "expired". */
export function countdown(expiresUtc, now = Date.now()) {
  const left = Math.floor((Date.parse(expiresUtc) - now) / 1000);
  if (!(left > 0)) return 'expired';
  return `${Math.floor(left / 60)}:${String(left % 60).padStart(2, '0')}`;
}

export function bytes(n) {
  if (!(n >= 0)) return '';
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / 1024 / 1024).toFixed(1)} MB`;
}

export function install() {
  let key = null, status = null, code = null, timer = null;

  const toasts = h('div', { class: 'ad-toasts', 'aria-live': 'polite' });
  const toast = (text, kind = 'ok') => {
    const t = h('div', { class: `ad-toast ad-${kind}` }, text);
    toasts.append(t);
    setTimeout(() => t.remove(), 4000);
  };

  async function call(path, body) {
    const headers = key ? { 'X-Chat-Key': key } : {};
    const init = body === undefined ? { headers } : { method: 'POST', headers: { ...headers, 'Content-Type': 'application/json' }, body: JSON.stringify(body) };
    let response;
    try { response = await fetch(path, init); } catch { toast('The server did not answer.', 'bad'); return null; }
    let data = null;
    try { data = await response.json(); } catch { /* no body */ }
    if (response.status === 403) { toast('Only the host may do this.', 'bad'); return null; }
    if (!response.ok) { toast(data?.Reason ?? `Refused (${response.status}).`, 'bad'); return null; }
    if (data && data.Success === false) { toast(data.Reason ?? 'Refused.', 'bad'); return null; }
    return data;
  }

  // ---- The drawer ----
  const badge = h('span', { class: 'ad-role ad-guest' }, 'Guest (Read-Only)');
  const clockLine = h('p', { class: 'ad-line' });
  const pauseButton = h('button', { onclick: () => time('Pause') }, 'Pause');
  const resumeButton = h('button', { class: 'primary', onclick: () => time('Resume') }, 'Resume');
  const stepButton = h('button', { onclick: () => time('StepOnce') }, 'Step');

  const trigger = h('select', { 'aria-label': 'Halt on events of' }, TRIGGERS.map(t => h('option', { value: t }, t)));
  const response = h('select', { 'aria-label': 'Halt response' }, RESPONSES.map(t => h('option', { value: t }, t)));
  const rate = h('input', { type: 'number', min: 1, step: 1, placeholder: 'off', 'aria-label': 'Realtime rate (game seconds per real second)' });
  const maxPause = h('input', { type: 'number', min: 0, step: 1, placeholder: 'no limit', 'aria-label': 'Longest pause (real minutes)' });
  const guestsPause = h('input', { type: 'checkbox' });
  const rulesForm = h('form', { class: 'ad-form', onsubmit: e => { e.preventDefault(); saveRules(); } },
    h('label', null, 'Halt trigger ', trigger), h('label', null, 'Response ', response),
    h('label', null, 'Realtime rate ', rate), h('label', null, 'Max pause (min) ', maxPause),
    h('label', { class: 'check' }, guestsPause, ' Guests may pause'),
    h('button', { type: 'submit', class: 'primary' }, 'Apply rules'));

  const factionPick = h('select', { 'aria-label': 'Faction for the join code' });
  const codeBox = h('div', { class: 'ad-code', hidden: true });
  const seatsBody = h('tbody');
  const snapName = h('input', { type: 'text', maxlength: 48, pattern: '[A-Za-z0-9_\\-]{1,48}', placeholder: 'snapshot-name', 'aria-label': 'Snapshot name' });
  const snapList = h('tbody');
  const snapNote = h('p', { class: 'ad-note' });
  const hostOnly = [pauseButton, resumeButton, stepButton, ...rulesForm.elements, factionPick, snapName];

  const genButton = h('button', { class: 'primary', onclick: makeCode }, 'Make 15-min code');
  const snapButton = h('button', { class: 'primary', onclick: snapshot }, 'Save snapshot');
  hostOnly.push(genButton, snapButton);

  const section = (title, ...body) => h('section', { class: 'ad-section' }, h('h3', null, title), ...body);
  const drawer = h('aside', { id: 'admin-drawer', class: 'ad-drawer', role: 'dialog', 'aria-label': 'Host / Admin', hidden: true },
    h('header', null, h('h2', null, 'Host / Admin ', badge),
      h('button', { class: 'quiet', 'aria-label': 'Close', onclick: () => setOpen(false) }, '×')),
    h('div', { class: 'ad-body' },
      section('Time & Rules', clockLine, h('div', { class: 'ad-row' }, pauseButton, resumeButton, stepButton), rulesForm),
      section('Join Code', h('div', { class: 'ad-row' }, factionPick, genButton), codeBox),
      section('Connected Seats', h('table', { class: 'ad-table' },
        h('thead', null, h('tr', null, ['Faction', 'Player', 'Client', 'Status'].map(t => h('th', null, t)))), seatsBody)),
      section('Save Snapshots', h('div', { class: 'ad-row' }, snapName, snapButton), snapNote, h('table', { class: 'ad-table' },
        h('thead', null, h('tr', null, ['Name', 'Saved', 'Size', ''].map(t => h('th', null, t)))), snapList))),
    toasts);
  document.body.append(drawer);

  const openButton = h('button', { id: 'admin-open', 'aria-controls': 'admin-drawer', 'aria-expanded': 'false', onclick: () => setOpen(drawer.hidden) }, 'Host / Admin');
  const top = document.getElementById('top');
  top?.insertBefore(openButton, document.getElementById('leave'));

  function setOpen(open) {
    drawer.hidden = !open;
    openButton.setAttribute('aria-expanded', String(open));
    if (open) refresh();
  }
  addEventListener('keydown', e => { if (e.key === 'Escape' && !drawer.hidden) setOpen(false); });

  // ---- Drawing ----
  function draw() {
    if (!status) return;
    const host = status.IsHost;
    badge.textContent = host ? 'Host / Admin' : 'Guest (Read-Only)';
    badge.className = `ad-role ${host ? 'ad-host' : 'ad-guest'}`;
    for (const el of hostOnly) el.disabled = !host;
    clockLine.textContent = `${status.GameName} · ${String(status.GameDate).slice(0, 16).replace('T', ' ')} · ${status.IsRunning ? 'running' : 'paused'}`;

    const p = status.TimePolicy ?? {};
    if (document.activeElement?.form !== rulesForm) {
      trigger.value = p.Trigger ?? 'Any';
      response.value = p.Response ?? 'Pause';
      rate.value = p.RealtimeRate ?? '';
      maxPause.value = p.MaxPauseRealMinutes ?? '';
      guestsPause.checked = p.GuestsMayPause !== false;
    }

    const chosen = factionPick.value;
    factionPick.replaceChildren(...status.Seats.map(s => h('option', { value: String(s.FactionId) }, s.FactionName)));
    if (chosen) factionPick.value = chosen;

    seatsBody.replaceChildren(...status.Seats.map(s => h('tr', null,
      h('td', null, s.FactionName, s.IsHost ? h('span', { class: 'ad-tag' }, 'host') : null),
      h('td', null, s.PlayerName ?? '—'), h('td', null, s.Client),
      h('td', null, h('span', { class: `ad-dot ad-${s.Status}` }), ` ${s.Status}`))));
  }

  function drawCode() {
    if (!code) { codeBox.hidden = true; return; }
    const left = countdown(code.ExpiresUtc);
    codeBox.hidden = false;
    codeBox.replaceChildren(
      h('div', { class: 'ad-row' }, h('code', null, code.Code),
        h('button', { onclick: () => copy(code.Code, 'Code copied.') }, 'Copy code')),
      h('div', { class: 'ad-row' }, h('code', null, code.JoinUrl),
        h('button', { onclick: () => copy(code.JoinUrl, 'Join link copied.') }, 'Copy link')),
      h('p', { class: 'ad-note' }, `Paste the code as the faction's token. Works once; ${left === 'expired' ? 'expired' : `expires in ${left}`}.`));
    if (left === 'expired') { clearInterval(timer); timer = null; }
  }

  function drawSnapshots(list) {
    snapNote.textContent = list.Enabled ? `${list.Snapshots.length} of ${list.MaxCount} kept.` : 'This server keeps no snapshots.';
    snapButton.disabled = !status?.IsHost || !list.Enabled;
    snapList.replaceChildren(...list.Snapshots.map(s => h('tr', null,
      h('td', null, s.Name), h('td', null, new Date(s.CreatedUtc).toLocaleString()), h('td', null, bytes(s.SizeBytes)),
      h('td', null, status?.IsHost ? h('button', { class: 'quiet', title: 'Delete', onclick: () => removeSnapshot(s.Name) }, '🗑') : null))));
  }

  // ---- Actions ----
  async function refresh() {
    const s = await call('/api/admin/status');
    if (s) { status = s; draw(); }
    const list = await call('/api/admin/snapshots');
    if (list) drawSnapshots(list);
  }

  async function time(action) {
    if (await call('/api/admin/time', { Action: action })) { toast(`${action === 'StepOnce' ? 'Stepped' : action === 'Pause' ? 'Paused' : 'Resumed'}.`); refresh(); }
  }

  async function saveRules() {
    const p = status?.TimePolicy;
    if (!p) return;
    const number = input => input.value.trim() === '' ? null : Number(input.value);
    const policy = { ...p, Trigger: trigger.value, Response: response.value, RealtimeRate: number(rate), MaxPauseRealMinutes: number(maxPause), GuestsMayPause: guestsPause.checked };
    if (policy.RealtimeRate != null) policy.Chunks = null;
    if (await call('/api/admin/time-rules', policy)) { toast('Time rules changed.'); refresh(); }
  }

  async function makeCode() {
    const id = Number(factionPick.value);
    if (!Number.isFinite(id)) return;
    const made = await call('/api/admin/join-code', { FactionId: id });
    if (!made) return;
    code = made;
    clearInterval(timer);
    timer = setInterval(drawCode, 1000);
    drawCode();
    toast('Join code made: it lasts 15 minutes.');
  }

  async function copy(text, done) {
    try { await navigator.clipboard.writeText(text); toast(done); }
    catch { toast('Copy it by hand: the browser would not.', 'bad'); }
  }

  async function snapshot() {
    const name = snapName.value.trim();
    if (!/^[A-Za-z0-9_-]{1,48}$/.test(name)) { toast('Letters, digits, dashes and underscores only (1 to 48).', 'bad'); return; }
    snapButton.disabled = true;
    const made = await call('/api/admin/snapshots', { Name: name });
    snapButton.disabled = !status?.IsHost;
    if (made) { toast(`Snapshot ${made.Name} saved.`); snapName.value = ''; refresh(); }
  }

  async function removeSnapshot(name) {
    if (await call('/api/admin/snapshots/delete', { Name: name })) { toast(`Snapshot ${name} deleted.`); refresh(); }
  }

  return {
    open: () => setOpen(true),
    /** A frame from the game socket: the chat key in mp-hello is what proves this browser is the host. */
    receive(frame) {
      if (frame.Op !== 'mp-hello') return;
      key = frame.Body?.Key ?? null;
      if (!drawer.hidden) refresh();
    },
    left() { key = null; code = null; clearInterval(timer); timer = null; setOpen(false); },
  };
}
