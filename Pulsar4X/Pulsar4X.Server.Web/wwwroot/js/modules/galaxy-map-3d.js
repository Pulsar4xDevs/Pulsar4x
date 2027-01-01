// The galaxy map in 3D: a WebGL2 scene of the known systems and the jump lanes between them, with a 2D canvas over it for crisp
// labels and markers. It draws what the 2D galaxy map draws (js/modules/galaxy-map.js: systemSummary and placeSystems), and
// selects and opens systems through the callbacks it is given, so the galaxy window does not care which of the two shows.
//
// The server sends no galactic height, so each system gets a small made-up one from its id (the same every time); "Flatten Z"
// eases it to zero. The scene's ground plane is x/z, with y up.

const FOV = 50 * Math.PI / 180;
const MIN_DIST = 40, MAX_DIST = 2400;
const HEIGHT = 34;                    // map units, the most a system is lifted or dropped
const SPECTRAL = {
  O: [0.61, 0.69, 1], B: [0.67, 0.75, 1], A: [0.79, 0.84, 1], F: [0.97, 0.96, 1], G: [1, 0.93, 0.7], K: [1, 0.76, 0.48], M: [1, 0.58, 0.4],
};
const OURS = [0.37, 0.84, 1], FOREIGN = [1, 0.42, 0.42], LANE = [0.55, 0.42, 0.95], UNEXPLORED = [0.85, 0.6, 0.3];

// ---- Shaders ----

const POINT_VS = `#version 300 es
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec4 aColour;
layout(location = 2) in float aSize;
uniform mat4 uViewProj;
uniform float uScale;
uniform float uMaxSize;
out vec4 vColour;
void main() {
  vColour = aColour;
  gl_Position = uViewProj * vec4(aPos, 1.0);
  gl_PointSize = clamp(aSize * uScale / max(gl_Position.w, 1.0), 1.5, uMaxSize);
}`;

// A star: a hot white core in its spectral colour, a corona and a wide faint halo. Alpha below zero draws a soft ring instead
// (a faction's territory halo).
const POINT_FS = `#version 300 es
precision highp float;
in vec4 vColour;
out vec4 outColour;
void main() {
  vec2 c = gl_PointCoord * 2.0 - 1.0;
  float d = length(c);
  if (d > 1.0) discard;
  float a;
  vec3 colour = vColour.rgb;
  if (vColour.a < 0.0) {
    a = (smoothstep(1.0, 0.82, d) * smoothstep(0.35, 0.8, d) * 0.55 + (1.0 - d) * 0.1) * -vColour.a;
  } else {
    float core = exp(-d * d * 40.0);
    a = (core * 1.3 + exp(-d * 6.0) * 0.5 + pow(1.0 - d, 3.0) * 0.15) * vColour.a;
    colour = mix(colour, vec3(1.0), core * 0.7);
  }
  outColour = vec4(colour * a, 1.0);
}`;

const LINE_VS = `#version 300 es
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec4 aColour;
uniform mat4 uViewProj;
out vec4 vColour;
void main() { vColour = aColour; gl_Position = uViewProj * vec4(aPos, 1.0); }`;

const LINE_FS = `#version 300 es
precision highp float;
in vec4 vColour;
out vec4 outColour;
void main() { outColour = vec4(vColour.rgb * vColour.a, 1.0); }`;

// ---- Small maths ----

function perspective(fov, aspect, near, far) {
  const f = 1 / Math.tan(fov / 2), n = 1 / (near - far);
  return new Float32Array([f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, (far + near) * n, -1, 0, 0, 2 * far * near * n, 0]);
}

function lookAt(eye, target) {
  const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
  const norm = v => { const l = Math.hypot(...v) || 1; return v.map(x => x / l); };
  const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
  const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
  const z = norm(sub(eye, target)), x = norm(cross([0, 1, 0], z)), y = cross(z, x);
  return new Float32Array([x[0], y[0], z[0], 0, x[1], y[1], z[1], 0, x[2], y[2], z[2], 0, -dot(x, eye), -dot(y, eye), -dot(z, eye), 1]);
}

function multiply(a, b) {
  const out = new Float32Array(16);
  for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) {
    let s = 0;
    for (let k = 0; k < 4; k++) s += a[k * 4 + r] * b[c * 4 + k];
    out[c * 4 + r] = s;
  }
  return out;
}

/** A height between -1 and 1 that a system keeps from one visit to the next: an FNV-1a hash of its id. */
export function heightOf(id) {
  let h = 2166136261;
  for (const ch of String(id)) { h ^= ch.charCodeAt(0); h = Math.imul(h, 16777619) >>> 0; }
  return (h / 4294967295) * 2 - 1;
}

/** The colour of a star of this spectral type ("G2V", "M", ...); G when unknown. */
export function spectralColour(type) {
  return SPECTRAL[String(type ?? 'G').trim().charAt(0).toUpperCase()] ?? SPECTRAL.G;
}

const css = rgb => `rgb(${rgb.map(c => Math.round(c * 255)).join(',')})`;

export class GalaxyMap3D {
  /**
   * host: the element to draw in (positioned); data(): { summary, place, galaxy, here }; selected(): the selected system id;
   * onSelect(id): a click; onOpen(id): a double-click.
   */
  constructor({ host, data, selected, onSelect, onOpen }) {
    this.host = host;
    this.data = data;
    this.selected = selected;
    this.onSelect = onSelect;
    this.onOpen = onOpen;
    this.gl = null;
    this.failed = null;
    this.active = false;
    this.raf = 0;
    this.yaw = 0.6; this.pitch = 0.75; this.dist = 520; this.target = [0, 0, 0];
    this.autoRotate = false;
    this.flatten = false;
    this.labels = true;
    this.lift = 1;                    // eases to 0 when flattened
    this.hover = null;
    this.hits = [];
    this.press = null;
    this.scene = null;

    this.resizer = new ResizeObserver(() => { if (this.active) this.resize(); });
    this.canvas = this.makeCanvas();
    this.overlay = document.createElement('canvas');
    this.overlay.className = 'g3d-overlay';
    this.overlay.setAttribute('aria-hidden', 'true');
    this.ctx = this.overlay.getContext('2d');
    this.hud = this.buildHud();
    this.canvas.hidden = this.overlay.hidden = this.hud.hidden = true;
    host.append(this.canvas, this.overlay, this.hud);
    this.onVisibility = () => {
      if (document.hidden) { cancelAnimationFrame(this.raf); this.raf = 0; }
      else if (this.active && !this.raf) { this.last = performance.now(); this.raf = requestAnimationFrame(t => this.frame(t)); }
    };
    document.addEventListener('visibilitychange', this.onVisibility);
  }

  /** The canvas WebGL draws in. A context once given back cannot be had again from the same canvas, so release() makes a new one. */
  makeCanvas() {
    const c = document.createElement('canvas');
    c.className = 'g3d-gl';
    c.tabIndex = 0;
    c.setAttribute('aria-label', 'Galaxy map in 3D. Drag to turn, right-drag or Shift-drag to move, wheel to zoom, click to select, double-click to open a system.');
    c.addEventListener('webglcontextlost', e => {
      e.preventDefault();
      if (c !== this.canvas) return;   // the one release() gave back
      this.gl = null;
      this.failed = 'The 3D galaxy lost its graphics context, so the map is back in 2D.';
      this.onFail?.(this.failed);
    });
    this.listen(c);
    this.resizer.observe(c);
    return c;
  }

  buildHud() {
    const hud = document.createElement('div');
    hud.className = 'g3d-hud';
    const button = (text, title, onclick, pressed) => {
      const b = document.createElement('button');
      b.type = 'button';
      b.textContent = text;
      b.title = title;
      if (pressed != null) b.setAttribute('aria-pressed', String(pressed));
      b.onclick = () => { onclick(); if (pressed != null) b.setAttribute('aria-pressed', String(b.pressedNow())); };
      hud.append(b);
      return b;
    };
    button('Reset camera', 'Look at the whole known galaxy again', () => this.reset());
    button('Auto-rotate', 'Turn slowly round the centre', () => { this.autoRotate = !this.autoRotate; }, false).pressedNow = () => this.autoRotate;
    button('Flatten Z', 'Lay every system on one plane (the heights are made up)', () => { this.flatten = !this.flatten; }, false).pressedNow = () => this.flatten;
    button('Labels', 'Show the systems\' names', () => { this.labels = !this.labels; }, true).pressedNow = () => this.labels;
    return hud;
  }

  /** Makes the WebGL2 context; false, with `failed` set, when it cannot. */
  init() {
    if (this.gl) return true;
    let gl = null;
    try { gl = this.canvas.getContext('webgl2', { antialias: true, alpha: false }); } catch { gl = null; }
    if (!gl || gl.isContextLost()) { this.failed = 'This browser has no WebGL2, so the galaxy map stays in 2D.'; return false; }
    try {
      this.points = this.program(gl, POINT_VS, POINT_FS);
      this.lines = this.program(gl, LINE_VS, LINE_FS);
    } catch (error) {
      this.failed = `The 3D galaxy could not start (${error.message}), so the map stays in 2D.`;
      return false;
    }
    this.maxPoint = gl.getParameter(gl.ALIASED_POINT_SIZE_RANGE)?.[1] ?? 64;
    const buffer = stride => {
      const vao = gl.createVertexArray(), buf = gl.createBuffer();
      gl.bindVertexArray(vao);
      gl.bindBuffer(gl.ARRAY_BUFFER, buf);
      gl.enableVertexAttribArray(0);
      gl.vertexAttribPointer(0, 3, gl.FLOAT, false, stride, 0);
      gl.enableVertexAttribArray(1);
      gl.vertexAttribPointer(1, 4, gl.FLOAT, false, stride, 12);
      if (stride > 28) { gl.enableVertexAttribArray(2); gl.vertexAttribPointer(2, 1, gl.FLOAT, false, stride, 28); }
      return { vao, buf, count: 0 };
    };
    this.pointBuf = buffer(32);
    this.lineBuf = buffer(28);
    gl.bindVertexArray(null);
    this.gl = gl;
    return true;
  }

  program(gl, vs, fs) {
    const shader = (type, source) => {
      const s = gl.createShader(type);
      gl.shaderSource(s, source);
      gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s) || 'shader');
      return s;
    };
    const p = gl.createProgram();
    gl.attachShader(p, shader(gl.VERTEX_SHADER, vs));
    gl.attachShader(p, shader(gl.FRAGMENT_SHADER, fs));
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p) || 'link');
    const cache = new Map();
    return { p, u: name => { if (!cache.has(name)) cache.set(name, gl.getUniformLocation(p, name)); return cache.get(name); } };
  }

  // ---- Showing, hiding and letting go ----

  /** Shows the 3D view; false (with `failed` set) when it cannot run here. */
  start() {
    if (!this.init()) return false;
    this.active = true;
    this.canvas.hidden = this.overlay.hidden = this.hud.hidden = false;
    this.refresh();
    this.resize();
    if (!this.framed) { this.framed = true; this.reset(); }
    this.last = performance.now();
    if (!this.raf && !document.hidden) this.raf = requestAnimationFrame(t => this.frame(t));
    return true;
  }

  stop() {
    this.active = false;
    cancelAnimationFrame(this.raf);
    this.raf = 0;
    this.press = null;
    this.hover = null;
    this.canvas.hidden = this.overlay.hidden = this.hud.hidden = true;
  }

  /** Stops, and gives the graphics context back to the browser; start() makes a new one. */
  release() {
    this.stop();
    const gl = this.gl;
    if (!gl) return;
    for (const b of [this.pointBuf, this.lineBuf]) { gl.deleteBuffer(b.buf); gl.deleteVertexArray(b.vao); }
    gl.deleteProgram(this.points.p);
    gl.deleteProgram(this.lines.p);
    this.gl = null;
    const old = this.canvas;
    this.resizer.unobserve(old);
    this.canvas = this.makeCanvas();
    this.canvas.hidden = true;
    old.replaceWith(this.canvas);
    gl.getExtension('WEBGL_lose_context')?.loseContext();
  }

  /** Releases everything and takes the view off the page. */
  dispose() {
    this.release();
    this.resizer.disconnect();
    document.removeEventListener('visibilitychange', this.onVisibility);
    this.canvas.remove(); this.overlay.remove(); this.hud.remove();
  }

  resize() {
    const ratio = window.devicePixelRatio || 1;
    this.width = Math.max(1, this.canvas.clientWidth);
    this.height = Math.max(1, this.canvas.clientHeight);
    for (const c of [this.canvas, this.overlay]) { c.width = Math.round(this.width * ratio); c.height = Math.round(this.height * ratio); }
    this.ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
    this.ratio = ratio;
  }

  reset() {
    const s = this.scene;
    const far = s && s.systems.length ? Math.max(60, ...s.systems.map(p => Math.hypot(p.x, p.z))) : 200;
    this.target = [0, 0, 0];
    if (s && s.systems.length) {
      this.target = [s.systems.reduce((a, p) => a + p.x, 0) / s.systems.length, 0, s.systems.reduce((a, p) => a + p.z, 0) / s.systems.length];
    }
    this.yaw = 0.6; this.pitch = 0.75;
    this.dist = Math.min(MAX_DIST, Math.max(MIN_DIST, far * 2.4));
  }

  /** Reads the galaxy again: what each system holds, where it sits and what it is linked to. */
  refresh() {
    const { summary, place, galaxy } = this.data();
    const systems = [];
    for (const s of summary.values()) {
      const p = place.get(s.id);
      if (!p) continue;
      const entities = [...(galaxy.systems.get(s.id)?.entities.values() ?? [])];
      const star = entities.find(e => e.kind === 'Star');
      const foreignColony = entities.some(e => e.views.ColonyView && e.relation !== 'Owned');
      systems.push({ ...s, x: p.x, z: p.y, h: heightOf(s.id) * HEIGHT, colour: spectralColour(star?.views.StarView?.SpectralType), foreignColony });
    }
    const byId = new Map(systems.map(s => [s.id, s]));
    const lanes = [], seen = new Set();
    for (const s of systems) for (const to of s.links) {
      const key = [s.id, to].sort().join('|');
      if (seen.has(key) || !byId.has(to)) continue;
      seen.add(key);
      lanes.push([s, byId.get(to)]);
    }
    this.scene = { systems, lanes, byId };
  }

  // ---- Input ----

  listen(c) {
    c.addEventListener('contextmenu', e => e.preventDefault());
    c.addEventListener('pointerdown', e => {
      c.setPointerCapture(e.pointerId);
      c.focus({ preventScroll: true });
      this.press = { x: e.offsetX, y: e.offsetY, moved: false, pan: e.button === 2 || e.shiftKey };
    });
    c.addEventListener('pointermove', e => {
      if (!this.press) { this.hover = this.hitAt(e.offsetX, e.offsetY); return; }
      const dx = e.offsetX - this.press.x, dy = e.offsetY - this.press.y;
      if (!this.press.moved && Math.abs(dx) + Math.abs(dy) < 4) return;
      this.press.moved = true;
      this.press.x = e.offsetX; this.press.y = e.offsetY;
      if (this.press.pan) {
        const k = this.dist * 2 * Math.tan(FOV / 2) / this.height;
        const sx = Math.cos(this.yaw), sz = -Math.sin(this.yaw);   // the camera's right, on the ground
        const fx = -Math.sin(this.yaw), fz = -Math.cos(this.yaw);  // and its forward
        this.target[0] -= (dx * sx - dy * fx) * k;
        this.target[2] -= (dx * sz - dy * fz) * k;
      } else {
        this.yaw -= dx * 0.008;
        this.pitch = Math.min(1.5, Math.max(0.05, this.pitch + dy * 0.008));
      }
    });
    c.addEventListener('pointerup', e => {
      const was = this.press;
      this.press = null;
      if (!was || was.moved || e.button !== 0) return;
      const hit = this.hitAt(e.offsetX, e.offsetY);
      if (hit) this.onSelect(hit.id);
    });
    c.addEventListener('pointerleave', () => { this.hover = null; });
    c.addEventListener('dblclick', e => {
      const hit = this.hitAt(e.offsetX, e.offsetY);
      if (hit) this.onOpen(hit.id);
    });
    c.addEventListener('wheel', e => {
      e.preventDefault();
      this.dist = Math.min(MAX_DIST, Math.max(MIN_DIST, this.dist * (e.deltaY < 0 ? 1 / 1.15 : 1.15)));
    }, { passive: false });
    c.addEventListener('keydown', e => { if (e.key === 'Home') { this.reset(); e.preventDefault(); } });
  }

  hitAt(x, y) {
    let best = null, bestD = 14;
    for (const h of this.hits) { const d = Math.hypot(h.x - x, h.y - y); if (d < bestD) { bestD = d; best = h; } }
    return best;
  }

  // ---- Drawing ----

  frame(now) {
    this.raf = 0;
    if (!this.active) return;
    const dt = Math.min(0.1, Math.max(0, (now - this.last) / 1000));
    this.last = now;
    try { this.draw(dt); } catch (error) {
      this.failed = `The 3D galaxy stopped (${error.message}), so the map is back in 2D.`;
      this.onFail?.(this.failed);
      return;
    }
    if (this.active && !document.hidden) this.raf = requestAnimationFrame(t => this.frame(t));
  }

  draw(dt) {
    const gl = this.gl;
    if (!gl || gl.isContextLost() || !this.scene) return;
    if (this.canvas.clientWidth !== this.width || this.canvas.clientHeight !== this.height) this.resize();
    if (this.autoRotate && !this.press) this.yaw += dt * 0.12;
    this.lift += ((this.flatten ? 0 : 1) - this.lift) * Math.min(1, dt * 6);
    const W = this.width, H = this.height, t = performance.now() / 1000;
    const eye = [
      this.target[0] + this.dist * Math.cos(this.pitch) * Math.sin(this.yaw),
      this.target[1] + this.dist * Math.sin(this.pitch),
      this.target[2] + this.dist * Math.cos(this.pitch) * Math.cos(this.yaw),
    ];
    const viewProj = multiply(perspective(FOV, W / H, 1, MAX_DIST * 4), lookAt(eye, this.target));
    const at = s => [s.x, s.h * this.lift, s.z];
    const project = p => {
      const x = viewProj[0] * p[0] + viewProj[4] * p[1] + viewProj[8] * p[2] + viewProj[12];
      const y = viewProj[1] * p[0] + viewProj[5] * p[1] + viewProj[9] * p[2] + viewProj[13];
      const w = viewProj[3] * p[0] + viewProj[7] * p[1] + viewProj[11] * p[2] + viewProj[15];
      return w > 0.1 ? { x: (x / w * 0.5 + 0.5) * W, y: (0.5 - y / w * 0.5) * H, w } : null;
    };
    const { systems, lanes } = this.scene;
    const selected = this.selected(), here = this.data().here;

    // Lanes: arcs lifted over the middle by a share of their length, brighter where they touch the selection.
    const line = [];
    const push = (p, c, a) => line.push(p[0], p[1], p[2], c[0], c[1], c[2], a);
    for (const [a, b] of lanes) {
      const pa = at(a), pb = at(b), len = Math.hypot(pb[0] - pa[0], pb[2] - pa[2]);
      const lit = a.id === selected || b.id === selected;
      const STEPS = 24;
      let prev = pa;
      for (let i = 1; i <= STEPS; i++) {
        const k = i / STEPS, mid = 4 * k * (1 - k);
        const p = [pa[0] + (pb[0] - pa[0]) * k, pa[1] + (pb[1] - pa[1]) * k + mid * len * 0.18, pa[2] + (pb[2] - pa[2]) * k];
        const pulse = 0.5 + 0.5 * Math.sin(k * 12 - t * 2.5);
        const alpha = (lit ? 0.85 : 0.4) * (0.75 + 0.25 * pulse);
        push(prev, lit ? [0.85, 0.75, 1] : LANE, alpha); push(p, lit ? [0.85, 0.75, 1] : LANE, alpha);
        prev = p;
      }
    }
    // A short dash up and out for each jump point that leads nowhere we know; a faint stalk down to the plane for height.
    for (const s of systems) {
      const p = at(s);
      for (let i = 0; i < s.unexplored; i++) {
        const f = i * 1.3 + heightOf(s.id) * 3;
        push(p, UNEXPLORED, 0.6); push([p[0] + Math.cos(f) * 14, p[1] + 6, p[2] + Math.sin(f) * 14], UNEXPLORED, 0);
      }
      if (Math.abs(p[1]) > 0.5) { push(p, [0.4, 0.5, 0.6], 0.25); push([p[0], 0, p[2]], [0.4, 0.5, 0.6], 0.02); }
    }

    // Stars, then halos for territory and fleets.
    const pts = [];
    const point = (p, c, a, size) => pts.push(p[0], p[1], p[2], c[0], c[1], c[2], a, size);
    for (const s of systems) {
      const p = at(s);
      if (s.colonies) point(p, OURS, -0.5, 60 + 10 * Math.min(4, s.colonies));
      else if (s.foreignColony) point(p, FOREIGN, -0.4, 56);
      const big = s.id === selected || s.id === here;
      point(p, s.colour, 1, big ? 30 : 22);
      if (s.ships || s.foreign) point(p, s.foreign ? FOREIGN : OURS, -0.7 * (0.7 + 0.3 * Math.sin(t * 3)), 38);
    }

    gl.viewport(0, 0, this.canvas.width, this.canvas.height);
    gl.clearColor(0.02, 0.03, 0.05, 1);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.disable(gl.DEPTH_TEST);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE);
    if (line.length) {
      gl.useProgram(this.lines.p);
      gl.uniformMatrix4fv(this.lines.u('uViewProj'), false, viewProj);
      gl.bindVertexArray(this.lineBuf.vao);
      gl.bindBuffer(gl.ARRAY_BUFFER, this.lineBuf.buf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(line), gl.DYNAMIC_DRAW);
      gl.drawArrays(gl.LINES, 0, line.length / 7);
    }
    if (pts.length) {
      gl.useProgram(this.points.p);
      gl.uniformMatrix4fv(this.points.u('uViewProj'), false, viewProj);
      gl.uniform1f(this.points.u('uScale'), H * this.ratio / (2 * Math.tan(FOV / 2)));
      gl.uniform1f(this.points.u('uMaxSize'), Math.min(this.maxPoint, 160 * this.ratio));
      gl.bindVertexArray(this.pointBuf.vao);
      gl.bindBuffer(gl.ARRAY_BUFFER, this.pointBuf.buf);
      gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(pts), gl.DYNAMIC_DRAW);
      gl.drawArrays(gl.POINTS, 0, pts.length / 8);
    }
    gl.bindVertexArray(null);

    // The overlay: labels, the selection's ring, and fleet badges.
    const g = this.ctx;
    g.clearRect(0, 0, W, H);
    this.hits = [];
    g.font = '12px system-ui, sans-serif';
    g.textBaseline = 'middle';
    const shown = systems.map(s => ({ s, q: project(at(s)) })).filter(v => v.q).sort((a, b) => b.q.w - a.q.w);
    for (const { s, q } of shown) {
      this.hits.push({ id: s.id, x: q.x, y: q.y });
      const picked = s.id === selected, hovered = this.hover?.id === s.id;
      if (picked || hovered) {
        g.strokeStyle = picked ? '#ffd866' : 'rgba(216,222,230,.7)';
        g.lineWidth = 1.5;
        g.beginPath(); g.arc(q.x, q.y, 11, 0, 2 * Math.PI); g.stroke();
      }
      if (s.id === here) { g.strokeStyle = '#ffffff'; g.lineWidth = 1; g.beginPath(); g.arc(q.x, q.y, 15, 0, 2 * Math.PI); g.stroke(); }
      if (!this.labels && !picked && !hovered) continue;
      g.fillStyle = picked ? '#ffd866' : hovered ? '#ffffff' : css(s.colour.map(c => 0.55 + c * 0.35));
      g.fillText(s.name, q.x + 10, q.y - 1);
      const badges = [s.colonies ? `◆${s.colonies}` : '', s.ships ? `▲${s.ships}` : '', s.foreign ? `!${s.foreign}` : ''].filter(Boolean).join(' ');
      if (badges) { g.fillStyle = s.foreign ? '#ff8a6a' : '#8fd08f'; g.fillText(badges, q.x + 10, q.y + 13); }
    }
  }
}

/**
 * Makes the 3D galaxy view in `host`; null when there is no host. The caller toggles it with start() and stop(), and gets
 * onFail(message) when it has to go back to 2D (no WebGL2, a lost context, a frame that throws).
 */
export function createGalaxy3D(options) {
  if (!options?.host) return null;
  return new GalaxyMap3D(options);
}
