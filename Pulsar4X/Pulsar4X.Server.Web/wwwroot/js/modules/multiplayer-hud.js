// The multiplayer session HUD: who plays (desktop or browser, ready or not), the browser players' chat, the side bar as a
// drawer on narrow screens, saved window layouts, the keyboard cheat sheet, and the optional sound and toast notices.
// The chat key comes over the game socket (mp-hello) once our connect succeeded; see MultiplayerChatHub.cs.

import { h, render } from '../dom.js';
import { isCombatLine } from './combat.js';

const PRESETS = 'pulsar4x-window-presets', NOTICES = 'pulsar4x-notices';
const BUILT_IN = ['Default', 'Economy', 'Combat'];
const MAX_CHAT = 200;

// ---- Settings kept in this browser ----

function readJson(key, fallback) {
  try { return JSON.parse(localStorage.getItem(key)) ?? fallback; } catch { return fallback; }
}
function writeJson(key, value) {
  try { localStorage.setItem(key, JSON.stringify(value)); } catch { /* storage full or off: the setting lasts this page only */ }
}

/** Sound and toasts are off until the player turns them on. */
export function readNotices() {
  const n = readJson(NOTICES, {});
  return { sound: n.sound === true, toasts: n.toasts === true, turn: n.turn !== false, combat: n.combat !== false, research: n.research !== false };
}

/** The ready mark of a faction from the pause status: orders locked in, still planning, or holding a paused clock. */
export function readiness(pause, factionId) {
  const has = list => (list ?? []).some(p => p.FactionId === factionId);
  const chunk = pause?.Chunk;
  if (chunk && !chunk.Running) {
    if (has(chunk.Locked)) return { text: 'Orders done', cls: 'mp-ready' };
    if (has(chunk.NotLocked)) return { text: 'Planning', cls: 'mp-wait' };
  }
  if (pause?.ByEvent && has(pause.WaitingOn)) return { text: 'Not ready', cls: 'mp-wait' };
  return null;
}

/** A chat time as the wall clock here. */
export function chatTime(utc) {
  const d = new Date(utc);
  return Number.isNaN(d.getTime()) ? '' : `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
}

// ---- Install ----

/** ctx: { galaxy, factionId, say } */
export function install(ctx) {
  const { galaxy, factionId } = ctx;
  const top = document.getElementById('top');
  const chat = { key: null, lastSeq: 0, messages: [], unread: 0, open: false };
  let players = null, playersOpen = false;

  // Header buttons. The panels toggle only shows on a narrow screen (multiplayer-hud.css).
  const sideButton = h('button', { id: 'mp-side-toggle', 'aria-controls': 'side', 'aria-expanded': 'false', title: 'Show or hide the panels' }, '☰ Panels');
  const badge = h('span', { class: 'mp-badge', hidden: true });
  const playersButton = h('button', { id: 'mp-players-open', 'aria-expanded': 'false' }, 'Players');
  const chatButton = h('button', { id: 'mp-chat-open', 'aria-expanded': 'false' }, 'Chat', badge);
  const helpButton = h('button', { class: 'quiet', title: 'Keyboard shortcuts (?)', 'aria-label': 'Keyboard shortcuts' }, '?');
  top.prepend(sideButton);
  top.insertBefore(h('span', { class: 'mp-buttons' }, playersButton, chatButton, helpButton), document.getElementById('designers-open'));

  // ---- The side bar as a drawer (<= 1100px) ----
  const narrow = matchMedia('(max-width: 1100px)');
  function setSide(open) {
    // The drawer hangs below the header, whose height depends on how its controls wrap.
    if (open) document.documentElement.style.setProperty('--mp-top', `${top.getBoundingClientRect().bottom}px`);
    document.body.classList.toggle('mp-side-open', open);
    sideButton.setAttribute('aria-expanded', String(open));
  }
  sideButton.onclick = () => setSide(!document.body.classList.contains('mp-side-open'));
  narrow.addEventListener('change', () => setSide(false));
  // Choosing a tab or a row in the drawer leaves it open; a click on the map closes it.
  document.getElementById('centre').addEventListener('pointerdown', () => { if (narrow.matches) setSide(false); });

  // ---- Players ----
  const playersBox = h('section', { id: 'mp-players', class: 'mp-panel', role: 'dialog', 'aria-label': 'Players', hidden: true });
  const chatList = h('ol', { class: 'mp-chat-list', 'aria-live': 'polite' });
  const chatInput = h('input', { id: 'mp-chat-input', maxlength: 500, autocomplete: 'off', placeholder: 'Message everyone', 'aria-label': 'Chat message' });
  const chatNote = h('p', { class: 'dim mp-chat-note' });
  const chatBox = h('section', { id: 'mp-chat', class: 'mp-panel', role: 'dialog', 'aria-label': 'Chat', hidden: true },
    h('header', null, h('h2', null, 'Chat'), h('button', { class: 'quiet', 'aria-label': 'Close chat', onclick: () => showChat(false) }, '×')),
    chatList, chatNote,
    h('form', { class: 'mp-chat-send', onsubmit: e => { e.preventDefault(); sendChat(); } }, chatInput, h('button', { class: 'primary', type: 'submit' }, 'Send')));
  document.getElementById('game').append(playersBox, chatBox);

  function drawPlayers() {
    const me = factionId();
    const rows = players?.Players ?? [];
    const key = JSON.stringify([rows, rows.map(p => readiness(galaxy.pause, p.FactionId)), me]);
    render(playersBox, key, () => [
      h('header', null, h('h2', null, 'Players'), h('button', { class: 'quiet', 'aria-label': 'Close players', onclick: () => showPlayers(false) }, '×')),
      rows.length ? h('ul', { class: 'mp-players' }, rows.map(p => {
        const ready = readiness(galaxy.pause, p.FactionId);
        return h('li', { class: p.FactionId === me ? 'mp-me' : null },
          h('span', { class: `mp-dot mp-${p.Status}`, title: p.Status }),
          h('span', { class: 'mp-who' }, h('strong', null, p.FactionName), h('span', { class: 'dim' }, p.PlayerName ? ` ${p.PlayerName}` : '')),
          p.Client === 'none' ? h('span', { class: 'dim' }, 'free')
            : h('span', { class: `mp-client mp-${p.Client}` }, p.Client === 'browser' ? 'Browser' : 'Desktop'),
          ready ? h('span', { class: `mp-state ${ready.cls}` }, ready.text) : null);
      })) : h('p', { class: 'empty' }, players ? 'Nobody plays yet.' : 'Asking the server…'),
    ]);
  }
  async function loadPlayers() {
    try {
      const response = await fetch('/api/mp/players');
      if (response.ok) players = await response.json();
    } catch { /* the server is away; the old list stays */ }
    drawPlayers();
  }
  function showPlayers(open) {
    playersOpen = open;
    playersBox.hidden = !open;
    playersButton.setAttribute('aria-expanded', String(open));
    if (open) loadPlayers();
  }
  playersButton.onclick = () => showPlayers(!playersOpen);
  setInterval(() => { if (playersOpen && !document.getElementById('game').hidden) loadPlayers(); }, 4000);
  setInterval(() => { if (playersOpen) drawPlayers(); }, 1000);   // the ready marks follow the pause status

  // ---- Chat ----
  function drawChat() {
    badge.hidden = chat.unread === 0;
    badge.textContent = chat.unread > 99 ? '99+' : String(chat.unread);
    chatButton.setAttribute('aria-label', chat.unread ? `Chat, ${chat.unread} unread` : 'Chat');
    chatNote.textContent = chat.key ? '' : 'Chat opens once you are in the game.';
    chatInput.disabled = !chat.key;
    const me = factionId();
    const atBottom = chatList.scrollHeight - chatList.scrollTop - chatList.clientHeight < 24;
    render(chatList, chat.lastSeq, () => chat.messages.length
      ? chat.messages.map(m => h('li', { class: m.FactionId === me ? 'mp-mine' : null },
        h('time', { datetime: m.SentUtc, title: new Date(m.SentUtc).toLocaleString() }, chatTime(m.SentUtc)),
        h('span', { class: 'mp-tag' }, m.FactionName), h('strong', null, m.PlayerName), h('span', { class: 'mp-text' }, m.Text)))
      : h('li', { class: 'dim' }, 'No messages yet.'));
    if (atBottom || chat.open) chatList.scrollTop = chatList.scrollHeight;
  }
  function add(messages, live = true) {
    for (const m of messages) {
      if (m.Seq <= chat.lastSeq) continue;
      chat.messages.push(m);
      chat.lastSeq = m.Seq;
      if (!live || m.FactionId === factionId()) continue;
      if (!chat.open) chat.unread++;
      notify('chat', `${m.PlayerName}: ${m.Text}`);
    }
    if (chat.messages.length > MAX_CHAT) chat.messages.splice(0, chat.messages.length - MAX_CHAT);
    drawChat();
  }
  async function loadHistory() {
    if (!chat.key) return;
    try {
      const response = await fetch(`/api/mp/chat?since=${chat.lastSeq}`, { headers: { 'X-Chat-Key': chat.key } });
      if (response.ok) add((await response.json()).Messages, false);
    } catch { /* comes again with the next hello */ }
  }
  async function sendChat() {
    const text = chatInput.value.trim();
    if (!text || !chat.key) return;
    try {
      const response = await fetch('/api/mp/chat', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ Key: chat.key, Text: text }) });
      const body = await response.json().catch(() => null);
      if (!response.ok) throw new Error(body?.Refusal ? `Not sent: ${body.Refusal}.` : 'The server did not take the message.');
      chatInput.value = '';
      add([body]);
    } catch (e) { ctx.say?.(e.message, true); }
  }
  function showChat(open) {
    chat.open = open;
    chatBox.hidden = !open;
    chatButton.setAttribute('aria-expanded', String(open));
    if (open) { chat.unread = 0; drawChat(); chatInput.focus(); }
  }
  chatButton.onclick = () => showChat(!chat.open);
  drawChat();

  // ---- Window layout presets ----
  const windows = () => [...document.querySelectorAll('#b4-windows > .b4-window')];
  function layoutNow() {
    return Object.fromEntries(windows().map(w => [w.id, { open: !w.hidden, left: w.style.left || null, top: w.style.top || null }]));
  }
  function applyLayout(layout) {
    for (const w of windows()) {
      const at = layout?.[w.id];
      const open = !!at?.open;
      // Open through its own button would rebuild it; a hidden flag and the next refresh tick do the same.
      if (w.hidden === open) { w.hidden = !open; const body = w.querySelector('.b4-body'); if (body) body.shownKey = null; }
      w.style.left = at?.left ?? '';
      w.style.top = at?.top ?? '';
      w.classList.toggle('mp-moved', !!(at?.left || at?.top));
    }
  }
  // Built-in layouts until the player saves over them: Default closes every window, Economy opens the Production tab, Combat
  // opens the defence windows.
  const builtIn = () => ({
    Default: {},
    Economy: {},
    Combat: Object.fromEntries(windows().filter(w => /defen|combat|contact|threat/i.test(w.id + w.getAttribute('aria-label'))).map(w => [w.id, { open: true }])),
  });
  function presets() { return readJson(PRESETS, {}); }
  function savePreset(name) {
    const all = presets();
    all[name] = layoutNow();
    writeJson(PRESETS, all);
  }
  function restorePreset(name) {
    const saved = presets()[name];
    applyLayout(saved ?? builtIn()[name] ?? {});
    if (name === 'Economy' && !saved) ctx.setTab?.('production');
    if (name === 'Combat' && !saved) ctx.setTab?.('fleets');
  }
  function deletePreset(name) {
    const all = presets();
    delete all[name];
    writeJson(PRESETS, all);
  }

  // Dragging a floating window by its title bar, so a layout is worth saving.
  document.getElementById('b4-windows').addEventListener('pointerdown', e => {
    const bar = e.target.closest('.b4-window > header');
    if (!bar || e.target.closest('button')) return;
    const w = bar.parentElement, box = w.getBoundingClientRect(), dx = e.clientX - box.left, dy = e.clientY - box.top;
    const move = m => {
      w.classList.add('mp-moved');
      w.style.left = `${Math.max(0, Math.min(innerWidth - 80, m.clientX - dx))}px`;
      w.style.top = `${Math.max(0, Math.min(innerHeight - 40, m.clientY - dy))}px`;
    };
    const stop = () => { removeEventListener('pointermove', move); removeEventListener('pointerup', stop); };
    addEventListener('pointermove', move);
    addEventListener('pointerup', stop);
  });

  // ---- Settings dialog: layouts and notices ----
  const settings = h('div', { id: 'mp-settings', class: 'mp-modal', role: 'dialog', 'aria-label': 'Workspace', hidden: true,
    onclick: e => { if (e.target === settings) settings.hidden = true; } });
  function drawSettings() {
    const saved = presets(), n = readNotices();
    const names = [...new Set([...BUILT_IN, ...Object.keys(saved)])];
    const nameInput = h('input', { placeholder: 'Layout name', maxlength: 40, 'aria-label': 'Layout name' });
    const toggle = (key, label) => h('label', { class: 'check' }, h('input', { type: 'checkbox', checked: n[key],
      onchange: e => { writeJson(NOTICES, { ...readNotices(), [key]: e.target.checked }); if (key === 'sound' && e.target.checked) beep(660); } }), ` ${label}`);
    settings.replaceChildren(h('div', { class: 'mp-modal-box' },
      h('header', null, h('h2', null, 'Workspace'), h('button', { class: 'quiet', 'aria-label': 'Close', onclick: () => { settings.hidden = true; } }, '×')),
      h('h4', null, 'Window layouts'),
      h('ul', { class: 'mp-presets' }, names.map(name => h('li', null,
        h('span', null, name, saved[name] ? '' : h('span', { class: 'dim' }, ' (built in)')),
        h('button', { onclick: () => { restorePreset(name); ctx.say?.(`Layout “${name}” restored.`); } }, 'Restore'),
        h('button', { onclick: () => { savePreset(name); drawSettings(); ctx.say?.(`Layout “${name}” saved.`); } }, 'Save here'),
        saved[name] ? h('button', { class: 'quiet', onclick: () => { deletePreset(name); drawSettings(); } }, 'Delete') : null))),
      h('form', { class: 'mp-row', onsubmit: e => { e.preventDefault(); const name = nameInput.value.trim(); if (name) { savePreset(name); drawSettings(); } } },
        nameInput, h('button', { type: 'submit' }, 'Save as new')),
      h('h4', null, 'Notices'),
      h('p', { class: 'dim' }, 'Off unless you turn them on. Kept in this browser.'),
      h('div', { class: 'mp-col' }, toggle('sound', 'Soft sound'), toggle('toasts', 'Pop-up notes'),
        toggle('turn', 'A turn advances'), toggle('combat', 'Combat'), toggle('research', 'Research completes'))));
  }
  function openSettings() { drawSettings(); settings.hidden = false; }
  const workspaceButton = h('button', { class: 'quiet', title: 'Window layouts and notices' }, 'Workspace');
  workspaceButton.onclick = openSettings;
  helpButton.before(workspaceButton);

  // ---- Keyboard cheat sheet ----
  const KEYS = [['?', 'This list'], ['Space', 'Play or pause the clock (host)'], ['Esc', 'Stop picking a destination, close the inspector or a dialog'],
    ['← →', 'Next or previous panel tab (on a tab)'], ['Arrow keys', 'Move the map (map focused)'], ['+ −', 'Zoom the map'], ['Home', 'Show the whole system'],
    ['Ctrl+K', 'Command palette'], ['Enter', 'Send a chat message (chat box)']];
  const help = h('div', { id: 'mp-help', class: 'mp-modal', role: 'dialog', 'aria-label': 'Keyboard shortcuts', hidden: true,
    onclick: e => { if (e.target === help) help.hidden = true; } },
  h('div', { class: 'mp-modal-box' },
    h('header', null, h('h2', null, 'Keyboard shortcuts'), h('button', { class: 'quiet', 'aria-label': 'Close', onclick: () => { help.hidden = true; } }, '×')),
    h('dl', { class: 'mp-keys' }, KEYS.map(([k, what]) => [h('dt', null, h('kbd', null, k)), h('dd', null, what)]))));
  helpButton.onclick = () => { help.hidden = !help.hidden; };
  document.body.append(settings, help);

  addEventListener('keydown', e => {
    if (e.key === 'Escape') { help.hidden = true; settings.hidden = true; return; }
    if (e.key !== '?' || e.ctrlKey || e.metaKey || e.altKey) return;
    const t = e.target;
    if (t instanceof HTMLElement && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
    if (document.getElementById('game').hidden) return;
    e.preventDefault();
    help.hidden = !help.hidden;
  });

  // ---- Notices: a soft tone and a toast, each only when turned on ----
  const toasts = h('div', { id: 'mp-toasts', 'aria-live': 'polite' });
  document.body.append(toasts);
  let audio = null;
  function beep(freq) {
    try {
      audio ??= new AudioContext();
      const osc = audio.createOscillator(), gain = audio.createGain(), now = audio.currentTime;
      osc.frequency.value = freq;
      gain.gain.setValueAtTime(0.0001, now);
      gain.gain.exponentialRampToValueAtTime(0.04, now + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + 0.25);
      osc.connect(gain).connect(audio.destination);
      osc.start(now);
      osc.stop(now + 0.3);
    } catch { /* no audio here */ }
  }
  const TONES = { turn: 520, combat: 330, research: 780, chat: 600 };
  function notify(kind, text) {
    const n = readNotices();
    if (kind !== 'chat' && !n[kind]) return;
    if (n.sound) beep(TONES[kind]);
    if (!n.toasts) return;
    const toast = h('div', { class: `mp-toast mp-toast-${kind}` }, text);
    toasts.append(toast);
    while (toasts.children.length > 4) toasts.firstChild.remove();
    setTimeout(() => toast.remove(), 5000);
  }
  let wasRunning = null;

  return {
    /** A game event, after the galaxy took it in. */
    observe(e) {
      if (e.Type === 'PauseStatusChanged') {
        const running = e.PauseStatus?.Chunk?.Running ?? null;
        if (wasRunning === true && running === false) notify('turn', 'A new turn has begun.');
        wasRunning = running;
      } else if (e.Type === 'LogEvent') {
        const lines = e.Log ?? [];
        const done = lines.find(l => /research/i.test(l.EventType ?? '') && /complet|finish|done/i.test(`${l.EventType} ${l.Message}`));
        if (done) notify('research', done.Message || 'Research complete.');
        const fight = lines.find(isCombatLine);
        if (fight) notify('combat', fight.Message || 'Combat.');
      }
    },
    /** A frame for the HUD from the game socket. */
    receive(frame) {
      if (frame.Op === 'mp-hello') {
        chat.key = frame.Body?.Key ?? null;
        loadHistory();
        if (playersOpen) loadPlayers();
        drawChat();
      } else if (frame.Op === 'mp-chat' && frame.Body) add([frame.Body]);
    },
    /** Left the game: the key is no good any more. */
    left() { chat.key = null; drawChat(); setSide(false); },
  };
}
