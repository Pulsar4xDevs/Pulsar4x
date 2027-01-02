// The figures of what moves a ground unit and reaches out of its hull: walker legs, the screw, the waterjet and the trim vane of what goes on
// water, the skirt and the fans of a hovercraft, fans in tilting ducts, wings that beat, and the small rotor at a tail. Also the deck for
// vehicles and the ball of optics under an aircraft. The desktop's own (GroundModel3D.Movers, .Vessels and .Exterior); ground-3d.js puts them.
//
// A figure has its middle at 0, X ahead, Y left and Z up, in metres.

import { add, sub, mul, norm, mix, sum, clamp } from './webgl-engine.js';

const TURN = 2 * Math.PI, UP = [0, 0, 1], AHEAD = [1, 0, 0];
export const SIDES = [-1, 1];
export const circle = (i, n, start = 0) => [Math.cos(i * TURN / n + start), Math.sin(i * TURN / n + start)];

/** A round body across the way ahead: a wheel, a drum, a hub. */
export const drum = (m, x, z, y, to, r, paint, ends) => m.round([x, y, z], [x, to, z], r, r, paint, ends, 24);

/** A box, whichever of its two y is the smaller. */
export const between = (m, x0, x1, y0, y1, z0, z1, paint, slopes) => m.box([x0, Math.min(y0, y1), z0], [x1, Math.max(y0, y1), z1], paint, slopes);

/** How much of the outward bend of the knees and feet there is. */
const TUCK = 0.35;

/** The length of a foot of a leg so high (GroundGoing.FootLongM). */
export const footLong = legM => 0.35 + 0.25 * legM;

/**
 * The legs of one side: a hip on the side of the hull, a thigh to a knee, a shin back under the hip, and a foot flat on the ground. Those in
 * front bend forward, those behind to the rear. `apart` is from one hip to the next, and `hip` how high the hips are over the ground.
 */
export function legs(m, [, sy, sz], number, apart, hip, foot, left) {
  const ground = -sz / 2, wall = -left * sy / 2, thick = 0.055 * hip + 0.05, splay = 0.3 + 0.24 * hip, hipOut = Math.min(0.42 * splay, 1.05 * thick + 0.01), joint = 1.45 * thick, ankle = 0.16 * foot + 0.8 * thick;
  const out = share => wall + left * (hipOut + (share - 0.42) * splay * TUCK);
  for (let i = 0; i < number; i++) {
    const x = ((number - 1) / 2 - i) * apart, bend = number === 1 ? 1 : 1 - 2 * i / (number - 1), step = number > 1 ? clamp(0.26 * hip * bend, -0.42 * apart, 0.42 * apart) : 0.26 * hip * bend;
    const top = [x, out(0.42), ground + hip], knee = [x + step, out(0.62 + 0.2 * (1 - Math.abs(bend))), ground + 0.54 * hip], sole = [x + 0.12 * step, out(0.56), ground + ankle];
    // The hip turns in a housing on the side of the hull.
    drum(m, x, top[2], wall - left * 0.052, out(0.2), 1.35 * joint, 'sideDark', 'metal');
    drum(m, x, top[2], out(0.18), top[1] + left * 1.25 * thick, joint, 'side', 'metal');
    // The thigh in a plate of armour, and the shin with one in front of it.
    m.round(top, knee, 1.05 * thick, 0.8 * thick, 'sideDark', 'sideDark', 14).round(mix(top, knee, 0.16), mix(top, knee, 0.78), 1.5 * thick, 1.15 * thick, 'side', 'sideDark', 8)
      .round(knee, sole, 0.8 * thick, 0.6 * thick, 'sideDark', 'sideDark', 14).round(mix(knee, sole, 0.16), mix(knee, sole, 0.74), 1.15 * thick, 0.85 * thick, 'side', 'sideDark', 8);
    drum(m, knee[0], knee[2], knee[1] - 1.2 * thick, knee[1] + 1.2 * thick, joint, 'metal', 'sideDark');
    const behind = bend < 0 ? 1 : -1;
    for (const side of SIDES) {
      // The pistons that move the knee.
      const off = [behind * 1.35 * thick, side * 0.55 * thick, 0], from = add(mix(top, knee, 0.32), off), to = add(mix(knee, sole, 0.34), off), flat = [off[0], 0, 0];
      m.round(from, mix(from, to, 0.55), 0.34 * thick, 0.34 * thick, 'sideDark').round(mix(from, to, 0.5), to, 0.2 * thick, 0.2 * thick, 'metal').bar(from, sub(from, flat), 0.16 * thick, 'metal').bar(to, sub(to, flat), 0.16 * thick, 'metal');
    }
    const half = foot / 2, across = 0.35 * foot, rubber = ground + 0.07 * foot, [fx, fy, fz] = sole;
    drum(m, fx, fz, fy - 1.05 * thick, fy + 1.05 * thick, 0.85 * thick, 'metal', 'sideDark');
    m.box([fx - half, fy - across, ground], [fx + half, fy + across, rubber], 'dark')
      .box([fx - 0.94 * half, fy - 0.94 * across, rubber], [fx + 0.94 * half, fy + 0.94 * across, ground + 0.2 * foot], 'side', { front: 0.5 * half, back: 0.4 * half, sides: 0.3 * across });
    for (const toe of [-1, 0, 1]) m.box([fx + 0.7 * half, fy + (0.62 * toe - 0.22) * across, ground], [fx + 1.18 * half, fy + (0.62 * toe + 0.22) * across, ground + 0.13 * foot], 'sideDark', { front: 0.25 * half });
  }
}

// ---- On water ----

/** The propeller of a vessel on its shaft out of the hull, with the rudder behind it. */
export function screw(m, [, sy], blades) {
  const round = sy / 2, hub = 0.2 * round, outs = [0.8 * hub, 0.4 * round, 0.72 * round, 0.93 * round, round], wide = [0.16, 0.36, 0.42, 0.28, 0.08];
  m.round([0.05, 0, 0], [0.9, 0, 0.12], 0.32 * hub, 0.4 * hub, 'metal').bar([0.2, 0, 0.02], [0.3, 0, 1.1 * round], 0.03, 'keel').round([-0.06, 0, 0], [0.1, 0, 0], hub, hub, 'brass').round([-0.18, 0, 0], [-0.06, 0, 0], 0.15 * hub, hub, 'brass');
  for (let blade = 0; blade < blades; blade++) {
    // Broad and round, and set aslant like those of a screw.
    const [c, s] = circle(blade, blades), way = [0, s, c], across = [0, c, -s];
    const at = (k, edge) => sum([way, outs[k]], [across, edge * wide[k] * round * 0.85], [AHEAD, edge * wide[k] * round * 0.45]);
    for (let k = 0; k + 1 < outs.length; k++) for (const face of SIDES) m.facing(at(k, -1), at(k, 1), at(k + 1, 1), at(k + 1, -1), sum([AHEAD, 0.85 * face], [across, -0.45 * face]), 'brass');
  }
  m.box([-0.62, -0.03, -0.9 * round], [-0.28, 0.03, 1.05 * round], 'keel', { front: 0.05 }).round([-0.4, 0, 1.05 * round], [-0.4, 0, 1.35 * round], 0.04, 0.04, 'metal');
}

/** The nozzle of a waterjet on the stern, with the bucket over it that turns the jet round to go astern. */
export function waterjet(m, [sx, sy]) {
  const front = sx / 2, r = sy / 2;
  m.round([0.4 * front, 0, 0], [1.6 * front, 0, 0], r, r, 'metal', 'metal', 20).round([-0.6 * front, 0, 0], [0.4 * front, 0, 0], 0.72 * r, 0.95 * r, 'sideDark', 'burnt', 20).round([0.32 * front, 0, 0], [0.48 * front, 0, 0], 1.12 * r, 1.12 * r, 'sideDark', 'sideDark', 20);
  for (const side of SIDES) m.bar([0.4 * front, side * 0.95 * r, 0.1 * r], [-0.9 * front, side * 0.85 * r, 0.75 * r], 0.022, 'metal');
  m.box([-1.15 * front, -0.85 * r, 0.62 * r], [-0.3 * front, 0.85 * r, 0.95 * r], 'sideDark', { front: 0.1, back: -0.08 });
}

/** The board on the front of a vehicle that swims, which keeps its bow wave off the hull, on two arms. */
export function trimVane(m, [sx, sy, sz]) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], thick = 0.03, back = norm([-1.5 * hz, 0, 1.35 * hx]), out = mul(back, -1);
  const at = (along, y, off) => sum([[-0.5 * hx + along * 1.35 * hx, y * hy, -0.55 * hz + along * 1.5 * hz], 1], [back, off]);
  m.facing(at(0, -1, 0), at(0, 1, 0), at(1, 0.94, 0), at(1, -0.94, 0), out, 'side').facing(at(0, -1, thick), at(0, 1, thick), at(1, 0.94, thick), at(1, -0.94, thick), back, 'sideDark')
    .facing(at(1, -0.94, 0), at(1, 0.94, 0), at(1, 0.94, thick), at(1, -0.94, thick), UP, 'sideDark');
  for (const side of SIDES)
    m.facing(at(0, side, 0), at(1, 0.94 * side, 0), at(1, 0.94 * side, thick), at(0, side, thick), [0, side, 0], 'sideDark')
      .bar(at(0.65, 0.55 * side, thick), [-1.3 * hx, 0.55 * side * hy, 0.35 * hz], 0.02, 'metal').bar(at(0.02, 0.55 * side, -0.01), at(0.96, 0.52 * side, -0.01), 0.018, 'sideDark');
}

/** The deck for vehicles inside a hull: a floor with two tracks to drive on, low walls with ribs, and the ramp in front, folded up. */
export function vehicleDeck(m, [sx, sy, sz]) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], thick = 0.06, floor = -hz + thick, ramp = hx - 0.1, bays = Math.max(2, Math.round(sx / 1.2));
  m.box([-hx, -hy, -hz], [hx, hy, floor], 'sideDark');
  for (const side of SIDES) {
    between(m, -hx, hx, side * hy, side * (hy - thick), floor, 0.15 * hz, 'side');
    between(m, -hx, hx - 0.12, side * 0.28 * hy, side * 0.62 * hy, floor, floor + 0.03, 'metal');
    for (let i = 0; i <= bays; i++) {
      const x = clamp(-hx + i * sx / bays, -hx + 0.05, hx - 0.05), ring = side * 0.78 * hy;
      between(m, x - 0.04, x + 0.04, side * hy, side * (hy - 0.13), floor, hz, 'sideDark');
      m.round([x, ring, floor], [x, ring, floor + 0.05], 0.07, 0.05, 'lamp', 'lamp', 8);
    }
  }
  m.box([ramp, -0.88 * hy, floor], [hx, 0.88 * hy, 0.9 * hz], 'side');
  for (let i = 0; i < 5; i++) { const z = floor + (i + 0.5) / 5 * (0.9 * hz - floor); m.box([ramp - 0.05, -0.75 * hy, z - 0.03], [ramp, 0.75 * hy, z + 0.03], 'metal'); }
}

// ---- Hovercraft ----

/** The cushion of a hovercraft: a round bag of rubber all round its hull, with fingers down to the ground, and the edge of the deck over it. */
export function skirt(m, [sx, sy, sz]) {
  // No rounder than leaves the corners of the hull inside it.
  const round = Math.min(0.4 * sy, 1.35), low = -sz / 2, high = sz / 2, outline = [];
  for (const [ahead, left, from] of [[1, 1, 0], [-1, 1, 90], [-1, -1, 180], [1, -1, 270]])
    for (let i = 0; i <= 9; i++) {
      const [c, s] = circle(from + 10 * i, 360);
      outline.push([[ahead * (sx / 2 - round) + round * c, left * (sy / 2 - round) + round * s, 0], [c, s, 0]]);
    }
  // The straight stretches between the corners get points of their own, for the fingers.
  const fine = outline.flatMap(([a, outA], i) => {
    const [b, outB] = outline[(i + 1) % outline.length], parts = Math.max(1, Math.round(Math.hypot(...sub(b, a)) / 0.2));
    return Array.from({ length: parts }, (_, k) => [mix(a, b, k / parts), norm(mix(outA, outB, k / parts))]);
  });
  // From the ground up: how high, and how far in from the outermost line.
  const levels = [[low, 0.26], [low + 0.36 * sz, 0.06], [low + 0.42 * sz, 0.1], [low + 0.52 * sz, 0.02], [low + 0.65 * sz, 0], [low + 0.8 * sz, 0.05], [high - 0.07, 0.16]];
  const at = (i, z, inwards) => { const [p, out] = fine[i % fine.length]; return sum([p, 1], [out, -inwards], [UP, z]); };
  for (let i = 0; i < fine.length; i++) {
    const way = add(fine[i][1], fine[(i + 1) % fine.length][1]);
    for (let k = 0; k + 1 < levels.length; k++) {
      // Every other finger stands out a little.
      const [z, inwards] = levels[k], [zUp, inUp] = levels[k + 1], finger = k === 0 && i % 2 === 0, back = inwards + (finger ? 0.045 : 0);
      m.facing(at(i, z, back), at(i + 1, z, back), at(i + 1, zUp, inUp), at(i, zUp, inUp), way, finger ? 'burnt' : 'rubber');
    }
    m.facing(at(i, high - 0.09, 0.1), at(i + 1, high - 0.09, 0.1), at(i + 1, high, 0.1), at(i, high, 0.1), way, 'side').facing(at(i, high, 0.1), at(i + 1, high, 0.1), at(i + 1, high, 0.95 * round), at(i, high, 0.95 * round), UP, 'sideDark');
  }
}

/** One of the fans that push a hovercraft along, in its duct, with the rudders in the air behind it and a foot on the deck. */
export function thrustFan(m, [sx, sy, sz], blades, left) {
  const round = Math.min(sy, sz) / 2, half = sx / 2, inner = 0.9 * round, hub = 0.2 * round, around = 28;
  // From the lip in front round the outside to the rear, and back inside.
  const ring = [[half, 0.95 * round], [0.8 * half, round], [-0.4 * half, 0.99 * round], [-half, 0.93 * round], [-half, 0.89 * round], [0.8 * half, inner], [half, 0.95 * round]];
  for (let i = 0; i < around; i++) {
    const at = (k, turn) => { const [c, s] = circle(turn, around); return [ring[k][0], ring[k][1] * c, ring[k][1] * s]; }, [c, s] = circle(i + 0.5, around), out = [0, c, s];
    for (let k = 0; k + 1 < ring.length; k++)
      m.facing(at(k, i), at(k, i + 1), at(k + 1, i + 1), at(k + 1, i), k === 0 ? [0.5, c, s] : k === 3 ? [-1, 0, 0] : k > 3 ? mul(out, -1) : out, k === 0 ? 'canvas' : k === 3 ? 'dark' : k > 3 ? 'sideDark' : 'side');
  }
  m.round([-0.5 * half, 0, 0], [0.35 * half, 0, 0], 0.8 * hub, hub, 'sideDark').round([0.35 * half, 0, 0], [0.8 * half, 0, 0], hub, 0.15 * hub, 'side');
  for (let blade = 0; blade < blades; blade++) {
    const [c, s] = circle(left * blade, blades, left * 0.2), way = [0, s, c], across = [0, c * left, -s * left];
    const at = (out, edge) => sum([AHEAD, 0.15 * half + edge * 0.13 * round * (0.75 - 0.5 * out / round)], [way, out], [across, edge * 0.13 * round * 0.8]);
    for (const face of SIDES) m.facing(at(0.9 * hub, -1), at(0.9 * hub, 1), at(0.96 * inner, 1), at(0.96 * inner, -1), sum([AHEAD, face], [across, -0.5 * face]), 'dark');
  }
  // Stays across the duct, and the rudders.
  for (const way of [[0, 1, 0], UP]) m.bar(sum([AHEAD, -0.45 * half], [way, -0.92 * inner]), sum([AHEAD, -0.45 * half], [way, 0.92 * inner]), 0.02, 'sideDark');
  for (const y of [-0.42, 0.42]) m.box([-1.75 * half, y * round - 0.018, -0.78 * round], [-0.95 * half, y * round + 0.018, 0.78 * round], 'side');
  m.box([-0.6 * half, -0.32 * round, -1.12 * round], [0.6 * half, 0.32 * round, -0.93 * round], 'sideDark', { front: 0.1, back: 0.1, sides: 0.06 });
}

// ---- In the air ----

/** A fan in its duct, which hangs on the stub of a wing and tilts about it: blowing down, as it hovers. `hub` is how long the housing in its middle is. */
export function fanPod(m, [sx, , sz], hub, bladeM, blades, left, reverse) {
  const round = sx / 2, half = sz / 2, inside = bladeM + 0.015, wall = round - inside, around = 40;
  // The section of the duct, from its round lip over the outside down and back up inside.
  const section = [[inside + 0.55 * wall, half], [inside + 0.85 * wall, 0.86 * half], [round, 0.55 * half], [round, -0.1 * half], [inside + 0.45 * wall, -half], [inside + 0.2 * wall, -half],
    [inside, -0.4 * half], [inside, 0.45 * half], [inside + 0.12 * wall, 0.8 * half], [inside + 0.3 * wall, 0.95 * half]];
  for (let i = 0; i < around; i++) {
    const at = ([r, z], turn) => { const [c, s] = circle(turn, around); return [r * c, r * s, z]; }, [c, s] = circle(i + 0.5, around);
    section.forEach((a, k) => {
      const b = section[(k + 1) % section.length], along = [b[0] - a[0], b[1] - a[1]];
      m.facing(at(a, i), at(b, i), at(b, i + 1), at(a, i + 1), [-along[1] * c, -along[1] * s, along[0]], k === 0 || k === 9 ? 'metal' : k >= 5 ? 'dark' : k === 2 && i % 10 === 0 ? 'sideDark' : 'side');
    });
  }
  // The hub with its spinner, on four struts under the fan.
  const middle = Math.min(hub / 2, 0.3 * bladeM), disc = 0.32 * half, up = (from, to, r, rTo, paint) => m.round([0, 0, from], [0, 0, to], r, rTo, paint, paint, 20);
  up(-0.75 * half, disc - 0.1 * half, 0.75 * middle, middle, 'sideDark');
  up(disc - 0.1 * half, disc + 0.2 * half, middle, 0.9 * middle, 'metal');
  up(disc + 0.2 * half, disc + 0.62 * half, 0.9 * middle, 0.15 * middle, 'side');
  up(-0.75 * half, -1.05 * half, 0.75 * middle, 0.2 * middle, 'sideDark');
  for (let i = 0; i < 4; i++) { const [c, s] = circle(i + 0.5, 4), end = inside + 0.2 * wall; m.bar([0.6 * middle * c, 0.6 * middle * s, -0.45 * half], [end * c, end * s, -0.45 * half], 0.09 * half, 'metal'); }
  const chord = Math.min(0.34 * bladeM, 2.4 * bladeM / blades), turn = reverse ? -1 : 1;
  for (let blade = 0; blade < blades; blade++) {
    const [c, s] = circle(blade, blades, 0.2), way = [c, s, 0], across = [-s * turn, c * turn, 0];
    // Broad and twisted: flatter at its tip.
    const part = along => {
      const lean = 0.8 - 0.45 * along, rise = Math.sin(lean), flat = Math.cos(lean), wide = chord * (0.4 + 0.12 * along), thick = 0.018 * bladeM * (1 - 0.6 * along);
      return [sum([way, 0.85 * middle + along * (bladeM - 0.85 * middle)], [UP, disc]), sum([across, flat * wide], [UP, rise * wide]), sum([UP, flat * thick], [across, -rise * thick])];
    };
    for (let k = 0; k < 3; k++) {
      const [a, edgeA, upA] = part(k / 3), [b, edgeB, upB] = part((k + 1) / 3);
      for (const e of SIDES) for (const u of SIDES) m.facing(sum([a, 1], [edgeA, e]), sum([b, 1], [edgeB, e]), sum([b, 1], [upB, u]), sum([a, 1], [upA, u]), sum([edgeA, 0.02 * e], [upA, u]), k === 2 ? 'canvas' : 'metal');
    }
  }
  // What tilts it, where the stub of the wing ends.
  const inner = -left * round;
  drum(m, 0, 0, inner - left * 0.02, inner + left * 0.9 * wall, 0.42 * half, 'metal', 'sideDark');
  between(m, -0.2 * round, 0.2 * round, inner, inner + left * 0.5 * wall, -0.5 * half, 0.5 * half, 'side');
}

/**
 * A wing that beats, as it goes up: a shoulder on the back of the body, an arm to a joint, and beyond it a long blade of thin skin between a
 * spar at the front and ribs. `sweep` is how far ahead its tip is for each metre out, and `rise` how steeply it goes up.
 */
export function beatingWing(m, root, span, chordM, sweep, rise, left) {
  const [hx, hy, hz] = mul(root, 0.5), thick = 0.011 * span + 0.012, elbow = 0.2, stretches = 14;
  m.box([-hx, -hy, -hz], [hx, hy, 0.35 * hz], 'sideDark', { front: 0.25 * hx, back: 0.25 * hx, sides: 0.1 * hy }).round([-0.8 * hx, 0, 0.45 * hz], [0.8 * hx, 0, 0.45 * hz], 0.36 * hz, 0.36 * hz, 'metal', 'sideDark');
  for (const x of [-0.62, 0.62]) m.round([(x - 0.12) * hx, 0, 0.45 * hz], [(x + 0.12) * hx, 0, 0.45 * hz], 0.52 * hz, 0.52 * hz, 'side');
  // Straight as far as the joint, and bent down a little beyond it.
  const at = along => [sweep * span * along, left * span * along, 0.45 * hz + span * (rise * along - 0.55 * rise * Math.max(0, along - elbow) ** 2)];
  const chord = along => chordM * (0.28 + 0.72 * Math.sin(Math.PI * Math.min(1, 0.12 + 0.62 * (along - elbow) / (1 - elbow))));
  const joint = at(elbow), wide = chord(elbow), fore = 0.3 * hx, off = (p, x) => [p[0] + x, p[1], p[2]];
  m.round(off(at(0.01), fore), off(joint, 0.3 * fore), 1.9 * thick, 1.4 * thick, 'sideDark').round(off(at(0.01), -1.6 * fore), off(joint, -0.45 * wide), 1.1 * thick, 0.9 * thick, 'metal')
    .round(off(joint, -0.55 * wide), off(joint, 0.18 * wide + thick), 1.7 * thick, 1.7 * thick, 'metal', 'sideDark', 14);
  // A quarter of the blade is before the line that it turns about, where the spar is. It is arched, so that it holds air.
  const on = (along, back) => { const c = chord(along); return add(at(along), [(0.22 - back) * c, 0, 0.09 * c * Math.sin(Math.PI * back) - 0.1 * c * back]); }, along = k => elbow + (1 - elbow) * k / stretches;
  for (let k = 0; k < stretches; k++) {
    const a = along(k), b = along(k + 1);
    for (let i = 0; i < 4; i++) for (const up of SIDES) {
      const skin = [0, 0, up * 0.12 * thick];
      m.facing(add(on(a, i / 4), skin), add(on(b, i / 4), skin), add(on(b, (i + 1) / 4), skin), add(on(a, (i + 1) / 4), skin), skin, k === stretches - 1 ? 'side' : 'canvas');
    }
    m.round(on(a, 0.05), on(b, 0.05), thick * (1.25 - 0.9 * k / stretches), thick * (1.25 - 0.9 * (k + 1) / stretches), 'sideDark', 'sideDark', 8).bar(on(a, 1), on(b, 1), 0.22 * thick, 'sideDark');
    // Two veins that run out along it.
    for (const back of [0.35, 0.65]) m.bar(on(a, back), on(b, back), 0.26 * thick, 'dark');
  }
  for (let k = 0; k <= stretches; k++) for (let i = 0; i < 4; i++) m.bar(on(along(k), 0.05 + 0.95 * i / 4), on(along(k), 0.05 + 0.95 * (i + 1) / 4), 0.36 * thick, 'sideDark');
}

/** The small rotor on the left side of a tail boom, whose blades go round in the plane of the boom. */
export function tailRotor(m, radius) {
  drum(m, 0, 0, -0.12, 0.03, 0.13 * radius, 'sideDark');
  drum(m, 0, 0, 0.03, 0.07, 0.09 * radius, 'metal');
  const thin = 0.012 * radius + 0.003;
  for (let i = 0; i < 4; i++) {
    const [c, s] = circle(i, 4, 0.35), way = [c, 0, s], across = [-s, 0, c], at = (out, edge, side) => sum([way, out * radius], [across, edge * 0.1 * radius], [[0, 1, 0], side * thin]);
    for (const [from, to, paint] of [[0.08, 0.86, 'dark'], [0.86, 1, 'canvas']])
      for (const side of SIDES)
        m.facing(at(from, -1, side), at(to, -1, side), at(to, 1, side), at(from, 1, side), [0, side, 0], paint).facing(at(from, side, -1), at(to, side, -1), at(to, side, 1), at(from, side, 1), mul(across, side), paint);
    m.facing(at(1, -1, -1), at(1, 1, -1), at(1, 1, 1), at(1, -1, 1), way, 'canvas');
  }
}

/** The ball under the chin of an aircraft that its optics look out of, or the dome of a radar. */
export function chin(m, ball, round, thermal, radar) {
  const at = z => add(ball, [0, 0, z * round]), rings = 8;
  m.round(at(0.35), at(1.6), 0.95 * round, 1.15 * round, 'sideDark', 'sideDark', 20);
  for (let i = 0; i < rings; i++) {
    const [low, high] = [i, i + 1].map(k => Math.PI * (k / rings - 0.5)), r = turn => Math.max(0.02, Math.cos(turn)) * round;
    m.round(at(Math.sin(low)), at(Math.sin(high)), r(low), r(high), radar ? 'canvas' : 'sideDark', undefined, 20);
  }
  if (radar) return;
  // The eyes look ahead and a little down.
  const way = norm([1, 0, -0.25]), lens = (thermal ? 0.32 : 0.5) * round;
  for (const side of thermal ? SIDES : [0]) {
    const eye = add(ball, [0, side * 0.42 * round, 0]), out = k => sum([eye, 1], [way, k * round]);
    m.round(out(0.7), out(1.04), 1.2 * lens, 1.2 * lens, 'dark').round(out(1), out(1.06), lens, lens, side > 0 ? 'lens' : 'glass');
  }
}

/** Which of its neighbours of the same kind turn the other way: every second one round their middle. */
export function turnsBack(part, same) {
  const centre = p => mix(p.Min, p.Max, 0.5), all = same.map(p => [p, centre(p)]), middle = mul(all.reduce((s, [, at]) => add(s, at), [0, 0, 0]), 1 / all.length);
  const angle = at => +Math.atan2(at[1] - middle[1], at[0] - middle[0]).toFixed(2);
  return all.sort(([, a], [, b]) => angle(a) - angle(b)).findIndex(([p]) => p.Slot === part.Slot) % 2 === 1;
}

/**
 * A spice processor (GroundModel3D.MakeSpiceProcessor). In the hull: a hopper, the drum that the sand is roasted in, two separators and a bin. Over the roof, from and to
 * which `roof` goes: two hoppers, the stacks of the separators and the ducts between them.
 */
export function spiceProcessor(m, [sx, sy, sz], roof) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], floor = -0.94 * hz, thick = 0.05 * sy, r = 0.42 * hy;
  m.box([-hx, -hy, -hz], [hx, hy, floor], 'dark');
  for (const side of SIDES) {
    const y = side * 0.95 * hy;
    for (const x of [-0.97 * hx, 0.97 * hx]) m.bar([x, y, floor], [x, y, 0.98 * hz], 0.5 * thick, 'sideDark');
    m.bar([-0.97 * hx, y, 0.96 * hz], [0.97 * hx, y, 0.96 * hz], 0.5 * thick, 'sideDark');
  }
  m.box([0.52 * hx, -0.35 * hy, 0.1 * hz], [0.72 * hx, 0.35 * hy, 0.9 * hz], 'side', { front: -0.2 * hx, back: -0.3 * hx, sides: -0.45 * hy, top: 'dark' })
    .bar([0.62 * hx, 0, 0.12 * hz], [0.55 * hx, 0, -0.35 * hz], 2 * thick, 'sideDark');
  const into = [0.78 * hx, 0, -0.4 * hz], outOf = [-0.25 * hx, 0, -0.5 * hz];
  m.round(into, outOf, r, r, 'side', 'dark', 24);
  for (const share of [0.12, 0.5, 0.88]) {
    const [x, , z] = mix(into, outOf, share);
    m.round([x + 0.03 * hx, 0, z], [x - 0.03 * hx, 0, z], 1.12 * r, 1.12 * r, 'metal', undefined, 24);
    for (const side of SIDES) m.box([x - 0.05 * hx, side * 0.8 * r - thick, floor], [x + 0.05 * hx, side * 0.8 * r + thick, z - 0.6 * r], 'sideDark');
  }
  m.box([0.1 * hx, 0.62 * hy, floor], [0.5 * hx, 0.92 * hy, -0.5 * hz], 'metal');
  for (const side of SIDES) {
    const at = z => [-0.62 * hx, side * 0.48 * hy, z * hz];
    m.round(at(-0.55), at(-0.05), 0.12 * hy, 0.4 * hy, 'metal', undefined, 20).round(at(-0.05), at(0.9), 0.4 * hy, 0.4 * hy, 'metal', 'sideDark')
      .bar([-0.2 * hx, side * 0.4 * r, -0.3 * hz], [-0.45 * hx, side * 0.48 * hy, 0.55 * hz], 1.3 * thick, 'sideDark');
  }
  m.box([-0.9 * hx, -0.7 * hy, floor], [-0.35 * hx, 0.7 * hy, -0.58 * hz], 'canvas');
  if (!roof) return;

  const [from, to] = roof, high = to - from, lid = from + 0.62 * high, pipe = 0.13 * high, duct = from + 0.38 * high;
  for (const side of SIDES) {
    const y = side * 0.45 * hy, wide = 0.2 * hy, stack = share => [-0.62 * hx, side * 0.48 * hy, from + share * high];
    m.box([0.42 * hx, y - wide, from - 0.02], [0.72 * hx, y + wide, lid], 'side', { front: -0.2 * hx, back: -0.2 * hx, sides: -0.2 * hy })
      .box([0.2 * hx, y - 0.43 * hy, lid], [0.94 * hx, y + 0.43 * hy, lid + 0.06 * high], 'sideDark').box([0.25 * hx, y - 0.37 * hy, lid], [0.89 * hx, y + 0.37 * hy, lid + 0.065 * high], 'dark');
    m.round(stack(-0.02), stack(0.55), 0.36 * hy, 0.36 * hy, 'metal', 'sideDark').round(stack(0.55), stack(0.75), 0.36 * hy, 0.16 * hy, 'metal', undefined, 20)
      .round(stack(0.7), stack(0.92), 0.13 * hy, 0.13 * hy, 'sideDark').round(stack(0.92), stack(1), 0.2 * hy, 0.2 * hy, 'dark')
      .round([-0.5 * hx, y, duct], [0.36 * hx, y, duct], pipe, pipe, 'sideDark');
    for (const x of [-0.2, 0.1]) m.round([(x - 0.02) * hx, y, duct], [(x + 0.02) * hx, y, duct], 1.25 * pipe, 1.25 * pipe, 'metal');
  }
  m.round([-0.62 * hx, -0.3 * hy, from + 0.3 * high], [-0.62 * hx, 0.3 * hy, from + 0.3 * high], 1.2 * pipe, 1.2 * pipe, 'sideDark');
}

/** How far the head of a harvester is from the hull (GroundDesignPreview.HeadGapM). */
const HEAD_GAP = 0.3;

/**
 * The head of a harvester: a drum across the way ahead with rows of teeth, in a hood between two cheeks, a blade that scrapes up what is left,
 * and the throat and two lifting arms to the hull. `ahead` is 1 in front of the hull and -1 behind it.
 */
export function harvesterHead(m, [sx, sy, sz], ahead) {
  const AROUND = 9, [hx, hy, hz] = [sx / 2, sy / 2, sz / 2];
  // A head behind the hull is the same one, turned round.
  if (ahead < 0) m.turn = ([x, y, z]) => [-x, -y, z];
  const tip = 0.4 * sz, r = 0.74 * tip, x = hx - tip, z = -hz + tip, wide = hy - 0.035 * sy, rows = Math.max(6, Math.round(wide / 0.22));
  const round = (angle, radius, y) => [x + radius * Math.cos(angle), y, z + radius * Math.sin(angle)];
  m.round([x, -wide, z], [x, wide, z], r, r, 'sideDark', 'dark', 24);
  for (let row = 0; row < rows; row++)
    for (let i = 0; i < AROUND; i++)
      for (const side of SIDES) {
        const angle = (i + 2.2 * row / rows) * TURN / AROUND, y = side * (row + 0.5) * wide / rows;
        m.bar(round(angle, 0.95 * r, y), round(angle - 0.1, 0.88 * tip, y), 0.36 * wide / rows, 'side').bar(round(angle - 0.08, 0.86 * tip, y), round(angle - 0.2, tip, y), 0.16 * wide / rows, 'metal');
      }

  // The hood, from high in front of the drum to the throat behind it: dark inside, since it is open in front.
  const over = 1.1 * tip, rear = -hx, top = hz - 0.02 * sz, heel = x - 1.05 * over;
  const hood = [[x + 0.62 * over, z + 0.86 * over], [x, top], [x - 0.9 * over, top], [rear, 0.55 * hz], [rear, -0.55 * hz], [heel, -0.96 * hz]];
  for (let i = 0; i + 1 < hood.length; i++) {
    const a = hood[i], b = hood[i + 1], out = norm([b[1] - a[1], 0, a[0] - b[0]]);
    for (const [off, way, paint] of [[0.03, out, 'side'], [0, mul(out, -1), 'dark']]) {
      const at = (p, y) => sum([[p[0], y, p[1]], 1], [out, off]);
      m.facing(at(a, -wide), at(b, -wide), at(b, wide), at(a, wide), way, paint);
    }
    if (i < 3) for (const y of [-0.5, 0, 0.5]) m.bar([a[0], y * wide, a[1] + 0.03], [b[0], y * wide, b[1] + 0.03], 0.05, 'sideDark');
  }
  m.bar([hood[0][0], -wide, hood[0][1]], [hood[0][0], wide, hood[0][1]], 0.05, 'metal');

  // The cheeks, with the drive of the drum outside them, and the lamps on the hood.
  const edge = [[x + 0.5 * tip, -0.97 * hz], [x + 0.86 * tip, z], ...hood].flat(), elbow = [x - 1.15 * tip, 0.45 * hz];
  for (const side of SIDES) {
    const outer = side * hy, lamp = side * 0.72 * wide;
    m.prism([0, 0, 0], [0, 1, 0], [1, 0, 0], [0, 0, 1], edge, Math.min(side * wide, outer), Math.max(side * wide, outer), 'side');
    drum(m, x, z, outer, outer + side * 0.07, 0.5 * r, 'sideDark');
    drum(m, x, z, outer, outer + side * 0.12, 0.24 * r, 'metal');
    drum(m, ...elbow, outer, outer + side * 0.12, 0.28 * r, 'metal');
    m.bar([x, outer + side * 0.04, z], [elbow[0], outer + side * 0.04, elbow[1]], 0.07, 'sideDark');
    m.box([x - 0.12, lamp - 0.1, top], [x + 0.06, lamp + 0.1, top + 0.16], 'sideDark').box([x + 0.06, lamp - 0.08, top + 0.02], [x + 0.08, lamp + 0.08, top + 0.14], 'lamp');
  }

  // The blade behind the drum, its teeth a little way in the ground.
  const lip = x - 0.35 * tip, teeth = Math.max(5, Math.round(sy / 0.35));
  m.box([heel, -wide, -hz], [lip, wide, -hz + 0.05 * sz], 'metal', { front: 0.15 * tip });
  for (let i = 0; i < teeth; i++) {
    const y = ((i + 0.5) / teeth * 2 - 1) * 0.96 * wide;
    m.bar([lip - 0.1 * tip, y, -hz + 0.03 * sz], [lip + 0.22 * tip, y, -hz - 0.03], 0.045, 'metal');
  }

  // The throat and the arms, to a little way into the hull, whose front can lean back.
  const into = rear - HEAD_GAP - 0.35, throat = 0.42 * wide;
  m.box([rear - 0.3 * HEAD_GAP, -1.25 * throat, -0.5 * hz], [rear + 0.02, 1.25 * throat, 0.5 * hz], 'sideDark').box([into, -throat, -0.4 * hz], [rear, throat, 0.4 * hz], 'dark');
  for (const side of SIDES) {
    const y = side * 0.72 * wide;
    m.box([rear - 0.05, y - 0.16, -0.35 * hz], [rear + 0.06, y + 0.16, 0.45 * hz], 'sideDark').bar([rear, y, -0.15 * hz], [into, y, -0.15 * hz], 0.1, 'side').bar([rear, y, 0.3 * hz], [into, y, 0.3 * hz], 0.055, 'metal');
  }
  m.turn = null;
}
