// A 3D globe of one body, for the Colonies tab and the inspector: a WebGL2 ray-traced sphere whose surface is generated from the
// body's own figures (type, temperature, air, water, gravity, radius, and a seed from its id and name), lit by its star with a
// soft day/night line, an atmosphere rim, clouds, rings, and city lights on the night side of a colonised world. A 2D canvas over
// it draws the colony and survey pins. Without WebGL2 the same canvas draws a flat shaded disc instead.
//
// The panels are rebuilt whenever the game state changes, so each place that shows a globe keeps one element (a "slot") that is
// moved into the rebuilt panel; the WebGL context lives as long as that element stays on the page and the body stays the same.

import { h } from '../dom.js';
import { distance, num, short } from '../format.js';

const TAN = Math.tan(24 * Math.PI / 180);                     // half the vertical field of view
const MIN_DIST = 1.6, MAX_DIST = 7, HOME = { yaw: -0.5, pitch: 0.28, dist: 3.1 };
const SPIN = 0.18;                                            // radians a second when turning by itself
const SUN = norm([0.85, 0.3, 0.55]);                          // where the star is, in the globe's world
const CLASS = { terrestrial: 0, desert: 1, ice: 2, giant: 3, rocky: 4 };
const LABEL = { terrestrial: 'Terrestrial', desert: 'Arid', ice: 'Frozen', giant: 'Gas giant', rocky: 'Airless rock' };

// ---- Shaders ----

const VS = `#version 300 es
void main() {
  vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
  gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
}`;

const FS = `#version 300 es
precision highp float;
uniform vec2 uResolution;
uniform mat3 uViewToBody;
uniform vec3 uLight;
uniform float uDist;
uniform float uTan;
uniform int uClass;
uniform float uSeed;
uniform float uOcean;
uniform float uIceLine;
uniform float uCloud;
uniform float uAtmos;
uniform vec3 uAtmosColour;
uniform float uCity;
uniform float uTime;
uniform float uRings;
uniform float uBands;
uniform float uRelief;
uniform vec3 uColA;
uniform vec3 uColB;
out vec4 outColour;

float hash(vec3 p) { p = fract(p * 0.3183099 + vec3(0.1, 0.2, 0.3)); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }
float noise(vec3 x) {
  vec3 i = floor(x), f = fract(x);
  f = f * f * (3.0 - 2.0 * f);
  return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
             mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}
float fbm(vec3 p) {
  float a = 0.5, s = 0.0;
  for (int i = 0; i < 5; i++) { s += a * noise(p); p = p * 2.03 + vec3(1.7, 9.2, 3.1); a *= 0.5; }
  return s;
}
// Bowls darker, rims brighter, for craters scattered one to a cell.
float craters(vec3 p) {
  vec3 i = floor(p), f = fract(p);
  float r = 0.0;
  for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) {
    vec3 g = vec3(x, y, z);
    vec3 c = vec3(hash(i + g), hash(i + g + 11.0), hash(i + g + 23.0));
    float d = length(g + c - f) / (0.2 + 0.3 * hash(i + g + 37.0));
    if (d < 1.0) r += d < 0.8 ? -0.45 * (1.0 - d * d / 0.64) : 0.5 * (1.0 - abs(d - 0.9) / 0.1);
  }
  return r;
}

vec3 surface(vec3 q, out float spec, out float land) {
  vec3 s = q + vec3(uSeed, uSeed * 1.31, uSeed * 0.77);
  float lat = abs(q.y);
  spec = 0.0; land = 1.0;
  vec3 col;
  if (uClass == 0) {
    // Continents and oceans; the sea level follows how much of the surface is water.
    float e = fbm(s * 2.1) + 0.12 * fbm(s * 9.0);
    float sea = mix(0.28, 0.7, uOcean);
    if (e < sea) {
      land = 0.0; spec = 1.0;
      col = mix(vec3(0.09, 0.3, 0.5), vec3(0.02, 0.07, 0.22), clamp((sea - e) * 5.0, 0.0, 1.0));
    } else {
      float up = clamp((e - sea) * 3.5, 0.0, 1.0);
      col = mix(uColA, uColB, smoothstep(0.1, 0.6, up + 0.3 * (fbm(s * 5.0) - 0.5)));
      col = mix(col, vec3(0.5, 0.46, 0.42), smoothstep(0.6, 1.0, up));
    }
  } else if (uClass == 1) {
    // Ochre bands, wind-combed dunes and dark rock outcrops.
    float band = fbm(vec3(q.y * 5.0, s.x * 0.6, s.z * 0.6));
    float dunes = 0.5 + 0.5 * sin(dot(q, vec3(41.0, 9.0, 27.0)) + fbm(s * 3.0) * 14.0);
    col = mix(uColA, uColB, band) * (0.86 + 0.14 * dunes);
    col = mix(col, vec3(0.32, 0.22, 0.16), 0.7 * smoothstep(0.6, 0.72, fbm(s * 4.5)));
  } else if (uClass == 2) {
    // Fractured ice: bright plates split by darker blue cracks.
    float plates = fbm(s * 3.0);
    float crack = 1.0 - smoothstep(0.0, 0.03, abs(fbm(s * 4.0) - 0.5));
    crack = max(crack, 1.0 - smoothstep(0.0, 0.02, abs(fbm(s * 11.0 + 4.0) - 0.5)));
    col = mix(uColB, uColA, plates * 0.7);
    col = mix(col, vec3(0.3, 0.45, 0.62), crack * 0.75);
    spec = 0.45 * (1.0 - crack);
  } else if (uClass == 3) {
    // Banded, turbulent cloud tops, with one large storm.
    float turb = fbm(s * vec3(2.0, 7.0, 2.0) + vec3(uTime * 0.01, 0.0, 0.0));
    float b = sin(q.y * uBands + turb * 4.5 + uSeed);
    col = mix(uColA, uColB, 0.5 + 0.5 * b) * (0.88 + 0.24 * fbm(vec3(q.y * 28.0, s.x * 2.0, s.z * 2.0)));
    vec3 eye = normalize(vec3(cos(uSeed * 7.0), -0.33, sin(uSeed * 7.0)));
    col = mix(col, uColA * vec3(1.25, 0.85, 0.75), 0.8 * (1.0 - smoothstep(0.07, 0.17, length(q - eye) + 0.06 * turb)));
    land = 0.0;
  } else {
    // Airless basalt: maria and two sizes of crater.
    float c = craters(s * 4.0) + 0.6 * craters(s * 10.0 + 5.0);
    col = mix(uColA, uColB, fbm(s * 3.0)) * (1.0 + uRelief * c);
    col *= mix(1.0, 0.72, smoothstep(0.55, 0.7, fbm(s * 1.5)));
  }
  if (uClass != 3) {
    float ice = smoothstep(uIceLine - 0.03, uIceLine + 0.03, lat + 0.09 * (fbm(s * 6.0) - 0.5));
    col = mix(col, vec3(0.92, 0.95, 1.0), ice);
    spec = mix(spec, 0.3, ice);
  }
  return col;
}

void main() {
  vec2 uv = (gl_FragCoord.xy * 2.0 - uResolution) / uResolution.y;
  vec3 ro = vec3(0.0, 0.0, uDist), rd = normalize(vec3(uv * uTan, -1.0));
  float b = dot(ro, rd), disc = b * b - (dot(ro, ro) - 1.0);
  float tSphere = disc > 0.0 ? -b - sqrt(disc) : 1e9;
  vec3 colour = vec3(0.0);
  float alpha = 0.0;
  if (tSphere < 1e8) {
    vec3 n = normalize(ro + rd * tSphere);
    vec3 q = uViewToBody * n;
    float spec, land;
    vec3 albedo = surface(q, spec, land);
    float ndl = dot(n, uLight);
    float day = smoothstep(-0.06, 0.2, ndl);                            // the terminator, softened
    vec3 lit = albedo * (0.025 + 1.05 * max(ndl, 0.0) * day);
    vec3 halfway = normalize(uLight - rd);
    lit += vec3(1.0, 0.95, 0.85) * spec * day * (0.9 * pow(max(dot(n, halfway), 0.0), 70.0) + 0.06 * pow(max(dot(n, halfway), 0.0), 6.0));
    if (uCloud > 0.0) {
      float cl = uCloud * smoothstep(0.42, 0.75, fbm(q * 3.3 + vec3(uTime * 0.015, uSeed, -uSeed)));
      lit = mix(lit, vec3(0.97) * (0.02 + max(ndl, 0.0) * day), cl);
      land *= 1.0 - 0.7 * cl;
    }
    if (uCity > 0.0) {
      float towns = smoothstep(0.6, 0.82, noise(q * 46.0 + uSeed)) * smoothstep(0.38, 0.62, fbm(q * 4.0 + uSeed + 3.0));
      lit += vec3(1.0, 0.72, 0.38) * towns * land * uCity * (1.0 - day) * 0.95;
    }
    float fresnel = pow(1.0 - max(dot(n, -rd), 0.0), 3.0);
    lit += uAtmosColour * fresnel * uAtmos * (0.12 + smoothstep(-0.3, 0.45, ndl));
    colour = lit; alpha = 1.0;
  } else if (uAtmos > 0.0) {
    vec3 nearest = ro + rd * (-b);
    float glow = exp(-(length(nearest) - 1.0) * 16.0) * uAtmos * (0.08 + smoothstep(-0.4, 0.6, dot(normalize(nearest), uLight)));
    colour = uAtmosColour * glow; alpha = clamp(glow, 0.0, 1.0);
  }
  if (uRings > 0.0) {
    vec3 pole = transpose(uViewToBody) * vec3(0.0, 1.0, 0.0);
    float dn = dot(rd, pole);
    if (abs(dn) > 1e-4) {
      float t = -dot(ro, pole) / dn;
      vec3 p = ro + rd * t;
      float r = length(p);
      if (t > 0.0 && t < tSphere && r > 1.35 && r < 2.3) {
        float k = (r - 1.35) / 0.95;
        float a = uRings * (0.35 + 0.65 * noise(vec3(k * 38.0, uSeed, 0.0))) * smoothstep(0.0, 0.06, k) * (1.0 - smoothstep(0.86, 1.0, k)) * 0.8;
        float pb = dot(p, uLight), shadow = pb < 0.0 && pb * pb - (dot(p, p) - 1.0) > 0.0 ? 0.2 : 1.0;
        vec3 rc = mix(uColB, vec3(0.86, 0.8, 0.7), 0.5) * (0.25 + 0.75 * abs(dot(pole, uLight))) * shadow;
        colour = rc * a + colour * (1.0 - a);
        alpha = a + alpha * (1.0 - a);
      }
    }
  }
  outColour = vec4(colour, max(alpha, max(colour.r, max(colour.g, colour.b))));
}`;

// ---- Small 3×3 matrices, column-major as WebGL takes them ----

function norm(v) { const l = Math.hypot(...v) || 1; return v.map(x => x / l); }
function mul(a, b) {
  const m = new Array(9);
  for (let c = 0; c < 3; c++) for (let r = 0; r < 3; r++) m[c * 3 + r] = a[r] * b[c * 3] + a[3 + r] * b[c * 3 + 1] + a[6 + r] * b[c * 3 + 2];
  return m;
}
function apply(m, v) { return [0, 1, 2].map(r => m[r] * v[0] + m[3 + r] * v[1] + m[6 + r] * v[2]); }
function transpose(m) { return [m[0], m[3], m[6], m[1], m[4], m[7], m[2], m[5], m[8]]; }
function rotX(a) { const c = Math.cos(a), s = Math.sin(a); return [1, 0, 0, 0, c, s, 0, -s, c]; }
function rotY(a) { const c = Math.cos(a), s = Math.sin(a); return [c, 0, -s, 0, 1, 0, s, 0, c]; }
function rotZ(a) { const c = Math.cos(a), s = Math.sin(a); return [c, s, 0, -s, c, 0, 0, 0, 1]; }

/** A number from 0 to 1 that is always the same for the same text. */
function hash(text) {
  let x = 2166136261;
  for (const ch of String(text)) x = Math.imul(x ^ ch.charCodeAt(0), 16777619);
  return (x >>> 0) / 4294967296;
}

// ---- What the body looks like ----

/** Turns a body's views into the globe's look: its class, colours, water, ice, air, rings, cities and pins. */
export function planetLook(body, colonies = []) {
  const v = body.views, bv = v.BodyView ?? {}, air = v.AtmosphereView;
  const type = String(bv.BodyType ?? body.kind ?? '');
  const temp = num(bv.SurfaceTemperatureC ?? air?.SurfaceTemperatureC);
  const pressure = num(air?.PressureAtm) || 0;
  const water = air?.Hydrosphere ? Math.min(100, num(air.HydrosphereExtentPercent)) / 100 : 0;
  const gravity = num(bv.GravityMetresPerSec2) / 9.80665;
  const radius = num(v.MassVolumeView?.RadiusMetres);
  const seed = hash(`${body.id}:${body.name}`);
  const gases = [...(air?.Composition ?? [])].sort((a, b) => num(b.Percent) - num(a.Percent));
  const main = String(gases[0]?.Name ?? '').toLowerCase();

  let kind;
  if (/gas|giant/i.test(type)) kind = 'giant';
  else if (/comet/i.test(type) || (temp < -60 && (water > 0 || temp < -150))) kind = 'ice';
  else if (pressure < 0.01 && water === 0) kind = 'rocky';
  else if (water > 0.05 && temp > -40 && temp < 90) kind = 'terrestrial';
  else if (temp < -60) kind = 'ice';
  else kind = 'desert';

  const icy = /ice/i.test(type);
  const palette = {
    terrestrial: temp > 35 ? [[0.55, 0.46, 0.28], [0.72, 0.6, 0.4]] : [[0.2, 0.38, 0.16], [0.48, 0.43, 0.28]],
    desert: temp > 300 ? [[0.62, 0.42, 0.22], [0.86, 0.68, 0.42]] : [[0.66, 0.4, 0.22], [0.84, 0.62, 0.38]],
    ice: [[0.78, 0.86, 0.94], [0.95, 0.97, 1]],
    giant: icy ? [[0.38, 0.66, 0.8], [0.62, 0.86, 0.92]] : [[0.7 + seed * 0.15, 0.55, 0.4], [0.93, 0.85, 0.72]],
    rocky: (() => { const g = 0.36 + seed * 0.18; return [[g * 0.85, g * 0.82, g * 0.8], [g + 0.14, g + 0.11, g + 0.08]]; })(),
  }[kind];

  let atmosColour = [0.45, 0.7, 1];
  if (kind === 'giant') atmosColour = icy ? [0.55, 0.85, 1] : [1, 0.88, 0.7];
  else if (/carbon dioxide|co2|sulfur|sulphur/.test(main)) atmosColour = [1, 0.78, 0.55];
  else if (/methane/.test(main)) atmosColour = [0.95, 0.65, 0.35];
  else if (/hydrogen|helium/.test(main)) atmosColour = [1, 0.88, 0.7];
  const atmos = kind === 'giant' ? 0.75 : pressure > 0.005 ? Math.min(1, 0.3 + 0.25 * Math.log10(1 + pressure * 10)) : 0;

  const rings = v.BodySurfaceView?.Rings ? 1 : kind === 'giant' && seed > 0.55 ? 0.7 : 0;
  const people = colonies.reduce((n, c) => n + num(c.views.ColonyView?.Population), 0);
  const geo = v.GeoSurveyView;
  const pins = colonies.map(c => ({ id: c.id, name: c.name, text: `${c.name} · ${short(num(c.views.ColonyView?.Population))}`, kind: 'colony' }));
  if (geo && !pins.length) {
    const state = geo.IsSurveyComplete ? 'surveyed' : geo.HasSurveyStarted ? `survey ${Math.round(num(geo.PercentComplete))}%` : 'unsurveyed';
    pins.push({ id: `geo${body.id}`, name: body.name, text: `Geo: ${state}`, kind: geo.IsSurveyComplete ? 'survey' : 'unsurveyed' });
  }

  return {
    bodyId: body.id, kind, label: /dwarf/i.test(type) && kind === 'giant' ? 'Gas dwarf' : icy && kind === 'giant' ? 'Ice giant' : LABEL[kind],
    cls: CLASS[kind], seed, colA: palette[0], colB: palette[1],
    ocean: kind === 'terrestrial' ? water : 0,
    iceLine: kind === 'giant' ? 2 : Math.max(0.25, Math.min(1.05, 1 - (30 - temp) / 90)),
    cloud: (kind === 'terrestrial' || kind === 'desert') && pressure > 0.05 ? (pressure > 20 ? 0.95 : Math.min(0.75, 0.25 + pressure * 0.3)) : 0,
    atmos, atmosColour, rings,
    city: people > 0 ? Math.max(0.25, Math.min(1, Math.log10(people) / 10)) : 0,
    bands: kind === 'giant' ? (icy ? 9 : 16) + seed * 10 : 0,
    relief: Math.max(0.2, Math.min(0.45, 0.45 - gravity * 0.15)),
    tilt: num(bv.AxialTiltDegrees) * Math.PI / 180,
    pins,
    badges: [
      radius > 0 && `R ${distance(radius)}`,
      bv.GravityMetresPerSec2 != null && `${gravity.toFixed(2)} g`,
      `${Math.round(temp)} °C`,
      pressure > 0 && `${short(pressure)} atm`,
      water > 0 && `${Math.round(water * 100)}% water`,
      people > 0 && `${short(people)} people`,
    ].filter(Boolean),
  };
}

// ---- The globe ----

export class PlanetGlobe {
  constructor(stage, bodyId) {
    this.stage = stage;
    this.bodyId = bodyId;
    this.view = { ...HOME };
    this.spin = 0;
    this.auto = true;
    this.disposed = false;
    this.dirty = true;
    this.look = null;
    this.mode = null;
    this.last = performance.now();
    this.resizer = new ResizeObserver(() => { this.dirty = true; });
    this.resizer.observe(stage);
    this.frame = requestAnimationFrame(t => this.tick(t));
  }

  update(look) { this.look = look; this.dirty = true; }

  reset() { this.view = { ...HOME }; this.dirty = true; }

  /** Makes the canvases and the WebGL2 program, or the 2D fallback when WebGL2 is not there. */
  init() {
    this.canvas = h('canvas', { class: 'pg3d-gl', 'aria-hidden': 'true' });
    this.overlay = h('canvas', { class: 'pg3d-pins', role: 'img', 'aria-label': 'The body as a globe; drag to turn it, scroll to zoom' });
    this.stage.append(this.canvas, this.overlay);
    this.ctx = this.overlay.getContext('2d');
    const gl = this.canvas.getContext('webgl2', { antialias: true, premultipliedAlpha: true });
    this.gl = gl && this.program(gl) ? gl : null;
    if (!this.gl) this.canvas.remove();
    this.mode = this.gl ? 'webgl2' : '2d';

    const o = this.overlay;
    let drag = null;
    o.addEventListener('pointerdown', e => { drag = { x: e.clientX, y: e.clientY }; o.setPointerCapture(e.pointerId); });
    o.addEventListener('pointermove', e => {
      if (!drag) return;
      this.view.yaw += (e.clientX - drag.x) * 0.01;
      this.view.pitch = Math.max(-1.45, Math.min(1.45, this.view.pitch + (e.clientY - drag.y) * 0.01));
      drag = { x: e.clientX, y: e.clientY };
      this.dirty = true;
    });
    for (const type of ['pointerup', 'pointercancel']) o.addEventListener(type, () => { drag = null; });
    o.addEventListener('wheel', e => {
      e.preventDefault();
      this.view.dist = Math.max(MIN_DIST, Math.min(MAX_DIST, this.view.dist * Math.exp(e.deltaY * 0.001)));
      this.dirty = true;
    }, { passive: false });
    o.addEventListener('dblclick', () => this.reset());
    this.dirty = true;
  }

  program(gl) {
    const shader = (type, source) => {
      const s = gl.createShader(type);
      gl.shaderSource(s, source);
      gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) { console.warn('Globe shader:', gl.getShaderInfoLog(s)); gl.deleteShader(s); return null; }
      return s;
    };
    const vs = shader(gl.VERTEX_SHADER, VS), fs = shader(gl.FRAGMENT_SHADER, FS);
    if (!vs || !fs) return false;
    const p = gl.createProgram();
    gl.attachShader(p, vs);
    gl.attachShader(p, fs);
    gl.linkProgram(p);
    gl.deleteShader(vs);
    gl.deleteShader(fs);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) { console.warn('Globe program:', gl.getProgramInfoLog(p)); gl.deleteProgram(p); return false; }
    this.prog = p;
    this.vao = gl.createVertexArray();
    this.u = {};
    for (const name of ['uResolution', 'uViewToBody', 'uLight', 'uDist', 'uTan', 'uClass', 'uSeed', 'uOcean', 'uIceLine', 'uCloud', 'uAtmos',
      'uAtmosColour', 'uCity', 'uTime', 'uRings', 'uBands', 'uRelief', 'uColA', 'uColB'])
      this.u[name] = gl.getUniformLocation(p, name);
    return true;
  }

  /** Lets go of the canvases and the WebGL context, keeping the view, so the globe can start again where it was. */
  release() {
    const gl = this.gl;
    if (gl) {
      gl.deleteProgram(this.prog);
      gl.deleteVertexArray(this.vao);
      gl.getExtension('WEBGL_lose_context')?.loseContext();
    }
    this.canvas?.remove();
    this.overlay?.remove();
    this.gl = this.ctx = this.canvas = this.overlay = this.prog = this.vao = null;
    this.mode = null;
  }

  dispose() {
    if (this.disposed) return;
    this.disposed = true;
    cancelAnimationFrame(this.frame);
    clearTimeout(this.sleep);
    this.resizer.disconnect();
    this.release();
  }

  tick(now) {
    if (this.disposed) return;
    if (!this.stage.isConnected) { this.dispose(); return; }
    // Hidden (another tab, or a collapsed panel): free the GPU and look again shortly.
    if (!this.stage.offsetParent || !this.stage.clientWidth) {
      if (this.mode) this.release();
      this.sleep = setTimeout(() => { this.frame = requestAnimationFrame(t => this.tick(t)); }, 500);
      return;
    }
    if (!this.mode) this.init();
    const dt = Math.min(0.1, (now - this.last) / 1000);
    this.last = now;
    if (this.auto) { this.spin += dt * SPIN; this.dirty = true; }
    if (this.dirty && this.look) { this.dirty = false; this.draw(now / 1000); }
    this.frame = requestAnimationFrame(t => this.tick(t));
  }

  draw(time) {
    const dpr = Math.min(2, devicePixelRatio || 1);
    const W = Math.max(1, Math.round(this.stage.clientWidth * dpr)), H = Math.max(1, Math.round(this.stage.clientHeight * dpr));
    for (const c of [this.canvas, this.overlay]) if (c && (c.width !== W || c.height !== H)) { c.width = W; c.height = H; }
    const look = this.look, { yaw, pitch, dist } = this.view;
    const worldToView = mul(rotX(pitch), rotY(yaw));
    const bodyToView = mul(worldToView, mul(rotZ(look.tilt), rotY(this.spin)));
    const light = apply(worldToView, SUN);
    if (this.gl) this.drawGl(W, H, look, transpose(bodyToView), light, dist, time);
    const g = this.ctx;
    g.setTransform(1, 0, 0, 1, 0, 0);
    g.clearRect(0, 0, W, H);
    if (!this.gl) this.drawFlat(g, W, H, look, light, dist);
    this.drawPins(g, W, H, look, bodyToView, dist, dpr);
  }

  drawGl(W, H, look, viewToBody, light, dist, time) {
    const gl = this.gl, u = this.u;
    gl.viewport(0, 0, W, H);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT);
    gl.useProgram(this.prog);
    gl.bindVertexArray(this.vao);
    gl.uniform2f(u.uResolution, W, H);
    gl.uniformMatrix3fv(u.uViewToBody, false, viewToBody);
    gl.uniform3fv(u.uLight, light);
    gl.uniform1f(u.uDist, dist);
    gl.uniform1f(u.uTan, TAN);
    gl.uniform1i(u.uClass, look.cls);
    gl.uniform1f(u.uSeed, look.seed * 97);
    gl.uniform1f(u.uOcean, look.ocean);
    gl.uniform1f(u.uIceLine, look.iceLine);
    gl.uniform1f(u.uCloud, look.cloud);
    gl.uniform1f(u.uAtmos, look.atmos);
    gl.uniform3fv(u.uAtmosColour, look.atmosColour);
    gl.uniform1f(u.uCity, look.city);
    gl.uniform1f(u.uTime, time);
    gl.uniform1f(u.uRings, look.rings);
    gl.uniform1f(u.uBands, look.bands);
    gl.uniform1f(u.uRelief, look.relief);
    gl.uniform3fv(u.uColA, look.colA);
    gl.uniform3fv(u.uColB, look.colB);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
  }

  /** The Canvas2D fallback: a shaded disc with bands for a giant, a night side and an atmosphere rim. */
  drawFlat(g, W, H, look, light, dist) {
    const r = (H / 2) / (Math.sqrt(dist * dist - 1) * TAN), cx = W / 2, cy = H / 2;
    const rgb = (c, a = 1) => `rgba(${c.map(x => Math.round(Math.min(1, x) * 255)).join(',')},${a})`;
    const lx = cx + light[0] * r * 0.5, ly = cy - light[1] * r * 0.5;
    g.save();
    g.beginPath();
    g.arc(cx, cy, r, 0, Math.PI * 2);
    g.clip();
    const fill = g.createRadialGradient(lx, ly, r * 0.1, cx, cy, r);
    fill.addColorStop(0, rgb(look.kind === 'terrestrial' && look.ocean > 0.5 ? [0.15, 0.35, 0.6] : look.colB));
    fill.addColorStop(1, rgb(look.colA));
    g.fillStyle = fill;
    g.fillRect(cx - r, cy - r, r * 2, r * 2);
    if (look.bands) {
      g.fillStyle = rgb(look.colA, 0.35);
      for (let i = 0; i < 9; i++) g.fillRect(cx - r, cy - r + (i * 2 + look.seed) * r / 9, r * 2, r / 12);
    }
    const night = g.createLinearGradient(cx + light[0] * r, cy - light[1] * r, cx - light[0] * r, cy + light[1] * r);
    night.addColorStop(0.45, 'rgba(0,0,0,0)');
    night.addColorStop(0.62, 'rgba(0,0,0,0.88)');
    g.fillStyle = night;
    g.fillRect(cx - r, cy - r, r * 2, r * 2);
    g.restore();
    if (look.atmos > 0) {
      g.strokeStyle = rgb(look.atmosColour, 0.5 * look.atmos);
      g.lineWidth = Math.max(2, r * 0.05);
      g.beginPath();
      g.arc(cx, cy, r + g.lineWidth / 2, 0, Math.PI * 2);
      g.stroke();
    }
  }

  /** Colony and survey pins, where they sit on the surface; a pin on the far side is not drawn. */
  drawPins(g, W, H, look, bodyToView, dist, dpr) {
    g.font = `${11 * dpr}px system-ui, sans-serif`;
    g.textBaseline = 'middle';
    for (const pin of look.pins) {
      const lat = (hash(`lat${pin.id}`) - 0.5) * 1.6, lon = hash(`lon${pin.id}`) * Math.PI * 2;
      const n = apply(bodyToView, [Math.cos(lat) * Math.cos(lon), Math.sin(lat), Math.cos(lat) * Math.sin(lon)]);
      if (n[2] <= 1 / dist + 0.02) continue;                    // behind the limb, as seen from the camera
      const depth = dist - n[2];
      const x = W / 2 + (n[0] / depth / TAN) * H / 2, y = H / 2 - (n[1] / depth / TAN) * H / 2;
      const colour = pin.kind === 'colony' ? '#7ee787' : pin.kind === 'survey' ? '#5fd7ff' : '#ffb454';
      g.fillStyle = colour;
      g.strokeStyle = 'rgba(0,0,0,0.8)';
      g.lineWidth = 1.5 * dpr;
      g.beginPath();
      g.arc(x, y, 3.5 * dpr, 0, Math.PI * 2);
      g.fill();
      g.stroke();
      const w = g.measureText(pin.text).width, px = x + 7 * dpr, ph = 15 * dpr;
      g.fillStyle = 'rgba(8,12,18,0.78)';
      g.fillRect(px - 3 * dpr, y - ph / 2, w + 6 * dpr, ph);
      g.fillStyle = colour;
      g.fillText(pin.text, px, y);
    }
  }
}

// ---- The widget ----

const slots = new Map();

/** The "3D Globe" toggle and, when on, the globe of `body` with its controls and figures. The same element comes back for the
 *  same slot, so the globe keeps turning while the panel around it is rebuilt. Null for anything that is not a body. */
export function globeWidget(slot, system, body) {
  if (!body?.views?.BodyView) return null;
  let s = slots.get(slot);
  if (!s) slots.set(slot, s = { root: h('section', { class: 'pg3d' }), on: false, auto: true, globe: null, stage: null });
  const colonies = [...(system?.entities?.values() ?? [])].filter(e => e.views.ColonyView?.PlanetEntityId === body.id);
  const look = planetLook(body, colonies);
  const again = () => globeWidget(slot, system, body);
  const toggle = h('button', {
    class: 'pg3d-toggle', 'data-key': `pg3d-${slot}`, 'aria-pressed': String(s.on), title: 'Show the body as a turning globe',
    onclick: () => { s.on = !s.on; again(); },
  }, '3D Globe');
  const head = h('div', { class: 'pg3d-head' }, toggle, h('span', { class: 'pg3d-kind' }, look.label));

  if (!s.on) {
    s.globe?.dispose();
    s.globe = s.stage = null;
    s.root.replaceChildren(head);
    return s.root;
  }
  if (s.globe && (s.globe.disposed || s.globe.bodyId !== body.id)) { s.globe.dispose(); s.globe = null; }
  if (!s.globe) {
    s.stage = h('div', { class: 'pg3d-stage' });
    s.globe = new PlanetGlobe(s.stage, body.id);
    s.globe.auto = s.auto;
  }
  s.globe.update(look);
  const globe = s.globe;
  const spin = h('button', { class: 'pg3d-btn', 'data-key': `pg3d-${slot}-spin`, 'aria-pressed': String(s.auto), title: 'Turn by itself' }, 'Auto-rotate');
  spin.addEventListener('click', () => { s.auto = globe.auto = !s.auto; spin.setAttribute('aria-pressed', String(s.auto)); });
  const controls = h('div', { class: 'pg3d-controls' }, spin,
    h('button', { class: 'pg3d-btn', 'data-key': `pg3d-${slot}-reset`, onclick: () => globe.reset() }, 'Reset view'),
    h('span', { class: 'pg3d-hint' }, 'Drag to turn · scroll to zoom'));
  const badges = h('div', { class: 'pg3d-badges' }, look.badges.map(text => h('span', { class: 'pg3d-badge' }, text)));
  s.root.replaceChildren(head, s.stage, controls, badges);
  return s.root;
}
