// The 3D views of the designers: a mesh maker, a WebGL2 renderer with an orbit camera, and the panel round them.
// Plain WebGL2, with no library. Lengths are metres; X is ahead, Y to the left and Z up, as in the damage engine.
//
//   Mesh       shaded solids: boxes, wedges, round bodies, cones, spheres, bells, rings, prisms, dishes, wings from quads
//   Renderer   draws one mesh with a grid floor; outside, cut open or as wires; finds what is under the pointer
//   Viewer3d   the panel: its buttons, the canvas, the legend, asking the server, and the 2D picture instead when there is no WebGL2

import { h } from '../dom.js';

// ---- Vectors ----

export const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
export const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
export const mul = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
export const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
export const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
export const norm = a => mul(a, 1 / (Math.hypot(a[0], a[1], a[2]) || 1));
export const mix = (a, b, t) => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, a[2] + (b[2] - a[2]) * t];
/** Several vectors, each with its length: sum([a, 2], [b, -1]). */
export const sum = (...terms) => terms.reduce((s, [v, k]) => [s[0] + v[0] * k, s[1] + v[1] * k, s[2] + v[2] * k], [0, 0, 0]);
export const clamp = (x, low, high) => Math.min(high, Math.max(low, x));

const TURN = 2 * Math.PI;

// ---- Meshes ----

/**
 * Triangles with their normals, colours and the item each belongs to. An item is what the pointer finds: { name, detail, shell }. A
 * shell is cut open by the cutaway; everything else is left whole.
 */
export class Mesh {
  constructor() {
    this.positions = []; this.normals = []; this.colours = []; this.owners = [];
    this.items = [];
    this.palette = {};      // names of colours, so that a figure can be made in the colours of what it is for
    this.move = [0, 0, 0];  // where the next solids go...
    this.turn = null;       // ...after this turn of every point
  }

  /** What the next solids belong to. */
  item(item) { this.items.push(item); return this; }

  colour(c) { return typeof c === 'string' ? this.palette[c] : c; }

  /** One triangle. Its corners are put counter-clockwise as seen from where its normals point. */
  tri(a, b, c, colour, na, nb, nc) {
    let face = cross(sub(b, a), sub(c, a));
    if (dot(face, face) < 1e-16) return;
    if (na && dot(face, sum([na, 1], [nb, 1], [nc, 1])) < 0) { [b, c, nb, nc] = [c, b, nc, nb]; face = mul(face, -1); }
    if (!na) na = nb = nc = norm(face);
    const paint = this.colour(colour);
    for (const [p, n] of [[a, na], [b, nb], [c, nc]]) {
      const at = this.turn ? this.turn(p) : p, way = this.turn ? this.turn(n) : n;
      this.positions.push(at[0] + this.move[0], at[1] + this.move[1], at[2] + this.move[2]);
      this.normals.push(way[0], way[1], way[2]);
      this.colours.push(paint[0], paint[1], paint[2], paint[3] ?? 0);
    }
    this.owners.push(this.items.length - 1);
  }

  /** Four corners in turn, counter-clockwise from outside. */
  quad(a, b, c, d, colour) { this.tri(a, b, c, colour); this.tri(a, c, d, colour); return this; }

  /** Four corners in turn, whichever way round, seen from where `out` points. */
  facing(a, b, c, d, out, colour) {
    return dot(cross(sub(b, a), sub(c, a)), out) >= 0 ? this.quad(a, b, c, d, colour) : this.quad(d, c, b, a, colour);
  }

  /** A box, or a wedge or a hull with sloped sides: its top may be shorter at the front and the back, and narrower. */
  box(min, max, colour, { front = 0, back = 0, sides = 0, top = colour } = {}) {
    const at = (ahead, left, up) => [ahead ? max[0] - (up ? front : 0) : min[0] + (up ? back : 0), left ? max[1] - (up ? sides : 0) : min[1] + (up ? sides : 0), up ? max[2] : min[2]];
    this.quad(at(0, 0, 1), at(1, 0, 1), at(1, 1, 1), at(0, 1, 1), top);
    this.quad(at(1, 0, 0), at(1, 1, 0), at(1, 1, 1), at(1, 0, 1), colour);
    this.quad(at(0, 1, 0), at(0, 0, 0), at(0, 0, 1), at(0, 1, 1), colour);
    this.quad(at(0, 0, 0), at(1, 0, 0), at(1, 0, 1), at(0, 0, 1), colour);
    this.quad(at(1, 1, 0), at(0, 1, 0), at(0, 1, 1), at(1, 1, 1), colour);
    return this.quad(at(0, 1, 0), at(1, 1, 0), at(1, 0, 0), at(0, 0, 0), colour);
  }

  /** A square rod, closed at both ends. */
  bar(from, to, half, colour) {
    const { across, up } = frameOf(sub(to, from));
    return this.limb(from, to, across, half, half, half, half, colour, up);
  }

  /** A box from one point to another that can be thicker at one end: half its width along `across`, half its depth square to both. */
  limb(from, to, across, wide, deep, wideTo, deepTo, colour, over = cross(norm(sub(to, from)), across)) {
    const way = sub(to, from);
    const at = (end, side, up) => sum([end ? to : from, 1], [across, side * (end ? wideTo : wide)], [over, up * (end ? deepTo : deep)]);
    for (const s of [-1, 1]) {
      this.facing(at(0, s, -1), at(1, s, -1), at(1, s, 1), at(0, s, 1), mul(across, s), colour);
      this.facing(at(0, -1, s), at(1, -1, s), at(1, 1, s), at(0, 1, s), mul(over, s), colour);
    }
    this.facing(at(0, -1, -1), at(0, 1, -1), at(0, 1, 1), at(0, -1, 1), mul(way, -1), colour);
    return this.facing(at(1, -1, -1), at(1, 1, -1), at(1, 1, 1), at(1, -1, 1), way, colour);
  }

  /** A round body from one point to another, closed, that may be narrower at one end: a cylinder, a cone, a nose. */
  round(from, to, radius, radiusTo, colour, ends = colour, sides = 16) {
    const way = sub(to, from), { axis, across, up } = frameOf(way);
    return this.lathe(from, axis, across, up, [[0, radius, radius], [Math.hypot(...way), radiusTo, radiusTo]], colour, ends, sides);
  }

  /**
   * A body turned round an axis: at each station [metres along the axis, half its width, half its height]. It is closed at its ends,
   * smooth where its outline bends a little and sharp where it bends much.
   */
  lathe(origin, axis, across, up, stations, colour, ends = colour, sides = 16) {
    // The outline's own normals: out from the axis, and along it.
    const bands = stations.slice(1).map(([x, w, d], i) => {
      const [x0, w0, d0] = stations[i], along = x - x0, out = (w + d - w0 - d0) / 2, long = Math.hypot(along, out) || 1;
      return [along / long, -out / long];
    });
    const soften = (i, j) => {
      const own = bands[i], other = bands[j];
      if (!other || own[0] * other[0] + own[1] * other[1] < 0.8) return own;
      const long = Math.hypot(own[0] + other[0], own[1] + other[1]);
      return [(own[0] + other[0]) / long, (own[1] + other[1]) / long];
    };
    const ring = ([x, w, d], [out, along], k) => {
      const c = Math.cos(k * TURN / sides), s = Math.sin(k * TURN / sides);
      const flat = Math.hypot(c * d, s * w) || 1;
      return [sum([origin, 1], [axis, x], [across, c * w], [up, s * d]), sum([across, out * (w || d ? c * d / flat : c)], [up, out * (w || d ? s * w / flat : s)], [axis, along])];
    };
    bands.forEach((_, i) => {
      const n0 = soften(i, i - 1), n1 = soften(i, i + 1);
      for (let k = 0; k < sides; k++) {
        const [a, na] = ring(stations[i], n0, k), [b, nb] = ring(stations[i], n0, k + 1), [c, nc] = ring(stations[i + 1], n1, k + 1), [d, nd] = ring(stations[i + 1], n1, k);
        this.tri(a, b, c, colour, na, nb, nc);
        this.tri(a, c, d, colour, na, nc, nd);
      }
    });
    for (const [station, way] of [[stations[0], mul(axis, -1)], [stations.at(-1), axis]]) {
      if (station[1] <= 0 && station[2] <= 0) continue;
      const hub = sum([origin, 1], [axis, station[0]]);
      for (let k = 0; k < sides; k++) this.tri(hub, ring(station, [1, 0], k)[0], ring(station, [1, 0], k + 1)[0], ends, way, way, way);
    }
    return this;
  }

  /** A grid of points with their normals, sewn together: at(i, j) for i in 0..across and j in 0..along gives [point, normal]. */
  sheet(across, along, at, colour) {
    for (let i = 0; i < across; i++)
      for (let j = 0; j < along; j++) {
        const [a, na] = at(i, j), [b, nb] = at(i + 1, j), [c, nc] = at(i + 1, j + 1), [d, nd] = at(i, j + 1);
        this.tri(a, b, c, colour, na, nb, nc);
        this.tri(a, c, d, colour, na, nc, nd);
      }
    return this;
  }

  /** A flat outline [across, up, across, up...], counter-clockwise, drawn out along an axis from one distance to another. */
  prism(centre, axis, across, up, outline, from, to, colour) {
    const points = pairs(outline), at = (s, [x, y]) => sum([centre, 1], [axis, s], [across, x], [up, y]);
    points.forEach((p, k) => {
      const q = points[(k + 1) % points.length];
      this.facing(at(from, p), at(from, q), at(to, q), at(to, p), sum([across, q[1] - p[1]], [up, p[0] - q[0]]), colour);
    });
    for (const [a, b, c] of ears(points))
      for (const [s, way] of [[from, mul(axis, -1)], [to, axis]]) this.tri(at(s, points[a]), at(s, points[b]), at(s, points[c]), colour, way, way, way);
    return this;
  }

  /** One of the server's solids (Solid3d): the same shapes as the desktop's SolidMeshes makes of them. */
  solid(s, colour, sides = 16) {
    const { axis, across, up } = frameOf(s.Axis), [length, wide, high] = s.Size, [from, to] = s.Span ?? [0, 1];
    const w = wide / 2, d = high / 2, origin = sum([s.At, 1], [axis, -length / 2]);
    const turned = stations => this.lathe(origin, axis, across, up, stations.map(([t, k]) => [t * length, w * k, d * k]), colour, colour, sides);
    if (s.Dish) return this.dish(origin, axis, across, up, length, w, d, from, to, colour, 24);
    if (s.Bend) return this.bend(s.At, axis, s.Bend, length, w, from, to, colour, sides);
    if (s.Form === 'Torus') return s.Section ? this.band(s.At, axis, across, up, w - Math.max(...pairs(s.Section).map(p => p[0])), s.Section, colour) : this.torus(s.At, axis, across, up, length / 2, w - length / 2, colour);
    if (s.Section) return this.prism(s.At, axis, across, up, s.Section, (from - 0.5) * length, (to - 0.5) * length, colour);
    if (s.Form === 'Sphere') return turned(Array.from({ length: 11 }, (_, k) => { const t = from + (to - from) * k / 10; return [t, Math.sqrt(Math.max(0, 1 - (2 * t - 1) ** 2))]; }));
    if (s.Form === 'Bell') return turned(outline(s.Profile ? pairs(s.Profile) : [[0, 1], [1, 0]], from, to));
    if (s.Form === 'Cylinder' && s.Domed && length > 0) {
      const deep = Math.min(Math.min(w, d) / 2, length / 4) / length;
      const head = Array.from({ length: 7 }, (_, k) => [deep * k / 6, Math.sqrt(Math.max(0, 1 - (1 - k / 6) ** 2))]);
      return turned(outline([...head, ...head.map(([t, k]) => [1 - t, k]).reverse()], from, to));
    }
    if (s.Form === 'Column' && !s.Elliptic) return this.prism(s.At, axis, across, up, [w, d, -w, d, -w, -d, w, -d], (from - 0.5) * length, (to - 0.5) * length, colour);
    return turned([[from, 1], [to, 1]]);
  }

  /** A tube bent along a circle whose middle is `toCircle` away from the middle of the tube. */
  bend(centre, axis, toCircle, length, radius, from, to, colour, sides) {
    const circle = Math.hypot(...toCircle), turn = length / circle, inward = mul(toCircle, 1 / circle), side = cross(inward, axis);
    const rings = Math.max(1, Math.ceil(turn * (to - from) / 0.2));
    const frame = j => {
      const a = (from + (to - from) * j / rings - 0.5) * turn, towards = sum([inward, Math.cos(a)], [axis, -Math.sin(a)]);
      return { at: sum([centre, 1], [toCircle, 1], [towards, -circle]), along: sum([axis, Math.cos(a)], [inward, Math.sin(a)]), towards };
    };
    const at = (k, j) => { const f = frame(j), n = sum([side, Math.cos(k * TURN / sides)], [f.towards, Math.sin(k * TURN / sides)]); return [sum([f.at, 1], [n, radius]), n]; };
    this.sheet(sides, rings, at, colour);
    for (const [j, sign] of [[0, -1], [rings, 1]]) {
      const f = frame(j), way = mul(f.along, sign);
      for (let k = 0; k < sides; k++) this.tri(f.at, at(k, j)[0], at(k + 1, j)[0], colour, way, way, way);
    }
    return this;
  }

  torus(centre, axis, across, up, tube, radius, colour) {
    return this.sheet(48, 12, (i, j) => {
      const out = sum([across, Math.cos(i * TURN / 48)], [up, Math.sin(i * TURN / 48)]), n = sum([out, Math.cos(j * TURN / 12)], [axis, Math.sin(j * TURN / 12)]);
      return [sum([centre, 1], [out, radius], [n, tube]), n];
    }, colour);
  }

  /** A ring of its own section: [out from the ring's middle circle, along the axis...], counter-clockwise. */
  band(centre, axis, across, up, radius, section, colour) {
    const points = pairs(section), out = i => sum([across, Math.cos(i * TURN / 48)], [up, Math.sin(i * TURN / 48)]);
    points.forEach((p, k) => {
      const q = points[(k + 1) % points.length], long = Math.hypot(q[1] - p[1], q[0] - p[0]) || 1;
      this.sheet(48, 1, (i, j) => [sum([centre, 1], [out(i), radius + (j ? q : p)[0]], [axis, (j ? q : p)[1]]), sum([out(i), (q[1] - p[1]) / long], [axis, (p[0] - q[0]) / long])], colour);
    });
    return this;
  }

  /** A parabolic bowl that is open ahead: its back, and the reflector a little in front of it. */
  dish(origin, axis, across, up, length, w, d, from, to, colour, sides) {
    for (const front of [0, 1])
      this.sheet(sides, 6, (k, j) => {
        const s = from + (to - from) * j / 6, r = Math.sqrt(s), out = sum([across, Math.cos(k * TURN / sides)], [up, Math.sin(k * TURN / sides)]);
        // The outline's slope, steep at the vertex and shallow at the rim.
        const n = norm(sum([out, length], [axis, -(w + d) / 4 / Math.max(r, 0.1)]));
        return [sum([origin, 1], [axis, (front ? Math.min(1, s + 0.05) : s) * length], [across, Math.cos(k * TURN / sides) * w * r], [up, Math.sin(k * TURN / sides) * d * r]), front ? mul(n, -1) : n];
      }, colour);
    return this;
  }

  /** The smallest and largest corner of all there is, or null. */
  bounds(only) {
    const low = [Infinity, Infinity, Infinity], high = [-Infinity, -Infinity, -Infinity];
    this.owners.forEach((owner, t) => {
      if (only && !only(this.items[owner])) return;
      for (let i = 9 * t; i < 9 * t + 9; i++) { low[i % 3] = Math.min(low[i % 3], this.positions[i]); high[i % 3] = Math.max(high[i % 3], this.positions[i]); }
    });
    return low[0] <= high[0] ? { low, high } : null;
  }
}

/** A direction with two square to it: across is level, unless the direction itself is straight up or down (ZoneSolids.Frame). */
export function frameOf(way) {
  const axis = norm(way), level = Math.hypot(axis[0], axis[1]);
  const across = level < 1e-6 ? [0, 1, 0] : [-axis[1] / level, axis[0] / level, 0];
  return { axis, across, up: cross(axis, across) };
}

const pairs = flat => Array.from({ length: flat.length / 2 }, (_, i) => [flat[2 * i], flat[2 * i + 1]]);

/** The part of an outline [[station, width]...] between two stations. */
function outline(points, from, to) {
  const at = t => {
    const i = Math.max(1, points.findIndex(p => p[0] >= t)), [t0, k0] = points[i - 1], [t1, k1] = points[i];
    return k0 + (k1 - k0) * clamp((t - t0) / (t1 - t0 || 1), 0, 1);
  };
  return [[from, at(from)], ...points.filter(p => p[0] > from && p[0] < to), [to, at(to)]];
}

/** A simple counter-clockwise outline cut into triangles, as triples of its corners. */
function ears(points) {
  const result = [], left = points.map((_, i) => i);
  const turn = (o, a, b) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
  while (left.length > 3) {
    const at = left.findIndex((b, i) => {
      const a = left.at(i - 1), c = left[(i + 1) % left.length], [A, B, C] = [points[a], points[b], points[c]];
      return turn(A, B, C) > 1e-12 && !left.some(j => j !== a && j !== b && j !== c && turn(A, B, points[j]) >= 0 && turn(B, C, points[j]) >= 0 && turn(C, A, points[j]) >= 0);
    });
    if (at < 0) return result;
    result.push([left.at(at - 1), left[at], left[(at + 1) % left.length]]);
    left.splice(at, 1);
  }
  return [...result, left];
}

// ---- Shaders ----

const SOLID_VS = `#version 300 es
layout(location=0) in vec3 position; layout(location=1) in vec3 normal; layout(location=2) in vec4 colour; layout(location=3) in float owner;
uniform mat4 camera;
out vec3 at; out vec3 way; out vec4 paint; flat out float item;
void main() { at = position; way = normal; paint = colour; item = owner; gl_Position = camera * vec4(position, 1.0); }`;

// Light from the sky and the ground, one lamp over the shoulder and a weaker one from the other side. The fourth part of a colour makes it glow.
const SOLID_FS = `#version 300 es
precision highp float;
in vec3 at; in vec3 way; in vec4 paint; flat in float item;
uniform vec3 eye; uniform vec4 cut; uniform float picked;
out vec4 result;
void main() {
  float over = dot(cut.xyz, at) + cut.w;
  if (over > 0.0) discard;
  vec3 look = normalize(eye - at), n = normalize(way);
  bool inside = dot(n, look) < 0.0;
  if (inside) n = -n;
  bool open = dot(cut.xyz, cut.xyz) > 0.0;
  vec3 base = paint.rgb;
  if (open && inside) base *= 0.55;
  vec3 lamp = normalize(vec3(0.45, 0.55, 0.85)), fill = normalize(vec3(-0.6, -0.5, 0.25));
  vec3 light = mix(vec3(0.20, 0.19, 0.18), vec3(0.42, 0.46, 0.52), 0.5 + 0.5 * n.z);
  light += vec3(0.72, 0.69, 0.64) * max(dot(n, lamp), 0.0) + vec3(0.14, 0.16, 0.20) * max(dot(n, fill), 0.0) + 0.16 * max(dot(n, look), 0.0);
  float shine = pow(max(dot(n, normalize(lamp + look)), 0.0), 36.0);
  vec3 lit = base * light + 0.14 * shine * (1.0 - paint.a);
  lit = mix(lit, base, paint.a);
  if (item == picked) lit = mix(lit, vec3(0.55, 0.85, 1.0), 0.35);
  if (open && over > -1.6 * fwidth(over)) lit = vec3(0.86, 0.92, 1.0);
  result = vec4(lit, 1.0);
}`;

const LINE_VS = `#version 300 es
layout(location=0) in vec3 position; layout(location=2) in vec4 colour; layout(location=3) in float owner;
uniform mat4 camera; uniform float picked, strength;
out vec4 paint;
void main() { paint = vec4(owner == picked ? vec3(1.0) : colour.rgb, owner == picked ? 1.0 : strength); gl_Position = camera * vec4(position, 1.0); }`;

const LINE_FS = `#version 300 es
precision highp float;
in vec4 paint; out vec4 result;
void main() { result = vec4(paint.rgb * paint.a, paint.a); }`;

const FLOOR_VS = `#version 300 es
uniform mat4 camera; uniform vec3 middle; uniform float reach;
out vec2 at;
void main() { vec2 corner = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 2.0 - 1.0; at = middle.xy + corner * reach; gl_Position = camera * vec4(at, middle.z, 1.0); }`;

const FLOOR_FS = `#version 300 es
precision highp float;
in vec2 at; uniform vec3 middle; uniform float reach, cell;
out vec4 result;
float lines(vec2 p) { vec2 off = abs(fract(p - 0.5) - 0.5) / max(fwidth(p), vec2(1e-6)); return 1.0 - min(min(off.x, off.y), 1.0); }
void main() {
  float far = smoothstep(1.0, 0.25, length(at - middle.xy) / reach);
  float line = max(0.30 * lines(at / cell), 0.60 * lines(at / (5.0 * cell)));
  vec3 colour = vec3(0.42, 0.55, 0.68);
  // The way ahead.
  float ahead = (1.0 - min(abs(at.y) / max(fwidth(at.y), 1e-6) / 1.5, 1.0)) * step(0.0, at.x);
  if (ahead > 0.0) { colour = mix(colour, vec3(0.35, 0.75, 1.0), ahead); line = max(line, 0.9 * ahead); }
  float shown = line * far;
  result = vec4(colour * shown, shown);
}`;

function program(gl, vertex, fragment) {
  const made = gl.createProgram();
  for (const [type, source] of [[gl.VERTEX_SHADER, vertex], [gl.FRAGMENT_SHADER, fragment]]) {
    const shader = gl.createShader(type);
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    gl.attachShader(made, shader);
  }
  gl.linkProgram(made);
  if (!gl.getProgramParameter(made, gl.LINK_STATUS) && !gl.isContextLost()) throw new Error(`The 3D view's shader does not compile: ${gl.getProgramInfoLog(made)}`);
  const at = {};
  for (let i = 0; i < gl.getProgramParameter(made, gl.ACTIVE_UNIFORMS); i++) { const { name } = gl.getActiveUniform(made, i); at[name] = gl.getUniformLocation(made, name); }
  return { made, at };
}

// ---- Camera ----

const FOV = 32 * Math.PI / 180;
const FIRST = { yaw: 0.62, pitch: 0.36 };

/** Looks at a point from a distance. It goes to where it is sent a part of the way each frame, so that it moves smoothly. */
export class OrbitCamera {
  constructor() {
    this.goal = { ...FIRST, away: 10, target: [0, 0, 0] };
    this.now = { ...this.goal };
    this.size = 5;       // half the diagonal of what there is to see
  }

  orbit(dx, dy) { this.goal.yaw -= dx * 0.008; this.goal.pitch = clamp(this.goal.pitch + dy * 0.008, -1.55, 1.55); }
  zoom(factor) { this.goal.away = clamp(this.goal.away * factor, 0.08 * this.size, 12 * this.size); }

  /** By pixels of a canvas so many high. */
  pan(dx, dy, height) {
    const { right, up } = this.axes(this.goal), scale = 2 * Math.tan(FOV / 2) * this.goal.away / height;
    this.goal.target = sum([this.goal.target, 1], [right, -dx * scale], [up, dy * scale]);
  }

  axes({ yaw, pitch }) {
    const back = [Math.cos(pitch) * Math.cos(yaw), Math.cos(pitch) * Math.sin(yaw), Math.sin(pitch)], right = [-Math.sin(yaw), Math.cos(yaw), 0];
    return { back, right, up: cross(back, right) };
  }

  /** So that all points [x, y, z, x...] of a mesh just come into the picture, in its middle. */
  fit(points, { low, high }, aspect, afresh) {
    if (afresh) Object.assign(this.goal, FIRST);
    this.goal.yaw = this.now.yaw + Math.atan2(Math.sin(this.goal.yaw - this.now.yaw), Math.cos(this.goal.yaw - this.now.yaw));
    const { back, right, up } = this.axes(this.goal), slope = 0.86 * Math.tan(FOV / 2);
    // How far each point asks the four sides of the picture to be; those that ask most say how far away and where the middle is.
    const reach = (way, slope) => {
      let one = -Infinity, other = -Infinity;
      for (let i = 0; i < points.length; i += 3) {
        const to = points[i] * way[0] + points[i + 1] * way[1] + points[i + 2] * way[2], near = slope * (points[i] * back[0] + points[i + 1] * back[1] + points[i + 2] * back[2]);
        one = Math.max(one, to + near);
        other = Math.max(other, near - to);
      }
      return { middle: (one - other) / 2, away: (one + other) / 2 / slope };
    };
    const wide = reach(right, slope * aspect), tall = reach(up, slope), depth = dot(mix(low, high, 0.5), back);
    this.size = Math.hypot(...sub(high, low)) / 2 || 1;
    Object.assign(this.goal, { away: Math.max(wide.away, tall.away) - depth, target: sum([right, wide.middle], [up, tall.middle], [back, depth]) });
  }

  arrive() { this.now = { ...this.goal }; }

  /** Goes on for so many milliseconds; true while it is not there yet. */
  step(ms) {
    const part = 1 - Math.exp(-ms / 70), { now, goal } = this;
    for (const key of ['yaw', 'pitch', 'away']) now[key] += (goal[key] - now[key]) * part;
    now.target = mix(now.target, goal.target, part);
    const left = Math.abs(goal.yaw - now.yaw) + Math.abs(goal.pitch - now.pitch) + Math.abs(goal.away / now.away - 1) + Math.hypot(...sub(goal.target, now.target)) / now.away;
    if (left > 5e-4) return true;
    this.arrive();
    return false;
  }

  get eye() { return sum([this.now.target, 1], [this.axes(this.now).back, this.now.away]); }

  /** From the world to the screen, by columns as WebGL has them. */
  matrix(aspect) {
    const { back, right, up } = this.axes(this.now), eye = this.eye, f = 1 / Math.tan(FOV / 2);
    const near = Math.max(0.01 * this.now.away, this.now.away - 6 * this.size), far = this.now.away + 14 * this.size;
    const a = (far + near) / (near - far), b = 2 * far * near / (near - far), result = [];
    for (let i = 0; i < 3; i++) result.push(right[i] * f / aspect, up[i] * f, back[i] * a, -back[i]);
    result.push(-dot(right, eye) * f / aspect, -dot(up, eye) * f, -dot(back, eye) * a + b, dot(back, eye));
    return new Float32Array(result);
  }

  /** The way from the eye through a point of the picture: -1 to 1 to the right and up. */
  ray(x, y, aspect) {
    const { back, right, up } = this.axes(this.now), slope = Math.tan(FOV / 2);
    return norm(sum([back, -1], [right, x * slope * aspect], [up, y * slope]));
  }
}

// ---- Renderer ----

/** Metres that count well: 1, 2 or 5 of them, or of tens or of tenths. */
function roundStep(metres) {
  const ten = 10 ** Math.floor(Math.log10(metres));
  return ten * [1, 2, 5, 10].find(k => k * ten >= metres);
}

export class Renderer {
  /** null when the browser has no WebGL2. */
  static on(canvas) {
    const gl = canvas.getContext('webgl2', { antialias: true, alpha: true, premultipliedAlpha: true });
    return gl ? new Renderer(gl, canvas) : null;
  }

  constructor(gl, canvas) {
    Object.assign(this, { gl, canvas, camera: new OrbitCamera(), mode: 'outside', slide: 0, across: false, picked: -1, mesh: null });
    this.start();
  }

  /** Once, and again after the browser has taken the graphics card away and given it back. */
  start() {
    const gl = this.gl;
    this.programs = { solid: program(gl, SOLID_VS, SOLID_FS), line: program(gl, LINE_VS, LINE_FS), floor: program(gl, FLOOR_VS, FLOOR_FS) };
    this.empty = gl.createVertexArray();
    this.drawn = null;
    if (this.mesh) this.load(this.mesh);
  }

  /** Takes a mesh, or null for nothing. */
  load(mesh) {
    for (const part of this.drawn ? Object.values(this.drawn) : []) if (part) { part.buffers.forEach(b => this.gl.deleteBuffer(b)); this.gl.deleteVertexArray(part.array); }
    this.mesh = mesh;
    this.picked = -1;
    this.drawn = null;
    this.box = mesh?.bounds() ?? null;
    if (!this.box) { this.mesh = null; return; }
    // The cut goes through the hull, not through what sticks out of it.
    this.hull = mesh.bounds(item => item.hull) ?? this.box;
    this.corners = new Float32Array(mesh.positions);
    this.drawn = { shell: this.triangles(true), parts: this.triangles(false), shellLines: null, partLines: null };
    this.cell = roundStep(Math.hypot(...sub(this.box.high, this.box.low)) / 24);
  }

  buffer(positions, normals, colours, owners) {
    const gl = this.gl, array = gl.createVertexArray();
    gl.bindVertexArray(array);
    const buffers = [[0, 3, positions, gl.FLOAT], [1, 3, normals, gl.FLOAT], [2, 4, colours, gl.UNSIGNED_BYTE], [3, 1, owners, gl.FLOAT]].filter(([, , data]) => data).map(([at, size, data, type]) => {
      const made = gl.createBuffer();
      gl.bindBuffer(gl.ARRAY_BUFFER, made);
      gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW);
      gl.enableVertexAttribArray(at);
      gl.vertexAttribPointer(at, size, type, type !== gl.FLOAT, 0, 0);
      return made;
    });
    gl.bindVertexArray(null);
    return { array, buffers, count: positions.length / 3 };
  }

  triangles(shell) {
    const m = this.mesh, chosen = m.owners.flatMap((owner, t) => !!m.items[owner].shell === shell ? [t] : []);
    if (!chosen.length) return null;
    const positions = new Float32Array(9 * chosen.length), normals = new Float32Array(9 * chosen.length), colours = new Uint8Array(12 * chosen.length), owners = new Float32Array(3 * chosen.length);
    chosen.forEach((t, i) => {
      for (let k = 0; k < 9; k++) { positions[9 * i + k] = m.positions[9 * t + k]; normals[9 * i + k] = m.normals[9 * t + k]; }
      for (let k = 0; k < 12; k++) colours[12 * i + k] = Math.round(255 * clamp(m.colours[12 * t + k], 0, 1));
      owners.fill(m.owners[t], 3 * i, 3 * i + 3);
    });
    return this.buffer(positions, normals, colours, owners);
  }

  /** The edges of the solids: where a surface ends or bends. Made when they are first looked at. */
  lines(shell) {
    const m = this.mesh, edges = new Map(), key = i => `${Math.round(m.positions[i] * 1e4)},${Math.round(m.positions[i + 1] * 1e4)},${Math.round(m.positions[i + 2] * 1e4)}`;
    m.owners.forEach((owner, t) => {
      if (!!m.items[owner].shell !== shell) return;
      const at = [9 * t, 9 * t + 3, 9 * t + 6], p = at.map(i => m.positions.slice(i, i + 3)), face = norm(cross(sub(p[1], p[0]), sub(p[2], p[0]))), names = at.map(key);
      for (let k = 0; k < 3; k++) {
        const j = (k + 1) % 3, name = `${owner}|${names[k] < names[j] ? `${names[k]}|${names[j]}` : `${names[j]}|${names[k]}`}`, known = edges.get(name);
        if (!known) edges.set(name, { ends: [...p[k], ...p[j]], colour: 12 * t, owner, face, shown: true });
        else known.shown = Math.abs(dot(known.face, face)) < 0.995;
      }
    });
    const shown = [...edges.values()].filter(e => e.shown);
    if (!shown.length) return null;
    const colours = shown.flatMap(e => { const c = m.colours.slice(e.colour, e.colour + 3).map(x => Math.round(255 * clamp(0.25 + x, 0, 1))); return [...c, 255, ...c, 255]; });
    return this.buffer(new Float32Array(shown.flatMap(e => e.ends)), null, new Uint8Array(colours), new Float32Array(shown.flatMap(e => [e.owner, e.owner])));
  }

  /** The plane that opens the hull: it faces the camera, and what is on its side of it is gone. null when nothing is cut. */
  plane() {
    if (this.mode !== 'cutaway' || !this.box) return null;
    const back = this.camera.axes(this.camera.now).back;
    const i = this.across ? 0 : Math.abs(back[1]) > Math.abs(back[2]) ? 1 : 2, sign = Math.sign(back[i]) || 1, { low, high } = this.hull;
    const plane = [0, 0, 0, 0];
    plane[i] = sign;
    plane[3] = -(sign * (low[i] + high[i]) / 2 + this.slide * (high[i] - low[i]) / 2);
    return plane;
  }

  /** Turns the camera to all of it: from where it looks now, or `afresh` from where the view began. */
  fit(afresh) { if (this.mesh) this.camera.fit(this.corners, this.box, this.aspect, afresh); }

  get aspect() { return this.canvas.clientWidth / Math.max(1, this.canvas.clientHeight) || 1; }

  draw() {
    const { gl, canvas } = this;
    if (gl.isContextLost() || !canvas.clientWidth) return;
    const scale = Math.min(2, devicePixelRatio || 1), wide = Math.round(canvas.clientWidth * scale), high = Math.round(canvas.clientHeight * scale);
    if (canvas.width !== wide || canvas.height !== high) { canvas.width = wide; canvas.height = high; }
    gl.viewport(0, 0, wide, high);
    gl.clearColor(0, 0, 0, 0);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    if (!this.drawn) return;
    const matrix = this.camera.matrix(this.aspect), use = ({ made, at }) => { gl.useProgram(made); gl.uniformMatrix4fv(at.camera, false, matrix); return at; };
    const show = (part, how) => { if (part) { gl.bindVertexArray(part.array); gl.drawArrays(how, 0, part.count); } };
    gl.enable(gl.DEPTH_TEST);
    gl.disable(gl.BLEND);
    if (this.mode === 'wireframe') {
      this.drawn.shellLines ??= this.lines(true);
      this.drawn.partLines ??= this.lines(false);
      const at = use(this.programs.line);
      gl.disable(gl.DEPTH_TEST);
      gl.enable(gl.BLEND);
      gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
      gl.uniform1f(at.picked, this.picked);
      gl.uniform1f(at.strength, 0.35);
      show(this.drawn.shellLines, gl.LINES);
      gl.uniform1f(at.strength, 0.75);
      show(this.drawn.partLines, gl.LINES);
      gl.enable(gl.DEPTH_TEST);
    } else {
      const at = use(this.programs.solid);
      gl.uniform3fv(at.eye, this.camera.eye);
      gl.uniform1f(at.picked, this.picked);
      gl.uniform4f(at.cut, 0, 0, 0, 0);
      // A little farther away, so that what lies against the inside of the hull does not flicker through it.
      gl.enable(gl.POLYGON_OFFSET_FILL);
      gl.polygonOffset(1, 2);
      show(this.drawn.parts, gl.TRIANGLES);
      gl.disable(gl.POLYGON_OFFSET_FILL);
      gl.uniform4fv(at.cut, this.plane() ?? [0, 0, 0, 0]);
      show(this.drawn.shell, gl.TRIANGLES);
    }
    const at = use(this.programs.floor), { low, high: top } = this.box;
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    gl.depthMask(false);
    gl.uniform3f(at.middle, (low[0] + top[0]) / 2, (low[1] + top[1]) / 2, low[2] - 0.002 * this.camera.size);
    gl.uniform1f(at.reach, 2.6 * this.camera.size);
    gl.uniform1f(at.cell, this.cell);
    gl.bindVertexArray(this.empty);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    gl.depthMask(true);
    gl.bindVertexArray(null);
  }

  /** The number of the item at a point of the picture (-1 to 1 to the right and up), or -1. What is cut away is not in the way. */
  pick(x, y) {
    if (!this.mesh) return -1;
    const eye = this.camera.eye, way = this.camera.ray(x, y, this.aspect), plane = this.plane(), wires = this.mode === 'wireframe', p = this.corners;
    let found = -1, nearest = Infinity;
    for (let t = 0, i = 0; t < this.mesh.owners.length; t++, i += 9) {
      // Möller and Trumbore's test, written out: this runs for every triangle.
      const ux = p[i + 3] - p[i], uy = p[i + 4] - p[i + 1], uz = p[i + 5] - p[i + 2], vx = p[i + 6] - p[i], vy = p[i + 7] - p[i + 1], vz = p[i + 8] - p[i + 2];
      const qx = way[1] * vz - way[2] * vy, qy = way[2] * vx - way[0] * vz, qz = way[0] * vy - way[1] * vx, det = ux * qx + uy * qy + uz * qz;
      if (Math.abs(det) < 1e-14) continue;
      const sx = eye[0] - p[i], sy = eye[1] - p[i + 1], sz = eye[2] - p[i + 2], u = (sx * qx + sy * qy + sz * qz) / det;
      if (u < 0 || u > 1) continue;
      const rx = sy * uz - sz * uy, ry = sz * ux - sx * uz, rz = sx * uy - sy * ux, v = (way[0] * rx + way[1] * ry + way[2] * rz) / det;
      if (v < 0 || u + v > 1) continue;
      let far = (vx * rx + vy * ry + vz * rz) / det;
      if (far <= 0) continue;
      const shell = this.mesh.items[this.mesh.owners[t]].shell;
      // Through the wires of a hull its parts are found first.
      if (shell && wires) far += 1e6;
      if (far >= nearest || (shell && plane && dot(plane, sum([eye, 1], [way, far])) + plane[3] > 0)) continue;
      [nearest, found] = [far, this.mesh.owners[t]];
    }
    return found;
  }
}

// ---- The panel ----

const MODES = [['outside', 'Outside', 'The whole hull'], ['cutaway', 'Cutaway', 'The near side of the hull taken away'], ['wireframe', 'Wireframe', 'Only edges, seen through']];

/** "3.2 × 1.1 × 0.9 m" of a box. */
export const sizeText = (min, max) => `${min.map((low, i) => (max[i] - low).toFixed(max[i] - low < 10 ? 2 : 1)).join(' × ')} m`;

/**
 * The 3D view of a designer. It is made once and stays, with its camera, however often the designer draws itself afresh.
 *
 *   build(preview, view)     the server's Preview3d as { mesh, legend: [[name, colour]...] }
 *   flat(canvas, preview)    draws the 2D picture, for a designer that has none of its own
 *   option                   the name of one more way to colour it; view.option is whether that is on
 */
export class Viewer3d {
  constructor({ label, build, flat, option }) {
    Object.assign(this, { build, flat, view: { option: false }, preview: null, wanted: undefined, shown: null, pointers: new Map(), asked: 0 });
    const button = (text, title, onclick, pressed) => h('button', { type: 'button', title, onclick, 'data-key': `v3:${text}`, 'aria-pressed': pressed == null ? null : String(pressed) }, text);
    this.canvas = h('canvas', { class: 'v3-canvas', tabindex: 0, 'data-key': 'v3:canvas', role: 'img',
      'aria-label': `${label} in 3D. Drag or use the arrow keys to turn it, hold Shift to move it, + and - to zoom, 0 to reset.` });
    this.status = h('p', { class: 'v3-status', 'aria-live': 'polite' });
    this.legend = h('ul', { class: 'v3-legend' });
    this.modes = MODES.map(([mode, text, title]) => button(text, title, () => this.setMode(mode), mode === 'outside'));
    this.option = option ? button(option, 'Colour the hull by how much armour steel it is worth', () => { this.view.option = !this.view.option; this.option.setAttribute('aria-pressed', String(this.view.option)); this.rebuild(); }, false) : null;
    this.slide = h('input', { type: 'range', min: -95, max: 95, value: 0, 'data-key': 'v3:slide', 'aria-label': 'Where the hull is cut', oninput: e => { this.renderer.slide = +e.target.value / 100; this.redraw(); } });
    this.crosswise = button('Crosswise', 'Cut across the hull instead of along it', () => { this.renderer.across = !this.renderer.across; this.crosswise.setAttribute('aria-pressed', String(this.renderer.across)); this.redraw(); }, false);
    this.cutting = h('div', { class: 'v3-cut', hidden: true }, h('span', null, 'Cut'), this.slide, this.crosswise);
    this.tools = h('div', { class: 'v3-tools' }, h('div', { class: 'v3-group', role: 'group', 'aria-label': 'How it is drawn' }, this.modes), this.option, button('Reset view', 'Back to where the view began', () => this.reset()));
    this.toggle = button('2D view', 'The flat picture', () => { this.in3d = !this.in3d; this.arrange(); this.ask(); });
    this.stage = h('div', { class: 'v3-stage' }, this.canvas, this.status);
    this.element = h('div', { class: 'v3-panel' }, h('div', { class: 'v3-bar' }, this.tools, this.toggle), this.stage, this.cutting, this.legend);
    if (flat) this.picture = h('canvas', { class: 'v3-flat', width: 520, height: 240, 'aria-label': `${label} from the side, nose to the left` });

    try { this.renderer = Renderer.on(this.canvas); } catch (e) { console.error(e); this.renderer = null; }
    this.in3d = !!this.renderer;
    if (this.renderer) this.listen();
    else { this.toggle.disabled = true; this.toggle.title = 'This browser has no WebGL2, so there is only the flat picture.'; }
    this.arrange();
  }

  /** The panel for the designer's page. `picture` is its own 2D canvas, which is hidden while the 3D view shows. */
  mount(picture = this.picture) {
    this.picture = picture;
    this.arrange();
    return [this.element, picture];
  }

  arrange() {
    for (const part of [this.tools, this.stage, this.legend]) part.hidden = !this.in3d;
    this.cutting.hidden = !this.in3d || this.renderer.mode !== 'cutaway';
    this.toggle.textContent = this.renderer && !this.in3d ? '3D view' : '2D view';
    if (this.picture) this.picture.hidden = this.in3d;
  }

  setMode(mode) {
    this.renderer.mode = mode;
    this.modes.forEach((b, i) => b.setAttribute('aria-pressed', String(MODES[i][0] === mode)));
    this.arrange();
    this.redraw();
  }

  // ---- What it shows ----

  /** Shows what the server makes of a request; null shows the note instead. The same request again asks nothing. */
  show(ctx, request, note) {
    this.ctx = ctx;
    const wanted = request && JSON.stringify(request);
    if (this.wanted === wanted && (request || this.note === note)) return;
    this.wanted = wanted;
    this.request = request;
    if (request) { this.ask(); return; }
    this.asked++;
    clearTimeout(this.wait);
    this.shown = null;
    this.take(null, note);
  }

  ask() {
    clearTimeout(this.wait);
    // A flat picture of the designer's own needs nothing from the server.
    if (!this.request || this.shown === this.wanted || (!this.in3d && !this.flat)) return;
    // Not for every step of a number that is being changed.
    this.wait = setTimeout(async () => {
      const mine = ++this.asked, wanted = this.wanted;
      try {
        const preview = await this.ctx.request('preview3d', this.request);
        if (mine !== this.asked) return;
        this.shown = wanted;
        this.take(preview, preview.Problem);
      } catch (e) {
        if (mine === this.asked) this.say(`There is no preview: ${e.message}`, true);
      }
    }, 180);
  }

  take(preview, note) {
    this.preview = preview?.Parts?.length ? preview : null;
    this.note = note ?? '';
    if (this.flat) this.flat(this.picture, this.preview);
    this.rebuild();
  }

  rebuild() {
    if (!this.renderer) return;
    const before = this.renderer.box, person = this.preview?.Person;
    const model = this.preview ? this.build(this.preview, this.view) : null;
    this.renderer.load(model?.mesh ?? null);
    this.legend.replaceChildren(...(model?.legend ?? []).map(([name, colour]) => {
      const swatch = h('i');
      swatch.style.backgroundColor = `rgb(${colour.slice(0, 3).map(c => Math.round(255 * c)).join(' ')})`;
      return h('li', null, swatch, name);
    }));
    const box = this.renderer.box, long = b => Math.hypot(...sub(b.high, b.low));
    // A small change leaves the view as it is; another hull is looked at afresh.
    if (box && (!before || person !== this.person || long(box) / long(before) < 0.7 || long(box) / long(before) > 1.4)) {
      this.renderer.fit(!before);
      if (!before) this.renderer.camera.arrive();
      this.unfitted = !this.canvas.clientWidth;
    }
    if (box) this.person = person;
    this.say(this.note, !!this.note && !!this.preview);
    this.redraw();
  }

  /** A line under the picture; without one, what the pointer is on, or how large the squares of the floor are. */
  say(text, bad) {
    this.problem = text ?? '';
    this.status.className = bad ? 'v3-status bad' : 'v3-status';
    this.point(this.renderer?.picked ?? -1);
  }

  point(item) {
    const found = this.renderer?.mesh?.items[item];
    this.status.textContent = found ? [found.name, found.detail].filter(Boolean).join(': ') : this.problem || (this.renderer?.mesh ? `One square is ${+this.renderer.cell.toPrecision(1)} m. The blue line points ahead.` : '');
  }

  // ---- Drawing and moving ----

  redraw() {
    if (this.frame || !this.renderer) return;
    let last = performance.now();
    const step = now => {
      this.frame = 0;
      // Out of the page nothing is drawn; coming back changes its size, which draws it again.
      if (!this.canvas.isConnected || !this.canvas.clientWidth) return;
      if (this.unfitted) { this.unfitted = false; this.renderer.fit(); this.renderer.camera.arrive(); }
      const moving = this.renderer.camera.step(Math.min(100, Math.max(1, now - last)));
      last = now;
      if (this.hover) {
        const found = this.renderer.pick(...this.hover);
        this.hover = null;
        if (found !== this.renderer.picked) { this.renderer.picked = found; this.point(found); }
      }
      this.renderer.draw();
      if (moving) this.frame = requestAnimationFrame(step);
    };
    if (matchMedia('(prefers-reduced-motion: reduce)').matches) this.renderer.camera.arrive();
    this.frame = requestAnimationFrame(step);
  }

  reset() {
    this.renderer.fit(true);
    this.redraw();
  }

  listen() {
    const { canvas, pointers, renderer: { camera } } = this;
    const place = e => { const r = canvas.getBoundingClientRect(); return [2 * (e.clientX - r.left) / r.width - 1, 1 - 2 * (e.clientY - r.top) / r.height]; };
    const on = (type, listener, options) => canvas.addEventListener(type, listener, options);
    on('pointerdown', e => { pointers.set(e.pointerId, [e.clientX, e.clientY]); canvas.setPointerCapture(e.pointerId); });
    on('pointermove', e => {
      const from = pointers.get(e.pointerId);
      if (!from) { this.hover = place(e); this.redraw(); return; }
      const to = [e.clientX, e.clientY], dx = to[0] - from[0], dy = to[1] - from[1], height = canvas.clientHeight || 1;
      const other = [...pointers].find(([id]) => id !== e.pointerId)?.[1];
      pointers.set(e.pointerId, to);
      if (other) {
        // Two fingers: apart is closer, and together they move it.
        const apart = p => Math.hypot(p[0] - other[0], p[1] - other[1]) || 1;
        camera.zoom(apart(from) / apart(to));
        camera.pan(dx / 2, dy / 2, height);
      } else if (e.shiftKey || (e.buttons & 6)) camera.pan(dx, dy, height);
      else camera.orbit(dx, dy);
      this.redraw();
    });
    const release = e => { if (e.type === 'pointerup' && e.pointerType !== 'mouse') { this.hover = place(e); this.redraw(); } pointers.delete(e.pointerId); };
    for (const type of ['pointerup', 'pointercancel', 'lostpointercapture']) on(type, release);
    on('pointerleave', () => { this.renderer.picked = -1; this.point(-1); this.redraw(); });
    on('contextmenu', e => e.preventDefault());
    on('dblclick', () => this.reset());
    on('wheel', e => { e.preventDefault(); camera.zoom(Math.exp(clamp(e.deltaY * (e.deltaMode === 1 ? 30 : 1), -240, 240) * 0.0015)); this.redraw(); }, { passive: false });
    on('keydown', e => {
      const step = { ArrowLeft: [-30, 0], ArrowRight: [30, 0], ArrowUp: [0, -30], ArrowDown: [0, 30] }[e.key];
      if (e.ctrlKey || e.altKey || e.metaKey) return;
      if (step) { if (e.shiftKey) camera.pan(...step, canvas.clientHeight || 1); else camera.orbit(...step); }
      else if (e.key === '+' || e.key === '=') camera.zoom(0.85);
      else if (e.key === '-') camera.zoom(1 / 0.85);
      else if (e.key === '0' || e.key === 'Home') this.reset();
      else return;
      e.preventDefault();
      e.stopPropagation();
      this.redraw();
    });
    // The browser may take the graphics card away; without this it would not give it back.
    on('webglcontextlost', e => e.preventDefault());
    on('webglcontextrestored', () => { this.renderer.start(); this.redraw(); });
    new ResizeObserver(() => this.redraw()).observe(canvas);
  }
}
