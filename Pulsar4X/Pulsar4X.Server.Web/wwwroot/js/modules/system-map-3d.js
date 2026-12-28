// The system map in 3D: a WebGL2 scene of the same system the 2D map draws (js/map.js), with a 2D canvas over it for crisp
// markers and labels. It reads the 2D map's system, selection and asteroid switch, and selects through the 2D map's handlers, so
// the rest of the page does not know which of the two is showing. The 2D map's toolbar toggle (index.html #map-dim) switches.
//
// Positions are worked out in metres with doubles, then moved to "render space" (relative to the camera's target, in units of
// the camera's distance) before they reach the GPU, so a ship 10 km from a moon is as steady as a planet 30 AU out.

import { num } from '../format.js';
import { anomalyAt, positionOf } from '../orbits.js';

const FOV = 45 * Math.PI / 180, TAN = Math.tan(FOV / 2);
const NEAR = 1e-3, FAR = 1e8;
const MIN_DIST = 2e3, MAX_DIST = 5e14;                        // metres from the camera to its target
const MINOR = new Set(['Asteroid', 'Comet']);
const BODY = new Set(['Star', 'Planet', 'DwarfPlanet', 'Moon', 'Asteroid', 'Comet']);
const LEAST_PX = { Star: 7, Planet: 4.5, DwarfPlanet: 3, Moon: 2.5 };
const RANK = { Star: 6, Planet: 5, DwarfPlanet: 3, Moon: 2 };
const ARTISTIC_TILT = 0.07;                                   // radians, at most, given to a flat orbit when "Tilt" is on
const COLOURS = {
  Owned: '#5fd7ff', Friendly: '#7ee787', Neutral: '#d8dee9', Hostile: '#ff6b6b', Unknown: '#ffb454',
  Star: '#ffd866', Planet: '#8fb8de', DwarfPlanet: '#9aa5b1', Moon: '#a7b0ba', Asteroid: '#6e7681', Comet: '#79c0c0',
  jump: '#c792ea', anomaly: '#8a7ba8', colony: '#7ee787',
};
const STAR_TINT = { O: [0.62, 0.72, 1], B: [0.7, 0.8, 1], A: [0.88, 0.92, 1], F: [1, 0.97, 0.88], G: [1, 0.9, 0.66], K: [1, 0.74, 0.46], M: [1, 0.55, 0.38] };

// ---- Shaders ----

const SPHERE_VS = `#version 300 es
layout(location = 0) in vec3 aPos;
uniform mat4 uViewProj;
uniform vec3 uCentre;
uniform float uRadius;
out vec3 vNormal;
out vec3 vWorld;
void main() {
  vNormal = aPos;
  vWorld = uCentre + aPos * uRadius;
  gl_Position = uViewProj * vec4(vWorld, 1.0);
}`;

const SPHERE_FS = `#version 300 es
precision highp float;
in vec3 vNormal;
in vec3 vWorld;
uniform vec3 uColour;
uniform vec3 uColour2;
uniform vec3 uLight;
uniform vec3 uEye;
uniform float uEmissive;
uniform float uAtmos;
uniform vec3 uAtmosColour;
uniform float uBands;
uniform float uSeed;
out vec4 outColour;
float hash(vec3 p) { p = fract(p * 0.3183099 + vec3(0.1, 0.2, 0.3)); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float noise(vec3 x) {
  vec3 i = floor(x), f = fract(x);
  f = f * f * (3.0 - 2.0 * f);
  return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
             mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}
void main() {
  vec3 n = normalize(vNormal);
  vec3 v = normalize(uEye - vWorld);
  float facing = max(dot(n, v), 0.0);
  vec3 seed = vec3(uSeed, uSeed * 1.7, uSeed * 2.3);
  if (uEmissive > 0.5) {
    // A star: limb darkened, with a slow mottle.
    float mottle = noise(n * 9.0 + seed) * 0.5 + noise(n * 23.0 + seed) * 0.25;
    vec3 c = uColour * (0.55 + 0.45 * pow(facing, 0.6)) * (0.9 + 0.25 * mottle);
    outColour = vec4(c + vec3(0.15) * pow(facing, 3.0), 1.0);
    return;
  }
  // The surface: latitude bands for giants, patchy noise for rocks.
  float pattern;
  if (uBands > 0.0) pattern = 0.5 + 0.5 * sin(n.z * uBands + noise(n * 4.0 + seed) * 2.5 + uSeed);
  else pattern = noise(n * 3.0 + seed) * 0.65 + noise(n * 9.0 + seed) * 0.35;
  vec3 base = mix(uColour, uColour2, smoothstep(0.3, 0.7, pattern));
  vec3 l = normalize(uLight - vWorld);
  float lit = dot(n, l);
  float diffuse = max(lit, 0.0);
  vec3 h = normalize(l + v);
  float spec = pow(max(dot(n, h), 0.0), 40.0) * 0.22 * step(0.0, lit);
  float fresnel = pow(1.0 - facing, 3.0);
  vec3 c = base * (0.045 + 0.955 * diffuse) + vec3(spec);
  c += uAtmosColour * fresnel * uAtmos * (0.15 + 0.85 * smoothstep(-0.35, 0.5, lit));
  outColour = vec4(c, 1.0);
}`;

const QUAD_VS = `#version 300 es
layout(location = 0) in vec2 aCorner;
uniform mat4 uViewProj;
uniform vec3 uCentre;
uniform vec3 uAxisU;
uniform vec3 uAxisV;
uniform float uSize;
out vec2 vCorner;
void main() {
  vCorner = aCorner;
  gl_Position = uViewProj * vec4(uCentre + (uAxisU * aCorner.x + uAxisV * aCorner.y) * uSize, 1.0);
}`;

const GLOW_FS = `#version 300 es
precision highp float;
in vec2 vCorner;
uniform vec3 uColour;
uniform float uStrength;
out vec4 outColour;
void main() {
  float d = length(vCorner);
  if (d > 1.0) discard;
  // Three layers: a hot core, a corona, and a wide faint halo.
  float a = exp(-d * d * 60.0) * 1.2 + exp(-d * 9.0) * 0.45 + pow(1.0 - d, 3.0) * 0.12;
  outColour = vec4(uColour * a * uStrength, 1.0);
}`;

const RING_FS = `#version 300 es
precision highp float;
in vec2 vCorner;
uniform vec3 uColour;
uniform float uInner;
uniform float uOpacity;
uniform float uSeed;
uniform float uLit;
out vec4 outColour;
void main() {
  float r = length(vCorner);
  if (r > 1.0 || r < uInner) discard;
  float t = (r - uInner) / (1.0 - uInner);
  float bands = 0.55 + 0.25 * sin(t * 47.0 + uSeed) + 0.2 * sin(t * 131.0 + uSeed * 3.1);
  float edge = smoothstep(0.0, 0.06, t) * smoothstep(1.0, 0.9, t);
  outColour = vec4(uColour * uLit, uOpacity * bands * edge);
}`;

const LINE_VS = `#version 300 es
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec4 aColour;
uniform mat4 uViewProj;
out vec4 vColour;
void main() { vColour = aColour; gl_Position = uViewProj * vec4(aPos, 1.0); }`;

const LINE_FS = `#version 300 es
precision mediump float;
in vec4 vColour;
out vec4 outColour;
void main() { outColour = vColour; }`;

const SKY_VS = `#version 300 es
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec2 aStar;
uniform mat4 uViewProj;
uniform float uScale;
out float vBright;
out float vTint;
void main() {
  vBright = aStar.x;
  vTint = aStar.y;
  vec4 p = uViewProj * vec4(aPos, 0.0);
  gl_Position = p.xyww;
  gl_PointSize = (1.0 + aStar.x * 1.8) * uScale;
}`;

const SKY_FS = `#version 300 es
precision mediump float;
in float vBright;
in float vTint;
out vec4 outColour;
void main() {
  float d = length(gl_PointCoord - 0.5) * 2.0;
  if (d > 1.0) discard;
  vec3 tint = mix(vec3(0.75, 0.82, 1.0), vec3(1.0, 0.88, 0.75), vTint);
  outColour = vec4(tint * (0.25 + 0.6 * vBright) * (1.0 - d * d), 1.0);
}`;

// ---- Small maths ----

const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const norm = a => { const l = Math.hypot(a[0], a[1], a[2]) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };

function perspective(aspect) {
  const f = 1 / TAN, nf = 1 / (NEAR - FAR);
  return [f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, (FAR + NEAR) * nf, -1, 0, 0, 2 * FAR * NEAR * nf, 0];
}

function lookAt(eye, up) {
  const z = norm(eye), x = norm(cross(up, z)), y = cross(z, x);
  return [x[0], y[0], z[0], 0, x[1], y[1], z[1], 0, x[2], y[2], z[2], 0, -dot(x, eye), -dot(y, eye), -dot(z, eye), 1];
}

function multiply(a, b) {
  const out = new Array(16);
  for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) {
    out[c * 4 + r] = a[r] * b[c * 4] + a[4 + r] * b[c * 4 + 1] + a[8 + r] * b[c * 4 + 2] + a[12 + r] * b[c * 4 + 3];
  }
  return out;
}

/** A number in [0, 1) that is always the same for this id and salt. */
function hash(id, salt) { const x = Math.sin((Number(id) || 0) * 12.9898 + salt * 78.233) * 43758.5453; return x - Math.floor(x); }

function hex(colour) { const n = parseInt(colour.slice(1), 16); return [(n >> 16 & 255) / 255, (n >> 8 & 255) / 255, (n & 255) / 255]; }

// ---- The view ----

class SystemMap3D {
  constructor(map, galaxy) {
    this.map = map;
    this.galaxy = galaxy;
    this.active = false;
    this.failed = null;          // why 3D cannot run, once we know
    this.gl = null;
    this.raf = 0;
    this.systemId = null;
    this.views = new Map();      // the camera, by system
    this.camera = { target: [0, 0, 0], dist: 3e11, yaw: -Math.PI / 2, pitch: 0.6 };
    this.goal = { ...this.camera };
    this.follow = null;
    this.autoRotate = false;
    this.tilt = true;            // flat orbits get a small made-up inclination so they read in 3D
    this.hits = [];
    this.pointers = new Map();
    this.press = null;
    this.hover = null;
    this.last = 0;

    const centre = map.canvas.parentElement;
    this.canvas = document.createElement('canvas');
    this.canvas.className = 'm3d-gl';
    this.canvas.tabIndex = 0;
    this.canvas.setAttribute('aria-label', 'System map in 3D. Drag to turn, right-drag or Shift-drag to move, wheel to zoom, double-click to focus.');
    this.canvas.hidden = true;
    this.overlay = document.createElement('canvas');
    this.overlay.className = 'm3d-overlay';
    this.overlay.hidden = true;
    this.overlay.setAttribute('aria-hidden', 'true');
    map.canvas.after(this.canvas, this.overlay);
    this.ctx = this.overlay.getContext('2d');
    this.hud = this.buildHud();
    this.overlay.after(this.hud);
    this.listen();
    new ResizeObserver(() => { if (this.active) this.resize(); }).observe(this.canvas);
  }

  get system() { return this.galaxy.systems.get(this.map.systemId) ?? null; }

  buildHud() {
    const hud = document.createElement('div');
    hud.className = 'm3d-hud';
    hud.hidden = true;
    const button = (text, title, onclick) => {
      const b = document.createElement('button');
      b.type = 'button';
      b.textContent = text;
      b.title = title;
      b.onclick = onclick;
      hud.append(b);
      return b;
    };
    button('Reset camera', 'Look at the whole system again (Home)', () => this.fit());
    this.rotateButton = button('Auto-rotate', 'Turn slowly round the target', () => {
      this.autoRotate = !this.autoRotate;
      this.rotateButton.setAttribute('aria-pressed', String(this.autoRotate));
    });
    this.rotateButton.setAttribute('aria-pressed', 'false');
    this.tiltButton = button('Tilt flat orbits', 'Give orbits that lie flat a small made-up inclination so they read in 3D', () => {
      this.tilt = !this.tilt;
      this.tiltButton.setAttribute('aria-pressed', String(this.tilt));
    });
    this.tiltButton.setAttribute('aria-pressed', 'true');
    return hud;
  }

  /** Makes the WebGL2 context and what it draws with; false, with `failed` set, when it cannot. */
  init() {
    if (this.gl) return true;
    let gl = null;
    try { gl = this.canvas.getContext('webgl2', { antialias: true, alpha: false, premultipliedAlpha: false }); } catch { gl = null; }
    if (!gl) { this.failed = 'This browser has no WebGL2, so the map stays in 2D.'; return false; }
    if (!this.contextListening) {
      this.contextListening = true;
      this.canvas.addEventListener('webglcontextlost', e => {
        e.preventDefault();
        this.gl = null;
        this.failed = 'The 3D view lost its graphics context, so the map is back in 2D.';
        this.onFail?.(this.failed);
      });
      this.canvas.addEventListener('webglcontextrestored', () => { this.failed = null; this.onRestore?.(); });
    }
    try {
      this.programs = {
        sphere: this.program(gl, SPHERE_VS, SPHERE_FS),
        glow: this.program(gl, QUAD_VS, GLOW_FS),
        ring: this.program(gl, QUAD_VS, RING_FS),
        line: this.program(gl, LINE_VS, LINE_FS),
        sky: this.program(gl, SKY_VS, SKY_FS),
      };
    } catch (error) {
      this.failed = `The 3D view could not start (${error.message}), so the map stays in 2D.`;
      return false;
    }
    this.gl = gl;
    this.buildMeshes();
    return true;
  }

  program(gl, vs, fs) {
    const shader = (type, source) => {
      const s = gl.createShader(type);
      gl.shaderSource(s, source);
      gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS) && !gl.isContextLost()) throw new Error(gl.getShaderInfoLog(s) || 'shader');
      return s;
    };
    const p = gl.createProgram();
    gl.attachShader(p, shader(gl.VERTEX_SHADER, vs));
    gl.attachShader(p, shader(gl.FRAGMENT_SHADER, fs));
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS) && !gl.isContextLost()) throw new Error(gl.getProgramInfoLog(p) || 'link');
    const cache = new Map();
    return {
      p,
      u: name => {
        if (!cache.has(name)) cache.set(name, gl.getUniformLocation(p, name));
        return cache.get(name);
      },
    };
  }

  buildMeshes() {
    const { gl } = this;
    // A UV sphere: its positions are its normals.
    const LAT = 24, LON = 48, positions = [], indices = [];
    for (let i = 0; i <= LAT; i++) {
      const t = Math.PI * i / LAT;
      for (let j = 0; j <= LON; j++) {
        const f = 2 * Math.PI * j / LON;
        positions.push(Math.sin(t) * Math.cos(f), Math.sin(t) * Math.sin(f), Math.cos(t));
      }
    }
    for (let i = 0; i < LAT; i++) for (let j = 0; j < LON; j++) {
      const a = i * (LON + 1) + j, b = a + LON + 1;
      indices.push(a, b, a + 1, b, b + 1, a + 1);
    }
    this.sphere = { vao: gl.createVertexArray(), count: indices.length };
    gl.bindVertexArray(this.sphere.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(positions), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 0, 0);
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint16Array(indices), gl.STATIC_DRAW);

    this.quad = gl.createVertexArray();
    gl.bindVertexArray(this.quad);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);

    // Orbit lines are rebuilt every frame: xyz and rgba, interleaved.
    this.lines = { vao: gl.createVertexArray(), buffer: gl.createBuffer(), count: 0 };
    gl.bindVertexArray(this.lines.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.lines.buffer);
    gl.bufferData(gl.ARRAY_BUFFER, 7 * 4, gl.DYNAMIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 28, 0);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 4, gl.FLOAT, false, 28, 12);

    // The sky: the same stars every time.
    let s = 1234567;
    const random = () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; };
    const STARS = 1800, sky = new Float32Array(STARS * 5);
    for (let i = 0; i < STARS; i++) {
      const z = random() * 2 - 1, f = random() * 2 * Math.PI, r = Math.sqrt(1 - z * z);
      sky.set([r * Math.cos(f), r * Math.sin(f), z, random() ** 4, random()], i * 5);
    }
    this.sky = { vao: gl.createVertexArray(), count: STARS };
    gl.bindVertexArray(this.sky.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, sky, gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 3, gl.FLOAT, false, 20, 0);
    gl.enableVertexAttribArray(1);
    gl.vertexAttribPointer(1, 2, gl.FLOAT, false, 20, 12);
    gl.bindVertexArray(null);
  }

  // ---- Showing and hiding ----

  /** Shows the 3D view; false (with `failed` set) when it cannot run here. */
  start() {
    if (!this.init()) return false;
    this.active = true;
    this.canvas.hidden = this.overlay.hidden = this.hud.hidden = false;
    this.resize();
    if (this.systemId !== this.map.systemId) this.switchSystem();
    this.last = performance.now();
    if (!this.raf) this.raf = requestAnimationFrame(t => this.frame(t));
    this.canvas.focus({ preventScroll: true });
    return true;
  }

  stop() {
    this.active = false;
    if (this.raf) cancelAnimationFrame(this.raf);
    this.raf = 0;
    this.canvas.hidden = this.overlay.hidden = this.hud.hidden = true;
    this.pointers.clear();
    this.press = null;
  }

  resize() {
    const ratio = window.devicePixelRatio || 1;
    this.width = this.canvas.clientWidth;
    this.height = this.canvas.clientHeight;
    for (const c of [this.canvas, this.overlay]) {
      c.width = Math.max(1, Math.round(this.width * ratio));
      c.height = Math.max(1, Math.round(this.height * ratio));
    }
    this.ratio = ratio;
    this.ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  }

  /** The 2D map moved to another system: keep where we were looking, and look at the new one as we last did, or whole. */
  switchSystem() {
    if (this.systemId) this.views.set(this.systemId, { camera: { ...this.goal, target: [...this.goal.target] }, follow: this.follow });
    this.systemId = this.map.systemId;
    this.hits = [];
    this.pointers.clear();
    this.press = null;
    const seen = this.views.get(this.systemId);
    if (seen) {
      this.follow = seen.follow;
      this.goal = { ...seen.camera, target: [...seen.camera.target] };
      this.camera = { ...seen.camera, target: [...seen.camera.target] };
    } else {
      this.fit();
      this.camera = { ...this.goal, target: [...this.goal.target] };
    }
  }

  // ---- Camera ----

  fit() {
    this.follow = null;
    const system = this.system;
    let reach = 0, any = 0;
    if (system) {
      const at = this.galaxy.shownTime(system), memo = new Map();
      for (const e of system.entities.values()) {
        const p = positionOf(e, system, at, memo), r = Math.hypot(p.x, p.y);
        any = Math.max(any, r);
        if (e.kind === 'Planet' || e.kind === 'Star') reach = Math.max(reach, r);
      }
    }
    const aspect = this.width && this.height ? Math.min(1, this.width / this.height) : 1;
    this.goal = { target: [0, 0, 0], dist: (reach || any || 1.5e11) * 1.15 / (TAN * aspect), yaw: -Math.PI / 2, pitch: 0.6 };
  }

  zoom(factor) {
    this.goal.dist = Math.min(MAX_DIST, Math.max(MIN_DIST, this.goal.dist / factor));
  }

  /** Flies to an entity and keeps it in the middle. */
  focus(id) {
    const system = this.system, entity = system?.entities.get(id);
    if (!entity) return;
    if (entity.kind === 'Star' && !entity.conic) { this.fit(); return; }
    this.follow = id;
    const body = entity.views.ColonyView ? system.entities.get(entity.views.ColonyView.PlanetEntityId) : entity;
    const radius = num(body?.views.MassVolumeView?.RadiusMetres);
    const parent = entity.conic && system.entities.get(entity.conic.parent);
    if (radius > 1000 && entity.kind !== 'Ship') this.goal.dist = radius * 14;
    else if (parent && parent.kind !== 'Star') this.goal.dist = Math.abs(entity.conic.a) * 3;
    else this.goal.dist = Math.min(this.goal.dist, 3e9);
    this.goal.dist = Math.min(MAX_DIST, Math.max(MIN_DIST, this.goal.dist));
  }

  /** Camera axes and the eye, in render space (target at the origin, one unit away). */
  axes() {
    const { yaw, pitch } = this.camera;
    const eye = [Math.cos(pitch) * Math.cos(yaw), Math.cos(pitch) * Math.sin(yaw), Math.sin(pitch)];
    const right = norm(cross([0, 0, 1], eye)), up = cross(eye, right);
    return { eye, right, up, forward: [-eye[0], -eye[1], -eye[2]] };
  }

  pan(dx, dy) {
    const { right, up } = this.axes(), k = 2 * TAN * this.goal.dist / Math.max(1, this.height);
    this.follow = null;
    const t = this.goal.target;
    this.goal.target = [t[0] - (right[0] * dx - up[0] * dy) * k, t[1] - (right[1] * dx - up[1] * dy) * k, t[2] - (right[2] * dx - up[2] * dy) * k];
  }

  // ---- Input ----

  listen() {
    const c = this.canvas;
    c.addEventListener('contextmenu', e => e.preventDefault());
    c.addEventListener('wheel', e => {
      e.preventDefault();
      const step = e.deltaMode === 1 ? e.deltaY * 30 : e.deltaY;
      this.zoom(Math.exp(-Math.max(-300, Math.min(300, step)) * 0.0018));
    }, { passive: false });
    c.addEventListener('pointerdown', e => {
      c.setPointerCapture(e.pointerId);
      this.pointers.set(e.pointerId, { x: e.offsetX, y: e.offsetY });
      if (this.pointers.size === 1) this.press = { x: e.offsetX, y: e.offsetY, moved: false, pan: e.button !== 0 || e.shiftKey };
      else if (this.press) this.press.moved = true;
    });
    c.addEventListener('pointermove', e => {
      this.hover = { x: e.offsetX, y: e.offsetY };
      const was = this.pointers.get(e.pointerId);
      if (!was) return;
      const now = { x: e.offsetX, y: e.offsetY };
      if (this.pointers.size === 2) {
        const other = [...this.pointers].find(([id]) => id !== e.pointerId)[1];
        const before = Math.hypot(was.x - other.x, was.y - other.y), after = Math.hypot(now.x - other.x, now.y - other.y);
        if (before > 0 && after > 0) this.zoom(after / before);
      } else if (this.press) {
        if (!this.press.moved && Math.hypot(now.x - this.press.x, now.y - this.press.y) < 4) return;
        this.press.moved = true;
        if (this.press.pan) this.pan(now.x - was.x, now.y - was.y);
        else {
          this.goal.yaw -= (now.x - was.x) * 0.006;
          this.goal.pitch = Math.max(-1.52, Math.min(1.52, this.goal.pitch + (now.y - was.y) * 0.006));
        }
      }
      this.pointers.set(e.pointerId, now);
    });
    const release = e => {
      this.pointers.delete(e.pointerId);
      if (this.pointers.size > 0) return;
      if (e.type === 'pointerup' && this.press && !this.press.moved && e.button === 0) this.click(e.offsetX, e.offsetY);
      this.press = null;
    };
    c.addEventListener('pointerup', release);
    c.addEventListener('pointercancel', release);
    c.addEventListener('pointerleave', () => { this.hover = null; });
    c.addEventListener('dblclick', e => { const id = this.under(e.offsetX, e.offsetY)[0]; if (id != null) this.focus(id); });
    c.addEventListener('keydown', e => {
      const turn = { ArrowLeft: [0.12, 0], ArrowRight: [-0.12, 0], ArrowUp: [0, -0.1], ArrowDown: [0, 0.1] }[e.key];
      if (turn) { this.goal.yaw += turn[0]; this.goal.pitch = Math.max(-1.52, Math.min(1.52, this.goal.pitch + turn[1])); }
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
    if (this.map.picking) { this.map.handlers.onPick({ id: ids[0] ?? null, at: this.groundAt(x, y) }); return; }
    const next = ids.length ? ids[(ids.indexOf(this.map.selected) + 1) % ids.length] : null;
    this.map.handlers.onSelect(next);
  }

  /** The point of the system's plane (through the camera's target) under this place on the screen, metres. */
  groundAt(x, y) {
    const { eye, right, up, forward } = this.axes();
    const sx = (2 * x / Math.max(1, this.width) - 1) * TAN * this.width / Math.max(1, this.height), sy = (1 - 2 * y / Math.max(1, this.height)) * TAN;
    const dir = [forward[0] + right[0] * sx + up[0] * sy, forward[1] + right[1] * sx + up[1] * sy, forward[2] + right[2] * sx + up[2] * sy];
    const t = Math.abs(dir[2]) > 1e-6 ? -eye[2] / dir[2] : 0;
    const k = t > 0 ? t : 0, { target, dist } = this.camera;
    return { x: target[0] + (eye[0] + dir[0] * k) * dist, y: target[1] + (eye[1] + dir[1] * k) * dist };
  }

  // ---- Where things are, in 3D ----

  /** The orbit's plane axes in 3D, with a made-up tilt for flat natural orbits when asked. */
  orbitAxes(e) {
    const o = e.orbit;
    let inc = num(o.InclinationRad) || 0, node = num(o.LongitudeOfAscendingNodeRad) || 0;
    if (this.tilt && Math.abs(inc) < 1e-4 && e.kind !== 'Ship' && BODY.has(e.kind)) {
      inc = (hash(e.id, 1) * 2 - 1) * ARTISTIC_TILT;
      node = hash(e.id, 2) * 2 * Math.PI;
    }
    const peri = num(o.ArgumentOfPeriapsisRad) || 0;
    const cn = Math.cos(node), sn = Math.sin(node), cp = Math.cos(peri), sp = Math.sin(peri), ci = Math.cos(inc), si = Math.sin(inc);
    return { p: [cn * cp - sn * sp * ci, sn * cp + cn * sp * ci, sp * si], q: [-cn * sp - sn * cp * ci, -sn * sp + cn * cp * ci, cp * si] };
  }

  /** The point of the orbit at this eccentric anomaly, relative to its parent, metres. */
  orbitPoint(conic, axes, x) {
    const { a, e, b } = conic;
    const along = e < 1 ? a * (Math.cos(x) - e) : Math.abs(a) * (e - Math.cosh(x));
    const across = e < 1 ? b * Math.sin(x) : b * Math.sinh(x);
    return [along * axes.p[0] + across * axes.q[0], along * axes.p[1] + across * axes.q[1], along * axes.p[2] + across * axes.q[2]];
  }

  place(e, ctx, depth = 0) {
    const known = ctx.memo3.get(e.id);
    if (known) return known;
    const { system, at } = ctx;
    let result;
    if (e.conic) {
      const parent = depth < 12 ? system.entities.get(e.conic.parent) : null;
      const base = parent && parent !== e ? this.place(parent, ctx, depth + 1) : [0, 0, 0];
      const rel = this.orbitPoint(e.conic, this.axesOf(e, ctx), anomalyAt(e.conic, at));
      result = [base[0] + rel[0], base[1] + rel[1], base[2] + rel[2]];
    } else {
      const flat = positionOf(e, system, at, ctx.memo2);
      const parentId = e.views.ColonyView?.PlanetEntityId ?? e.views.LinearMotionView?.ParentId ?? e.views.PositionView?.ParentId;
      const parent = depth < 12 && parentId != null ? system.entities.get(parentId) : null;
      if (parent && parent !== e) {
        const base = this.place(parent, ctx, depth + 1), flatBase = positionOf(parent, system, at, ctx.memo2);
        result = e.views.ColonyView ? base : [base[0] + flat.x - flatBase.x, base[1] + flat.y - flatBase.y, base[2]];
      } else result = [flat.x, flat.y, 0];
    }
    ctx.memo3.set(e.id, result);
    return result;
  }

  axesOf(e, ctx) {
    let axes = ctx.axes.get(e.id);
    if (!axes) { axes = this.orbitAxes(e); ctx.axes.set(e.id, axes); }
    return axes;
  }

  isMinorHidden(e) {
    return MINOR.has(e.kind) && !this.map.showMinor && e.id !== this.map.selected && e.id !== this.follow;
  }

  // ---- Drawing ----

  frame(now) {
    this.raf = 0;
    if (!this.active) return;
    const dt = Math.min(0.1, Math.max(0, (now - this.last) / 1000));
    this.last = now;
    try { this.draw(dt); } catch (error) {
      // A frame that throws would throw every frame: go back to 2D and say so once.
      this.failed = `The 3D view stopped (${error.message}), so the map is back in 2D.`;
      this.onFail?.(this.failed);
      return;
    }
    if (this.active) this.raf = requestAnimationFrame(t => this.frame(t));
  }

  draw(dt) {
    const { gl } = this;
    if (!gl || gl.isContextLost()) return;
    if (this.systemId !== this.map.systemId) this.switchSystem();
    if (this.canvas.clientWidth !== this.width || this.canvas.clientHeight !== this.height) this.resize();
    const system = this.system;
    const W = this.width, H = this.height;
    this.ctx.clearRect(0, 0, W, H);
    this.hits = [];
    gl.viewport(0, 0, this.canvas.width, this.canvas.height);
    gl.clearColor(0.016, 0.03, 0.055, 1);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    if (!system || W < 2 || H < 2) return;

    const at = this.galaxy.shownTime(system);
    const ctx = { system, at, memo2: new Map(), memo3: new Map(), axes: new Map() };
    const entities = [...system.entities.values()].filter(e => e.onMap && !e.views.BeamView && !this.isMinorHidden(e));

    // The camera eases toward where it is going; a followed entity pulls the target along.
    if (this.autoRotate && !this.press) this.goal.yaw += dt * 0.08;
    const followed = this.follow != null ? system.entities.get(this.follow) : null;
    if (this.follow != null && !followed) this.follow = null;
    if (followed) this.goal.target = this.place(followed, ctx);
    const ease = 1 - Math.exp(-dt * 7), cam = this.camera, goal = this.goal;
    cam.yaw += (goal.yaw - cam.yaw) * ease;
    cam.pitch += (goal.pitch - cam.pitch) * ease;
    // On a fly-to the target comes first and the zoom in waits for it, so what we fly to stays on the screen.
    const away = Math.hypot(...sub(goal.target, cam.target)) / cam.dist;
    const zoomEase = goal.dist < cam.dist && away > 0.15 ? 0 : ease;
    cam.dist = Math.exp(Math.log(cam.dist) + (Math.log(goal.dist) - Math.log(cam.dist)) * zoomEase);
    // A followed entity that is nearly there is held exactly, so a moving ship does not trail behind the middle.
    const move = followed && away < 0.01 ? 1 : 1 - Math.exp(-dt * 10);
    for (let i = 0; i < 3; i++) cam.target[i] += (goal.target[i] - cam.target[i]) * move;

    const { eye, right, up } = this.axes();
    const viewProj = multiply(perspective(W / H), lookAt(eye, Math.abs(Math.cos(cam.pitch)) < 1e-3 ? [0, 1, 0] : [0, 0, 1]));
    const toRender = p => [(p[0] - cam.target[0]) / cam.dist, (p[1] - cam.target[1]) / cam.dist, (p[2] - cam.target[2]) / cam.dist];
    const project = r => {
      const m = viewProj, w = m[3] * r[0] + m[7] * r[1] + m[11] * r[2] + m[15];
      if (w <= NEAR) return null;
      return {
        x: (m[0] * r[0] + m[4] * r[1] + m[8] * r[2] + m[12]) / w * W / 2 + W / 2,
        y: H / 2 - (m[1] * r[0] + m[5] * r[1] + m[9] * r[2] + m[13]) / w * H / 2,
        w,
      };
    };
    const pxPerUnit = w => H / (2 * TAN * w);

    // The sky, at infinity.
    gl.disable(gl.DEPTH_TEST);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE);
    const sky = this.programs.sky;
    gl.useProgram(sky.p);
    gl.uniformMatrix4fv(sky.u('uViewProj'), false, viewProj);
    gl.uniform1f(sky.u('uScale'), this.ratio);
    gl.bindVertexArray(this.sky.vao);
    gl.drawArrays(gl.POINTS, 0, this.sky.count);

    // The light: the brightest star (the first, for want of a better rule).
    const stars = entities.filter(e => e.kind === 'Star');
    const lightAt = stars.length ? toRender(this.place(stars[0], ctx)) : toRender([0, 0, 0]);

    // Bodies, as lit spheres; markers and labels are drawn over them on the 2D canvas.
    gl.enable(gl.DEPTH_TEST);
    gl.depthMask(true);
    gl.disable(gl.BLEND);
    const sphere = this.programs.sphere;
    gl.useProgram(sphere.p);
    gl.uniformMatrix4fv(sphere.u('uViewProj'), false, viewProj);
    gl.uniform3fv(sphere.u('uEye'), eye);
    gl.uniform3fv(sphere.u('uLight'), lightAt);
    gl.bindVertexArray(this.sphere.vao);
    const drawn = [], labels = [], rings = [];
    for (const e of entities) {
      const world = this.place(e, ctx), r = toRender(world), s = project(r);
      if (!BODY.has(e.kind)) { drawn.push({ e, world, r, s }); continue; }
      if (!s) continue;
      const real = num(e.views.MassVolumeView?.RadiusMetres) / cam.dist || 0;
      const least = (LEAST_PX[e.kind] ?? 1.5) / pxPerUnit(s.w);
      const radius = Math.max(real, least);
      const look = this.look(e);
      gl.uniform3fv(sphere.u('uCentre'), r);
      gl.uniform1f(sphere.u('uRadius'), radius);
      gl.uniform3fv(sphere.u('uColour'), look.colour);
      gl.uniform3fv(sphere.u('uColour2'), look.colour2);
      gl.uniform1f(sphere.u('uEmissive'), e.kind === 'Star' ? 1 : 0);
      gl.uniform1f(sphere.u('uAtmos'), look.atmos);
      gl.uniform3fv(sphere.u('uAtmosColour'), look.atmosColour);
      gl.uniform1f(sphere.u('uBands'), look.bands);
      gl.uniform1f(sphere.u('uSeed'), hash(e.id, 3) * 40);
      gl.drawElements(gl.TRIANGLES, this.sphere.count, gl.UNSIGNED_SHORT, 0);
      const ringData = e.views.BodySurfaceView?.Rings;
      if (ringData && num(ringData.OuterM) > 0) rings.push({ e, r, ring: ringData, scale: real > 0 ? radius / real : 1 });
      drawn.push({ e, world, r, s, radius: radius * pxPerUnit(s.w), look });
    }

    // Orbits: depth tested against the spheres, written into nothing.
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
    gl.depthMask(false);
    this.drawOrbits(entities, ctx, toRender, project, pxPerUnit, viewProj);

    // Rings round their planets, in the planet's equator.
    if (rings.length) {
      const ring = this.programs.ring;
      gl.useProgram(ring.p);
      gl.uniformMatrix4fv(ring.u('uViewProj'), false, viewProj);
      gl.bindVertexArray(this.quad);
      for (const { e, r, ring: data, scale } of rings) {
        const tilt = (num(e.views.BodyView?.AxialTiltDegrees) || 0) * Math.PI / 180, azimuth = (num(e.views.BodyView?.PoleAzimuthDeg) || 0) * Math.PI / 180;
        const pole = [Math.sin(tilt) * Math.cos(azimuth), Math.sin(tilt) * Math.sin(azimuth), Math.cos(tilt)];
        const u = norm(cross(pole, Math.abs(pole[2]) > 0.9 ? [1, 0, 0] : [0, 0, 1])), v = cross(pole, u);
        const inner = Math.min(0.98, Math.max(0, num(data.InnerM) / num(data.OuterM)));
        const toLight = norm(sub(lightAt, r));
        gl.uniform3fv(ring.u('uCentre'), r);
        gl.uniform3fv(ring.u('uAxisU'), u);
        gl.uniform3fv(ring.u('uAxisV'), v);
        gl.uniform1f(ring.u('uSize'), num(data.OuterM) / cam.dist * scale);
        gl.uniform1f(ring.u('uInner'), inner);
        gl.uniform1f(ring.u('uOpacity'), Math.min(0.85, Math.max(0.15, num(data.Opacity) || 0.5)));
        gl.uniform3fv(ring.u('uColour'), [(num(data.R) || 200) / 255, (num(data.G) || 190) / 255, (num(data.B) || 170) / 255]);
        gl.uniform1f(ring.u('uSeed'), hash(e.id, 4) * 20);
        gl.uniform1f(ring.u('uLit'), 0.45 + 0.55 * Math.abs(dot(pole, toLight)));
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
      }
    }

    // Each star's glow: a camera-facing billboard, added on.
    gl.blendFunc(gl.ONE, gl.ONE);
    const glow = this.programs.glow;
    gl.useProgram(glow.p);
    gl.uniformMatrix4fv(glow.u('uViewProj'), false, viewProj);
    gl.uniform3fv(glow.u('uAxisU'), right);
    gl.uniform3fv(glow.u('uAxisV'), up);
    gl.bindVertexArray(this.quad);
    for (const d of drawn) {
      if (d.e.kind !== 'Star' || !d.s) continue;
      const radiusUnits = d.radius / pxPerUnit(d.s.w);
      gl.uniform3fv(glow.u('uCentre'), d.r);
      gl.uniform1f(glow.u('uSize'), Math.max(radiusUnits * 9, 70 / pxPerUnit(d.s.w)));
      gl.uniform3fv(glow.u('uColour'), d.look.colour);
      gl.uniform1f(glow.u('uStrength'), 0.9);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    }
    gl.bindVertexArray(null);
    gl.depthMask(true);

    this.drawMarkers(drawn, labels, system, ctx, toRender, project);
    this.drawLabels(labels);
    if (this.map.picking && this.hover) this.drawPick();
  }

  drawOrbits(entities, ctx, toRender, project, pxPerUnit, viewProj) {
    const { gl } = this, data = [], selected = this.map.selected;
    for (const e of entities) {
      if (!e.conic) continue;
      const own = e.id === selected;
      if (MINOR.has(e.kind) && !own) continue;
      const parent = ctx.system.entities.get(e.conic.parent);
      const base = parent && parent !== e ? this.place(parent, ctx) : [0, 0, 0];
      const baseR = toRender(base), baseS = project(baseR);
      const size = Math.abs(e.conic.a) / this.camera.dist * pxPerUnit(baseS ? baseS.w : 1);
      if (size < 6 && !own) continue;
      const axes = this.axesOf(e, ctx);
      const colour = own ? [1, 1, 1, 0.75] : e.kind === 'Ship' ? [0.37, 0.84, 1, 0.4] : e.kind === 'Moon' ? [0.36, 0.5, 0.65, 0.4] : [0.36, 0.53, 0.7, 0.6];
      const points = [];
      if (e.conic.e < 1) {
        // Closest together near where the entity is now, so the line still runs through it zoomed far in.
        const now = anomalyAt(e.conic, ctx.at), STEPS = 96;
        for (let i = -STEPS; i <= STEPS; i++) {
          const t = i / STEPS;
          points.push(this.orbitPoint(e.conic, axes, now + Math.PI * Math.sign(t) * Math.abs(t) ** 2.5));
        }
      } else {
        const reach = Number.isFinite(e.conic.soi) && e.conic.soi > 0 ? e.conic.soi : Math.abs(e.conic.a) * 40;
        const edge = Math.acosh(Math.max(1, (reach / Math.abs(e.conic.a) + 1) / e.conic.e));
        for (let i = 0; i <= 128; i++) points.push(this.orbitPoint(e.conic, axes, -edge + 2 * edge * i / 128));
      }
      for (let i = 1; i < points.length; i++) {
        for (const p of [points[i - 1], points[i]]) {
          const r = toRender([base[0] + p[0], base[1] + p[1], base[2] + p[2]]);
          data.push(r[0], r[1], r[2], colour[0], colour[1], colour[2], colour[3]);
        }
      }
    }
    if (!data.length) return;
    const line = this.programs.line;
    gl.useProgram(line.p);
    gl.uniformMatrix4fv(line.u('uViewProj'), false, viewProj);
    gl.bindVertexArray(this.lines.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.lines.buffer);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(data), gl.DYNAMIC_DRAW);
    gl.drawArrays(gl.LINES, 0, data.length / 7);
  }

  /** How a body looks: two surface colours, its air, and whether it is banded. */
  look(e) {
    if (e.kind === 'Star') {
      const tint = STAR_TINT[String(e.views.StarView?.SpectralType ?? 'G')[0]] ?? STAR_TINT.G;
      return { colour: tint, colour2: tint, atmos: 0, atmosColour: [0, 0, 0], bands: 0 };
    }
    const type = String(e.views.BodyView?.BodyType ?? '');
    const air = num(e.views.AtmosphereView?.PressureAtm) || 0, water = e.views.AtmosphereView?.Hydrosphere;
    const temp = num(e.views.BodyView?.SurfaceTemperatureC ?? e.views.AtmosphereView?.SurfaceTemperatureC);
    const h = hash(e.id, 5);
    if (/ice\s*giant/i.test(type)) return { colour: [0.45, 0.72, 0.82], colour2: [0.62, 0.86, 0.92], atmos: 0.8, atmosColour: [0.55, 0.85, 1], bands: 14 };
    if (/gas/i.test(type)) {
      return { colour: [0.72 + h * 0.15, 0.6, 0.45], colour2: [0.92, 0.84, 0.7], atmos: 0.6, atmosColour: [1, 0.9, 0.75], bands: 22 + h * 10 };
    }
    let colour, colour2;
    if (water) { colour = [0.14, 0.3, 0.6]; colour2 = [0.3, 0.5, 0.3]; }
    else if (temp > 150) { colour = [0.7, 0.5, 0.32]; colour2 = [0.85, 0.7, 0.45]; }
    else if (temp < -120) { colour = [0.72, 0.76, 0.8]; colour2 = [0.9, 0.92, 0.95]; }
    else if (e.kind === 'Comet') { colour = [0.55, 0.7, 0.72]; colour2 = [0.8, 0.9, 0.9]; }
    else { const g = 0.42 + h * 0.2; colour = [g, g * 0.92, g * 0.85]; colour2 = [g + 0.15, g + 0.1, g + 0.05]; }
    const atmos = air > 0.01 ? Math.min(1, 0.35 + 0.25 * Math.log10(1 + air * 10)) : 0;
    return { colour, colour2, atmos, atmosColour: water ? [0.45, 0.7, 1] : [1, 0.8, 0.6], bands: 0 };
  }

  drawMarkers(drawn, labels, system, ctx, toRender, project) {
    const g = this.ctx, selected = this.map.selected, W = this.width, H = this.height;
    g.lineWidth = 1.5;
    for (const { e, s, radius } of drawn) {
      if (!s || s.x < -100 || s.y < -100 || s.x > W + 100 || s.y > H + 100) continue;
      const own = e.id === selected;
      let r, rank, colour;
      if (e.views.ColonyView) {
        const body = drawn.find(d => d.e.id === e.views.ColonyView.PlanetEntityId);
        r = Math.max(8, (body?.radius ?? 4) + 4); rank = 5;
        colour = COLOURS[e.relation] && e.relation !== 'Owned' ? COLOURS[e.relation] : COLOURS.colony;
        g.strokeStyle = colour;
        g.beginPath(); g.arc(s.x, s.y, r, 0, 2 * Math.PI); g.stroke();
      } else if (e.views.JumpPointView) {
        r = 6; rank = 4; colour = COLOURS.jump;
        g.strokeStyle = colour;
        g.beginPath(); g.moveTo(s.x, s.y - r); g.lineTo(s.x + r, s.y); g.lineTo(s.x, s.y + r); g.lineTo(s.x - r, s.y); g.closePath(); g.stroke();
        if (e.views.JumpPointView.IsStabilized) { g.fillStyle = colour; g.beginPath(); g.arc(s.x, s.y, 2, 0, 2 * Math.PI); g.fill(); }
      } else if (e.views.GravSurveyView) {
        r = 3; rank = 1; colour = COLOURS.anomaly;
        g.strokeStyle = colour;
        g.beginPath(); g.moveTo(s.x - r, s.y); g.lineTo(s.x + r, s.y); g.moveTo(s.x, s.y - r); g.lineTo(s.x, s.y + r); g.stroke();
      } else if (BODY.has(e.kind)) {
        r = radius; rank = RANK[e.kind] ?? 0; colour = COLOURS[e.kind] ?? COLOURS.Planet;
      } else {
        // A ship, or what our sensors make of one.
        r = 5; rank = 7; colour = COLOURS[e.relation] ?? COLOURS.Unknown;
        g.globalAlpha = e.views.ContactView?.IsGhost ? 0.5 : 1;
        g.beginPath();
        if (e.kind === 'Ship' && !e.views.ContactView) { g.moveTo(s.x, s.y - 6); g.lineTo(s.x + 5, s.y + 5); g.lineTo(s.x - 5, s.y + 5); }
        else { g.moveTo(s.x - 5, s.y - 5); g.lineTo(s.x + 5, s.y - 5); g.lineTo(s.x, s.y + 5); }
        g.closePath();
        if (e.views.ContactView) { g.strokeStyle = colour; g.stroke(); } else { g.fillStyle = colour; g.fill(); }
        g.globalAlpha = 1;
      }

      if (own) {
        // Brackets, and a drop line to the system's plane so its height above it reads.
        const q = Math.min(r, 400) + 6;
        g.strokeStyle = '#fff';
        g.beginPath();
        for (const [dx, dy] of [[-1, -1], [1, -1], [1, 1], [-1, 1]]) {
          g.moveTo(s.x + dx * q, s.y + dy * (q - 5)); g.lineTo(s.x + dx * q, s.y + dy * q); g.lineTo(s.x + dx * (q - 5), s.y + dy * q);
        }
        g.stroke();
        const world = this.place(e, ctx), foot = project(toRender([world[0], world[1], 0]));
        const drop = foot ? Math.hypot(foot.x - s.x, foot.y - s.y) : 0;
        if (drop > 3 && drop < 250) {
          g.strokeStyle = 'rgba(255,255,255,.35)';
          g.setLineDash([3, 3]);
          g.beginPath(); g.moveTo(s.x, s.y); g.lineTo(foot.x, foot.y); g.stroke();
          g.setLineDash([]);
          g.beginPath(); g.arc(foot.x, foot.y, 2, 0, 2 * Math.PI); g.stroke();
        }
      }

      this.hits.push({ id: e.id, x: s.x, y: s.y, r, rank });
      // A body close to the one it goes around says nothing until we zoom in.
      let crowded = false;
      if (e.conic && !own && rank !== 7) {
        const parent = system.entities.get(e.conic.parent);
        const ps = parent ? project(toRender(this.place(parent, ctx))) : null;
        crowded = !ps || Math.hypot(ps.x - s.x, ps.y - s.y) < 22;
      }
      // Far labels are smaller and fainter, near ones a little larger.
      const near = Math.max(0, Math.min(1, 1.6 - Math.log10(Math.max(1, s.w)) * 0.8));
      if ((!crowded && e.kind !== 'Asteroid') || own) labels.push({ text: e.name, x: s.x, y: s.y, r, rank: own ? 10 : rank, colour, size: 10 + near * 2, alpha: own ? 1 : 0.55 + near * 0.45 });
    }
  }

  drawLabels(labels) {
    const g = this.ctx, taken = [];
    g.textBaseline = 'middle';
    for (const l of labels.sort((a, b) => b.rank - a.rank)) {
      g.font = `${l.size.toFixed(1)}px system-ui, sans-serif`;
      const width = g.measureText(l.text).width, x = l.x + Math.min(l.r, 60) + 5;
      // Right of it, or a line lower or higher when that is taken.
      const y = [l.y, l.y + 13, l.y - 13].find(y => !taken.some(t => x < t.x + t.w && t.x < x + width && Math.abs(t.y - y) < 12));
      if (y === undefined) continue;
      taken.push({ x, y, w: width });
      g.globalAlpha = l.alpha;
      g.fillStyle = 'rgba(4,8,14,.65)';
      g.fillRect(x - 2, y - 7, width + 4, 14);
      g.fillStyle = l.colour;
      g.fillText(l.text, x, y);
    }
    g.globalAlpha = 1;
  }

  drawPick() {
    const g = this.ctx, { x, y } = this.hover;
    g.strokeStyle = '#ffd866';
    g.lineWidth = 1;
    g.beginPath(); g.arc(x, y, 10, 0, 2 * Math.PI);
    g.moveTo(x - 16, y); g.lineTo(x + 16, y); g.moveTo(x, y - 16); g.lineTo(x, y + 16);
    g.stroke();
  }
}

/**
 * Wires the 2D | 3D toggle in the map's tool row (index.html #map-dim) to a 3D view of the 2D map's system. The 2D map keeps its
 * state while 3D shows, and is hidden; the 3D loop runs only while 3D shows.
 */
export function install({ map, galaxy }) {
  const toggle = document.getElementById('map-dim');
  if (!toggle) return null;
  const view = new SystemMap3D(map, galaxy);
  const buttons = [...toggle.querySelectorAll('button[data-dim]')];
  const note = document.createElement('span');
  note.className = 'm3d-badge';
  note.setAttribute('role', 'status');
  note.hidden = true;
  toggle.after(note);

  const mark = dim => { for (const b of buttons) b.setAttribute('aria-pressed', String(b.dataset.dim === dim)); };
  const to2d = () => {
    view.stop();
    map.canvas.hidden = false;
    mark('2d');
    map.resize();
  };
  const fail = message => {
    to2d();
    note.textContent = message;
    note.hidden = false;
    const three = buttons.find(b => b.dataset.dim === '3d');
    if (three) { three.disabled = true; three.title = message; }
  };
  view.onFail = fail;
  view.onRestore = () => {
    note.hidden = true;
    for (const b of buttons) { b.disabled = false; b.title = ''; }
    view.gl = null;
  };
  const to3d = () => {
    if (!view.start()) { fail(view.failed); return; }
    map.canvas.hidden = true;
    mark('3d');
  };
  for (const b of buttons) b.addEventListener('click', () => (b.dataset.dim === '3d' ? to3d() : to2d()));
  mark('2d');

  // The tool row's zoom and whole-system buttons work the view that shows.
  document.getElementById('fit')?.addEventListener('click', () => { if (view.active) view.fit(); });
  document.getElementById('zoom-in')?.addEventListener('click', () => { if (view.active) view.zoom(1.6); });
  document.getElementById('zoom-out')?.addEventListener('click', () => { if (view.active) view.zoom(1 / 1.6); });
  return view;
}
