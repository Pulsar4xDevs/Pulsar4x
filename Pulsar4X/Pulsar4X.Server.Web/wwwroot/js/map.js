// The system map: a canvas drawn every frame from the galaxy model.

import { AU, distance, num } from './format.js';
import { positionOf, samplePath } from './orbits.js';

const COLOURS = {
  Owned: '#5fd7ff', Friendly: '#7ee787', Neutral: '#d8dee9', Hostile: '#ff6b6b', Unknown: '#ffb454',
  Star: '#ffd866', Planet: '#8fb8de', DwarfPlanet: '#9aa5b1', Moon: '#a7b0ba', Asteroid: '#6e7681', Comet: '#79c0c0',
  jump: '#c792ea', anomaly: '#8a7ba8', orbit: '80,120,160', colony: '#7ee787',
};
const MINOR = new Set(['Asteroid', 'Comet']);
const MIN_SCALE = 1e-15, MAX_SCALE = 0.05;   // pixels per metre

export class SystemMap {
  /** @param {{onSelect: (id: number|null) => void, onPick: (pick: {id: number|null, at: {x: number, y: number}}) => void}} handlers */
  constructor(canvas, galaxy, handlers) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d');
    this.galaxy = galaxy;
    this.handlers = handlers;
    this.systemId = null;
    this.selected = null;
    this.follow = null;          // entity id kept at the centre
    this.centre = { x: 0, y: 0 };
    this.scale = 1e-9;
    this.picking = false;        // the next click names a target instead of selecting
    this.showMinor = false;
    this.views = new Map();      // where we were looking, by system
    this.hits = [];
    this.pointers = new Map();
    this.hover = null;
    this.overlay = null;         // a tool drawn over the map that may take the pointer first (js/modules/ux-tools.js)
    this.listen();
    new ResizeObserver(() => this.resize()).observe(canvas);
    this.resize();
    const frame = () => { this.draw(); requestAnimationFrame(frame); };
    requestAnimationFrame(frame);
  }

  get system() { return this.galaxy.systems.get(this.systemId) ?? null; }

  resize() {
    const ratio = window.devicePixelRatio || 1;
    this.width = this.canvas.clientWidth;
    this.height = this.canvas.clientHeight;
    this.canvas.width = Math.max(1, Math.round(this.width * ratio));
    this.canvas.height = Math.max(1, Math.round(this.height * ratio));
    this.ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  }

  show(systemId) {
    if (this.systemId === systemId) return;
    if (this.systemId) this.views.set(this.systemId, { centre: this.centre, scale: this.scale, follow: this.follow });
    this.systemId = systemId;
    const seen = this.views.get(systemId);
    if (seen) Object.assign(this, seen);
    else this.fit();
  }

  /** Zoom out to take in the planets. */
  fit() {
    this.follow = null;
    this.centre = { x: 0, y: 0 };
    const system = this.system;
    if (!system || this.width < 2) return;
    const at = this.galaxy.shownTime(system), memo = new Map();
    let reach = 0, any = 0;
    for (const e of system.entities.values()) {
      const p = positionOf(e, system, at, memo), r = Math.hypot(p.x, p.y);
      any = Math.max(any, r);
      if (e.kind === 'Planet' || e.kind === 'Star') reach = Math.max(reach, r);
    }
    this.scale = 0.46 * Math.min(this.width, this.height) / (reach || any || 1.5e11);
  }

  /** Centre on an entity and keep it there; zoom in when it would be lost among its neighbours. */
  focus(id) {
    const entity = this.system?.entities.get(id);
    if (!entity) return;
    this.follow = id;
    const radius = num(entity.views.MassVolumeView?.RadiusMetres);
    const parent = entity.conic && this.system.entities.get(entity.conic.parent);
    if (radius > 1000 && entity.kind !== 'Ship') this.scale = Math.max(this.scale, 30 / radius / 4);
    else if (parent && parent.kind !== 'Star') this.scale = Math.max(this.scale, 80 / Math.abs(entity.conic.a));
    this.scale = Math.min(this.scale, MAX_SCALE);
  }

  zoom(factor, x = this.width / 2, y = this.height / 2) {
    const next = Math.min(MAX_SCALE, Math.max(MIN_SCALE, this.scale * factor));
    if (this.follow == null) {
      // The point under the pointer stays there.
      const at = this.toWorld(x, y);
      this.centre = { x: at.x - (x - this.width / 2) / next, y: at.y + (y - this.height / 2) / next };
    }
    this.scale = next;
  }

  toWorld(x, y) { return { x: this.centre.x + (x - this.width / 2) / this.scale, y: this.centre.y - (y - this.height / 2) / this.scale }; }
  toScreen(p) { return { x: this.width / 2 + (p.x - this.centre.x) * this.scale, y: this.height / 2 - (p.y - this.centre.y) * this.scale }; }

  listen() {
    const c = this.canvas;
    c.addEventListener('wheel', e => {
      e.preventDefault();
      const step = e.deltaMode === 1 ? e.deltaY * 30 : e.deltaY;
      this.zoom(Math.exp(-Math.max(-300, Math.min(300, step)) * 0.0018), e.offsetX, e.offsetY);
    }, { passive: false });
    c.addEventListener('pointerdown', e => {
      c.setPointerCapture(e.pointerId);
      if (this.overlay?.down(e.offsetX, e.offsetY)) return;   // a tool on top of the map (the ruler) took it
      this.pointers.set(e.pointerId, { x: e.offsetX, y: e.offsetY });
      if (this.pointers.size === 1) this.press = { x: e.offsetX, y: e.offsetY, moved: false };
      else if (this.press) this.press.moved = true;
    });
    c.addEventListener('pointermove', e => {
      this.hover = { x: e.offsetX, y: e.offsetY };
      if (this.overlay?.move(e.offsetX, e.offsetY)) return;
      const was = this.pointers.get(e.pointerId);
      if (!was) return;
      const now = { x: e.offsetX, y: e.offsetY };
      if (this.pointers.size === 2) {
        const other = [...this.pointers].find(([id]) => id !== e.pointerId)[1];
        const before = Math.hypot(was.x - other.x, was.y - other.y), after = Math.hypot(now.x - other.x, now.y - other.y);
        if (before > 0 && after > 0) this.zoom(after / before, (now.x + other.x) / 2, (now.y + other.y) / 2);
      } else if (this.press) {
        if (!this.press.moved && Math.hypot(now.x - this.press.x, now.y - this.press.y) < 5) return;
        this.press.moved = true;
        this.follow = null;
        this.centre = { x: this.centre.x - (now.x - was.x) / this.scale, y: this.centre.y + (now.y - was.y) / this.scale };
      }
      this.pointers.set(e.pointerId, now);
    });
    const release = e => {
      if (e.type === 'pointerup' && this.overlay?.up(e.offsetX, e.offsetY)) { this.pointers.delete(e.pointerId); this.press = null; return; }
      this.pointers.delete(e.pointerId);
      if (this.pointers.size > 0) return;
      if (e.type === 'pointerup' && this.press && !this.press.moved) this.click(e.offsetX, e.offsetY);
      this.press = null;
    };
    c.addEventListener('pointerup', release);
    c.addEventListener('pointercancel', release);
    c.addEventListener('pointerleave', () => { this.hover = null; });
    c.addEventListener('dblclick', e => { const id = this.under(e.offsetX, e.offsetY)[0]; if (id != null) this.focus(id); });
    c.addEventListener('keydown', e => {
      const pan = 60 / this.scale;
      const move = { ArrowLeft: [-pan, 0], ArrowRight: [pan, 0], ArrowUp: [0, pan], ArrowDown: [0, -pan] }[e.key];
      if (move) { this.follow = null; this.centre = { x: this.centre.x + move[0], y: this.centre.y + move[1] }; }
      else if (e.key === '+' || e.key === '=') this.zoom(1.4);
      else if (e.key === '-') this.zoom(1 / 1.4);
      else if (e.key === 'Home') this.fit();
      else return;
      e.preventDefault();
    });
  }

  /** Ids drawn at this place on the screen, nearest first; ships and colonies win over the body they are at. */
  under(x, y) {
    return this.hits
      .map(h => ({ ...h, d: Math.max(0, Math.hypot(h.x - x, h.y - y) - h.r) }))
      .filter(h => h.d < 9)
      .sort((a, b) => a.d - b.d || b.rank - a.rank)
      .map(h => h.id);
  }

  click(x, y) {
    const ids = this.under(x, y);
    if (this.picking) { this.handlers.onPick({ id: ids[0] ?? null, at: this.toWorld(x, y) }); return; }
    // Clicking again at the same place goes through what lies on top of each other there.
    const next = ids.length ? ids[(ids.indexOf(this.selected) + 1) % ids.length] : null;
    this.handlers.onSelect(next);
  }

  draw() {
    const { ctx, system } = this;
    ctx.clearRect(0, 0, this.width, this.height);
    this.hits = [];
    if (!system) return;
    const at = this.galaxy.shownTime(system), memo = new Map();
    const place = e => positionOf(e, system, at, memo);

    const followed = this.follow != null && system.entities.get(this.follow);
    if (followed) this.centre = place(followed);

    const entities = [...system.entities.values()].filter(e => e.onMap);
    for (const e of entities) this.drawOrbit(e, system, at, place);
    for (const e of entities) this.drawRoute(e, place);

    // Labels are placed most important first, and one that would cover another is left out.
    const labels = [];
    for (const e of entities) this.drawEntity(e, place(e), labels, system, place);
    this.drawLabels(labels);
    this.drawScaleBar();
    if (this.picking) this.drawPick();
    this.overlay?.draw(ctx);
  }

  isMinorHidden(e) { return MINOR.has(e.kind) && !this.showMinor && e.id !== this.selected && e.id !== this.follow; }

  drawOrbit(e, system, at, place) {
    if (!e.conic || this.isMinorHidden(e)) return;
    const size = Math.abs(e.conic.a) * this.scale;
    const own = e.id === this.selected;
    if (size < 6 || (MINOR.has(e.kind) && !own)) return;
    const parent = system.entities.get(e.conic.parent);
    const base = this.toScreen(parent ? place(parent) : { x: 0, y: 0 });
    // Nothing of it is on the screen.
    const reach = size * (1 + e.conic.e), away = Math.hypot(base.x - this.width / 2, base.y - this.height / 2);
    if (e.conic.e < 1 && away > reach + this.width + this.height) return;

    const { ctx } = this;
    ctx.beginPath();
    for (const p of samplePath(e.conic, at)) ctx.lineTo(base.x + p.x * this.scale, base.y - p.y * this.scale);
    const ship = e.kind === 'Ship';
    ctx.strokeStyle = own ? 'rgba(255,255,255,.7)' : ship ? 'rgba(95,215,255,.35)' : `rgba(${COLOURS.orbit},${e.kind === 'Moon' ? 0.35 : 0.55})`;
    ctx.lineWidth = 1;
    ctx.stroke();
  }

  drawRoute(e, place) {
    const warp = e.views.WarpMovingView, beam = e.views.BeamView;
    if (!warp && !beam) return;
    const from = warp ? place(e) : vec(beam.StartPosition), to = vec(warp ? warp.ExitPointAbsolute : beam.EndPosition);
    const a = this.toScreen(from), b = this.toScreen(to), { ctx } = this;
    ctx.beginPath();
    ctx.moveTo(a.x, a.y);
    ctx.lineTo(b.x, b.y);
    ctx.setLineDash(warp ? [6, 5] : []);
    ctx.strokeStyle = warp ? 'rgba(95,215,255,.6)' : '#ff6b6b';
    ctx.lineWidth = 1;
    ctx.stroke();
    ctx.setLineDash([]);
  }

  drawEntity(e, position, labels, system, place) {
    if (this.isMinorHidden(e) || e.views.BeamView) return;
    let p = this.toScreen(position);
    if (e.views.ColonyView) {
      const body = system.entities.get(e.views.ColonyView.PlanetEntityId);
      if (body) p = this.toScreen(place(body));
    }
    if (p.x < -200 || p.y < -200 || p.x > this.width + 200 || p.y > this.height + 200) {
      const radius = num(e.views.MassVolumeView?.RadiusMetres) * this.scale;   // a planet filling the screen may be centred off it
      if (!(radius > 100)) return;
    }

    const { ctx } = this, own = e.id === this.selected;
    let r, rank, colour;
    ctx.lineWidth = 1.5;
    if (e.views.ColonyView) {
      const body = system.entities.get(e.views.ColonyView.PlanetEntityId);
      r = Math.max(8, this.bodyRadius(body) + 4); rank = 5; colour = COLOURS[e.relation] ?? COLOURS.colony;
      if (e.relation === 'Owned') colour = COLOURS.colony;
      ctx.strokeStyle = colour;
      ctx.beginPath(); ctx.arc(p.x, p.y, r, 0, 2 * Math.PI); ctx.stroke();
    } else if (e.views.JumpPointView) {
      r = 6; rank = 4; colour = COLOURS.jump;
      ctx.strokeStyle = colour;
      ctx.beginPath(); ctx.moveTo(p.x, p.y - r); ctx.lineTo(p.x + r, p.y); ctx.lineTo(p.x, p.y + r); ctx.lineTo(p.x - r, p.y); ctx.closePath(); ctx.stroke();
      if (e.views.JumpPointView.IsStabilized) { ctx.fillStyle = colour; ctx.beginPath(); ctx.arc(p.x, p.y, 2, 0, 2 * Math.PI); ctx.fill(); }
    } else if (e.views.GravSurveyView) {
      r = 3; rank = 1; colour = COLOURS.anomaly;
      ctx.strokeStyle = colour;
      ctx.beginPath(); ctx.moveTo(p.x - r, p.y); ctx.lineTo(p.x + r, p.y); ctx.moveTo(p.x, p.y - r); ctx.lineTo(p.x, p.y + r); ctx.stroke();
    } else if (e.views.BodyView || e.views.StarView) {
      r = this.bodyRadius(e); rank = { Star: 6, Planet: 5, DwarfPlanet: 3, Moon: 2 }[e.kind] ?? 0; colour = COLOURS[e.kind] ?? COLOURS.Planet;
      ctx.fillStyle = colour;
      ctx.beginPath(); ctx.arc(p.x, p.y, r, 0, 2 * Math.PI); ctx.fill();
    } else {
      // A ship, or what our sensors make of one.
      r = 5; rank = 7; colour = COLOURS[e.relation] ?? COLOURS.Unknown;
      ctx.globalAlpha = e.views.ContactView?.IsGhost ? 0.5 : 1;
      ctx.beginPath();
      if (e.kind === 'Ship' && !e.views.ContactView) { ctx.moveTo(p.x, p.y - 6); ctx.lineTo(p.x + 5, p.y + 5); ctx.lineTo(p.x - 5, p.y + 5); }
      else { ctx.moveTo(p.x - 5, p.y - 5); ctx.lineTo(p.x + 5, p.y - 5); ctx.lineTo(p.x, p.y + 5); }
      ctx.closePath();
      if (e.views.ContactView) { ctx.strokeStyle = colour; ctx.stroke(); } else { ctx.fillStyle = colour; ctx.fill(); }
      ctx.globalAlpha = 1;
    }

    if (own) {
      const s = Math.min(r, 4000) + 6;
      ctx.strokeStyle = '#fff';
      ctx.beginPath();
      for (const [dx, dy] of [[-1, -1], [1, -1], [1, 1], [-1, 1]]) {
        ctx.moveTo(p.x + dx * s, p.y + dy * (s - 5)); ctx.lineTo(p.x + dx * s, p.y + dy * s); ctx.lineTo(p.x + dx * (s - 5), p.y + dy * s);
      }
      ctx.stroke();
    }

    this.hits.push({ id: e.id, x: p.x, y: p.y, r, rank });
    // A body close to the one it goes around says nothing until we zoom in.
    const crowded = e.conic && !own && Math.abs(e.conic.a) * this.scale < 22 && rank !== 7;
    if (!crowded && e.kind !== 'Asteroid' || own) labels.push({ text: e.name, x: p.x, y: p.y, r, rank: own ? 10 : rank, colour });
  }

  bodyRadius(e) {
    if (!e) return 0;
    const least = { Star: 7, Planet: 4, DwarfPlanet: 3, Moon: 2.5 }[e.kind] ?? 1.5;
    return Math.max(least, num(e.views.MassVolumeView?.RadiusMetres) * this.scale || 0);
  }

  drawLabels(labels) {
    const { ctx } = this, taken = [];
    ctx.font = '11px system-ui, sans-serif';
    ctx.textBaseline = 'middle';
    for (const l of labels.sort((a, b) => b.rank - a.rank)) {
      const width = ctx.measureText(l.text).width, x = l.x + Math.min(l.r, 60) + 5;
      // Right of it, or a line lower or higher when that is taken.
      const y = [l.y, l.y + 13, l.y - 13].find(y => !taken.some(t => x < t.x + t.w && t.x < x + width && Math.abs(t.y - y) < 12));
      if (y === undefined) continue;
      taken.push({ x, y, w: width });
      ctx.fillStyle = 'rgba(4,8,14,.65)';
      ctx.fillRect(x - 2, y - 7, width + 4, 14);
      ctx.fillStyle = l.colour;
      ctx.fillText(l.text, x, y);
    }
  }

  drawScaleBar() {
    const { ctx } = this;
    // The longest round number, in the unit it will be written in, that fits.
    const unit = 140 / this.scale >= 0.02 * AU ? AU : 1000;
    const most = 140 / this.scale / unit, power = 10 ** Math.floor(Math.log10(most));
    const length = [5, 2, 1].map(n => n * power).find(n => n <= most) * unit;
    const px = length * this.scale, x = 14, y = this.height - 14;
    ctx.strokeStyle = 'rgba(200,215,230,.7)';
    ctx.lineWidth = 1;
    ctx.beginPath(); ctx.moveTo(x, y - 5); ctx.lineTo(x, y); ctx.lineTo(x + px, y); ctx.lineTo(x + px, y - 5); ctx.stroke();
    ctx.fillStyle = 'rgba(200,215,230,.8)';
    ctx.font = '11px system-ui, sans-serif';
    ctx.textBaseline = 'alphabetic';
    ctx.fillText(distance(length), x + 4, y - 5);
  }

  drawPick() {
    if (!this.hover) return;
    const { ctx } = this, { x, y } = this.hover;
    ctx.strokeStyle = '#ffd866';
    ctx.lineWidth = 1;
    ctx.beginPath(); ctx.arc(x, y, 10, 0, 2 * Math.PI);
    ctx.moveTo(x - 16, y); ctx.lineTo(x + 16, y); ctx.moveTo(x, y - 16); ctx.lineTo(x, y + 16);
    ctx.stroke();
  }
}

const vec = v => ({ x: num(v?.X), y: num(v?.Y) });
