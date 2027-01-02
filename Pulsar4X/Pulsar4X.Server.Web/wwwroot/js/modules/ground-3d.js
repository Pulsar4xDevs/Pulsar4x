// The ground unit designer's 3D view: the armour, and the figures of what is on and in it. The server gives the hull, the place of each
// part and what it is (Web3dPreview.cs); the figures are the desktop's own (GroundModel3D and GroundPartShape), made here with
// webgl-engine.js: guns, launchers, racks and engines by their templates, tracks, wheels, wings, rotors, thrusters, crew and stores.
//
// A figure has its middle at 0, X ahead, Y left and Z up, in metres. What is on one side is made for it: left is 1 there and -1 on the right.

import { Mesh, Viewer3d, sizeText, add, sub, mul, dot, cross, norm, mix, sum, clamp } from './webgl-engine.js';
import { skin } from './ship-3d.js';
import { SIDES, beatingWing, between, chin, circle, drum, fanPod, footLong, harvesterHead, legs, screw, skirt, spiceProcessor, tailRotor, thrustFan, trimVane, turnsBack, vehicleDeck, waterjet } from './ground-movers-3d.js';

const TURN = 2 * Math.PI;

const OLIVE = [0.47, 0.52, 0.40];
/** What the figures are painted with, round the colour of their own (`side`). The fourth number of a colour makes it glow. */
const paints = side => ({
  side, sideDark: mul(side, 0.62), dark: [0.13, 0.13, 0.14], metal: [0.36, 0.37, 0.39], barrel: [0.25, 0.26, 0.27], canvas: mix([0.62, 0.57, 0.42], side, 0.2), skin: [0.72, 0.56, 0.44],
  glass: [0.20, 0.32, 0.38], lens: [1, 0.16, 0.16, 0.6], burnt: [0.11, 0.095, 0.09], glow: [1, 0.42, 0.08, 0.9], flame: [1, 0.80, 0.42, 1],
  lamp: [0.94, 0.92, 0.80], keel: [0.36, 0.14, 0.12], brass: [0.66, 0.50, 0.24], rubber: [0.19, 0.19, 0.20],
});

/** What the parts are for, each with a colour, so that they are told apart in the cutaway. */
const KINDS = {
  Gun: ['Weapons', [0.62, 0.36, 0.33]],
  Ammunition: ['Ammunition', [0.64, 0.42, 0.60]],
  Engine: ['Engine', [0.72, 0.47, 0.25]],
  FuelTank: ['Fuel', [0.66, 0.60, 0.30]],
  PowerSupply: ['Power supply', [0.80, 0.68, 0.30]],
  Crew: ['Crew', [0.38, 0.50, 0.68]],
  RunningGear: ['Running gear', OLIVE],
  Lift: ['Wings and rotors', OLIVE],
  Propulsion: ['Propulsion', OLIVE],
  Cargo: ['Seats and cargo', [0.42, 0.56, 0.48]],
  Sensor: ['Sensors', [0.35, 0.60, 0.62]],
  Equipment: ['Equipment', [0.58, 0.54, 0.38]],
  Power: ['Power pack and actuators', [0.80, 0.68, 0.30]],
  Vital: ['Vital organs', [0.86, 0.30, 0.30]],
  WeaponArm: ['Arms', [0.80, 0.62, 0.48]],
  Mobility: ['Legs', [0.70, 0.55, 0.45]],
  Minor: ['Body', [0.76, 0.52, 0.45]],
};
const kindOf = category => KINDS[category] ? category : 'Equipment';

// ---- What a designed weapon or engine looks like (GroundPartShape) ----

/** null for a template of a mod that is none of the known weapons and engines. */
function shapeOf(ground, templates) {
  const own = templates.parts.get(ground.Component), template = templates.get(ground.Template || own?.Fitting);
  if (!template) return null;
  const defaults = Object.fromEntries(template.Properties.map(p => [p.Id, p.Default]));
  const has = id => id in defaults, value = id => ground.Values?.[id] ?? defaults[id] ?? 0;
  const carried = !ground.Size?.some(m => m), body = carried ? [0, 0, 0] : ground.Size;
  // A fuel tank and a power supply are adjusted on the unit, and have no design of their own.
  if (template.Kind === 'Engine' || template.Kind === 'Fitting' && (has('Source') || has('ForOthers'))) return carried ? null : engineShape(has, value, body, own?.NeedsPower);
  if (template.Kind !== 'Weapon') return null;
  if (has('CalibreMm') && has('BarrelCalibres')) return gunShape(value, Math.max(1, Math.trunc(value('Barrels'))), has('Burst'), carried, body);
  if (has('ApertureMm')) {
    const lens = value('ApertureMm') / 1000, energy = Math.log10(Math.max(10, value('PulseKJ')) / 10), reserve = value('Reserve');
    return { form: 'laser', carried, barrel: (carried ? 0.05 : 0.25) + 0.8 * lens, thick: 1.2 * lens, lens, feed: 'pack', number: 1, optic: carried ? 'iron' : null,
      body: carried ? [0.3 + 1.2 * lens + 0.06 * energy, 0.04 + 0.6 * lens, 0.05 + 0.8 * lens] : body, feedSize: [0.1 + 0.015 * reserve, 0.07, 0.07 + 0.01 * reserve] };
  }
  if (has('BoreMm') && has('RailM')) {
    const bore = value('BoreMm') / 1000;
    return { form: 'railgun', carried, barrel: long(value('RailM'), carried), thick: 0.012 + 0.8 * bore, gap: 0.006 + bore, feed: 'capacitors', capacitors: clamp(Math.trunc(value('Reserve')), 1, 6) + 1, number: 1,
      optic: carried ? 'iron' : null, body: carried ? [0.32 + 8 * bore, 0.05 + 1.5 * bore, 0.07 + 2.5 * bore] : body, feedSize: [0.024, 0.024, 0.07] };
  }
  const munitions = (form, across, metres, fins, number, most = 6) => ({ form, barrel: metres, thick: across, fins: fins * across, number: clamp(Math.trunc(number), 1, most), body });
  if (has('DiameterMm')) {
    const across = value('DiameterMm') / 1000, reach = 0.05 * value('RangeM') / 1000;
    if (carried) return { form: 'tube', carried, barrel: 8 * across + 0.2 + reach, thick: 1.25 * across, number: 1, body: [0.3, 0.06, 0.09], optic: 'scope' };
    return has('Tubes') ? munitions('launcher', across, 9 * across + 0.1 + reach, 2.6, value('Tubes')) : munitions('rack', across, 9 * across + reach, 2.8, value('PerAttack'));
  }
  if (carried) return null;
  if (has('MissileKg')) { const third = Math.cbrt(value('MissileKg') / 95); return munitions(value('Mount') === 1 ? 'rack' : 'launcher', 0.16 * third, 2.8 * third, 3.2, value('Salvo')); }
  if (has('BombKg')) { const third = Math.cbrt(value('BombKg') / 125); return munitions('rack', 0.23 * third, 1.5 * third, 1.7, value('PerAttack')); }
  if (has('CalibreMm') && has('PerAttack')) return munitions('pod', value('CalibreMm') / 1000, 0.02 * value('CalibreMm'), 1, value('PerAttack') / 2, 19);
  return null;
}

/** A length that stays in proportion to the rest of the weapon. */
const long = (metres, carried) => carried ? clamp(metres, 0.12, 2) : clamp(metres, 0.3, 9);

function gunShape(value, number, belt, carried, body) {
  const bore = value('CalibreMm') / 1000, thick = 0.008 + 1.7 * bore, loading = Math.trunc(value('Loading'));
  const feed = belt || loading === 2 ? 'belt' : loading === 1 ? 'magazine' : null;
  const size = carried ? [0.2 + 6 * bore, 0.03 + 1.3 * bore, 0.05 + 1.6 * bore] : body;
  return {
    form: 'gun', carried, number, bore, thick, barrel: long(bore * value('BarrelCalibres'), carried), body: size, feed, indirect: value('Indirect') !== 0,
    // From the middle of a ring of barrels to the middle of one; two in a vehicle are side by side.
    ring: number < 2 ? 0 : number === 2 && !carried ? 0.25 * size[1] : 0.55 * thick / Math.sin(Math.PI / number),
    feedSize: feed === 'magazine' ? [0.03 + 6 * bore, 0.014 + 1.3 * bore, 0.1 + 6 * bore] : [0.1 + 8 * bore, 0.07 + 6 * bore, 0.1 + 6 * bore],
    bolt: carried && loading === 0 && !belt,
    optic: carried ? ['iron', 'dot', 'scope', 'ballistic'][Math.trunc(value('Optics'))] ?? 'iron' : null,
    support: carried ? [null, 'bipod', 'tripod'][Math.trunc(value('Support'))] : null,
  };
}

function engineShape(has, value, body, electric) {
  const power = value('PowerKw');
  const form = has('PowerKw') && has('ExchangerPercent') ? 'turbine' : has('PowerKw') && has('Source') ? (value('Source') ? 'reactor' : 'fuelcell') : has('PowerKw') ? (electric ? 'motor' : 'piston')
    : has('ForOthers') ? 'fueltank' : has('BypassPercent') ? 'jet' : has('ShaftKw') ? 'turboshaft' : has('ThrustKn') ? 'pumps' : null;
  if (!form) return null;
  return {
    form, body, wide: clamp(value('ExchangerPercent') + value('BypassPercent'), 0, 100) / 100, cased: value('Casing') >= 1.5,
    // Cylinders in each of two rows, or cells.
    number: form === 'piston' ? clamp(Math.trunc(power / 90), 2, 8) : form === 'fuelcell' ? clamp(Math.trunc(power / 60), 2, 8) : 1,
  };
}

// ---- Weapons that a soldier carries ----

/** With the back of its body over 0 and what it stands on at the ground. Gives where its muzzle is. */
function carriedWeapon(m, s) {
  const [bx, by, bz] = s.body, axis = Math.max(bz / 2 + Math.max(0.13, s.feed ? s.feedSize[2] : 0) + 0.03, s.support === 'tripod' ? 0.42 : 0.3), top = axis + bz / 2, foot = axis - bz / 2;
  m.box([0, -by / 2, foot], [bx, by / 2, top], 'side', { back: 0.02, sides: 0.15 * by })
    .box([-0.2, -0.016, axis - 0.035], [0, 0.016, axis + 0.012], 'sideDark').box([-0.27, -0.02, axis - 0.115], [-0.17, 0.02, axis + 0.018], 'sideDark').box([-0.285, -0.022, axis - 0.12], [-0.27, 0.022, axis + 0.022], 'dark')
    .bar([0.06, 0, foot + 0.01], [0.025, 0, foot - 0.1], 0.016, 'dark');
  barrelOf(m, s, [bx, 0, axis]);
  if (s.form === 'gun') {
    const guard = Math.min(0.45 * s.barrel, 0.35), half = s.thick / 2 + 0.01;
    m.box([bx, -half, axis - half - 0.008], [bx + guard, half, axis + (s.bolt ? 0 : half)], 'sideDark');
  }
  if (s.bolt) {
    const bolt = 0.36 * bx, side = -by / 2;
    m.bar([bolt, side, axis + 0.01], [bolt, side - 0.05, axis - 0.01], 0.006, 'metal').box([bolt - 0.011, side - 0.066, axis - 0.022], [bolt + 0.011, side - 0.044, axis], 'dark');
  }
  feedOf(m, s, [0.68 * bx, 0, foot]);
  sightOf(m, s, top, axis);
  legsOf(m, s, axis);
  return [bx + s.barrel, 0, axis];
}

/** The barrel, the rails or the tube with the lens, ahead from a point. */
function barrelOf(m, s, from) {
  const half = s.thick / 2, at = (x, y = 0, z = 0) => add(from, [x, y, z]), end = s.barrel;
  if (s.form === 'laser') m.round(at(0), at(end), half, half, 'dark').round(at(end - 0.02), at(end + 0.06 * s.lens), s.lens / 2, s.lens / 2, 'lens');
  else if (s.form === 'gun' && s.number > 1) {
    for (let i = 0; i < s.number; i++) { const [y, z] = circle(i, s.number); m.round(at(0, y * s.ring, z * s.ring), at(end, y * s.ring, z * s.ring), half, half, 'metal'); }
    m.round(at(0.8 * end), at(0.84 * end), s.ring + half, s.ring + half, 'dark');
  } else if (s.form === 'gun') m.round(at(0), at(end), half, half, 'metal').round(at(end - Math.min(0.12 * end, 5 * s.thick)), at(end + 0.1 * half), 1.4 * half, 1.4 * half, 'dark');
  else if (s.form === 'tube') {
    // It goes back over the shoulder as far as ahead of it. A cap on each end.
    const over = s.body[2] / 2 + half, r = 1.12 * half;
    m.round(at(-0.5 * end, 0, over), at(0.5 * end, 0, over), half, half, 'side');
    for (const side of SIDES) m.round(at(side * 0.5 * end - 0.03, 0, over), at(side * 0.5 * end + 0.03, 0, over), r, r, 'dark');
  } else {
    const rail = s.gap / 2 + half, clamps = clamp(Math.trunc(end / (12 * s.thick)), 3, 8);
    for (const side of SIDES) m.bar(at(0, 0, side * rail), at(end, 0, side * rail), half, 'metal');
    for (let i = 1; i <= clamps; i++) {
      const x = end * i / clamps - s.thick;
      m.box(at(x - half, -0.8 * s.thick, -rail - 0.75 * s.thick), at(x + half, 0.8 * s.thick, rail + 0.75 * s.thick), 'sideDark');
    }
  }
}

/** What feeds it, under a point of its body. */
function feedOf(m, s, at) {
  if (!s.feed) return;
  const [x, y, z] = s.feedSize, min = sub(at, [x / 2, y / 2, z]), max = add(at, [x / 2, y / 2, 0.01]);
  if (s.feed === 'magazine') m.box(min, max, 'dark');
  else if (s.feed === 'pack') m.box(min, max, 'metal').box(add(min, [0.2 * x, -0.004, 0.35 * z]), sub(max, [0.2 * x, -0.004, 0.35 * z]), 'glass');
  else if (s.feed === 'belt') {
    const high = s.body[2], side = s.body[1] / 2 + 0.1 * high;
    m.box(min, max, 'sideDark', { top: 'dark' });
    for (let i = 0; i < 4; i++) m.box(add(at, [-0.3 * x, -side, 0.14 * i * high]), add(at, [0.3 * x, side, (0.14 * i + 0.07) * high]), 'metal');
  } else for (let i = 0; i < s.capacitors; i++) {
    const foot = add(at, [0.6 * s.body[0] * ((i + 0.5) / s.capacitors - 0.5), 0, 0]);
    m.round(foot, sub(foot, [0, 0, z]), x / 2, x / 2, i % 2 ? 'canvas' : 'metal');
  }
}

function sightOf(m, s, top, axis) {
  if (!s.optic) return;
  const middle = 0.5 * s.body[0];
  if (s.optic === 'iron') {
    const front = s.form === 'laser' ? s.body[0] - 0.03 : s.body[0] + 0.8 * s.barrel;
    m.box([0.03, -0.012, top - 0.004], [0.05, 0.012, top + 0.02], 'dark').box([front - 0.006, -0.004, axis], [front + 0.006, 0.004, top + 0.02], 'dark');
    return;
  }
  if (s.optic === 'dot') {
    m.box([middle - 0.03, -0.014, top - 0.004], [middle + 0.03, 0.014, top + 0.014], 'dark').box([middle - 0.025, -0.02, top + 0.014], [middle + 0.025, 0.02, top + 0.056], 'dark')
      .box([middle - 0.027, -0.014, top + 0.02], [middle + 0.027, 0.014, top + 0.05], 'glass').box([middle - 0.029, -0.003, top + 0.032], [middle + 0.029, 0.003, top + 0.038], 'lens');
    return;
  }
  const ballistic = s.optic === 'ballistic', eye = top + (ballistic ? 0.052 : 0.04), apart = ballistic ? 0.08 : 0.05;
  for (const side of SIDES) m.box([middle + side * apart - 0.01, -0.01, top - 0.004], [middle + side * apart + 0.01, 0.01, eye], 'metal');
  const tubes = ballistic ? [[-0.16, 0.19, 0.02], [-0.17, -0.11, 0.025], [0.08, 0.2, 0.032], [-0.172, 0.202, 0.018, 'glass']] : [[-0.12, 0.12, 0.013], [-0.13, -0.08, 0.018], [0.07, 0.15, 0.021], [-0.132, 0.152, 0.012, 'glass']];
  for (const [from, to, r, paint] of tubes) m.round([middle + from, 0, eye], [middle + to, 0, eye], r, r, paint ?? 'dark');
  if (ballistic) m.box([middle - 0.08, -0.034, eye - 0.01], [middle + 0.05, 0.034, eye + 0.045], 'sideDark', { front: 0.02, back: 0.01, sides: 0.006 }).box([middle + 0.04, -0.026, eye + 0.008], [middle + 0.052, -0.006, eye + 0.028], 'lens');
  else m.box([middle - 0.012, -0.012, eye], [middle + 0.012, 0.012, eye + 0.028], 'metal');
}

function legsOf(m, s, axis) {
  if (!s.support) return;
  const tripod = s.support === 'tripod', half = tripod ? 0.012 : 0.007, at = s.body[0] + (tripod ? 0.06 : Math.min(0.6 * s.barrel, 0.5)), high = axis - s.thick / 2 - 0.01;
  const leg = (x, y) => m.bar([at, 0, high], [x, y, half], half, 'metal').box([x - 0.02, y - 0.014, 0], [x + 0.02, y + 0.014, 0.01], 'dark');
  m.box([at - 0.02, -0.02, high - 0.015], [at + 0.02, 0.02, axis], 'dark');
  for (const side of SIDES) leg(at + (tripod ? 0.2 : 0.03), side * (tripod ? 0.24 : 0.13));
  if (tripod) leg(at - 0.42, 0.2);
}

// ---- Weapons and engines of vehicles and aircraft, bare: what holds them is the vehicle ----

function mounted(m, s) {
  const half = mul(s.body, 0.5);
  ({ gun, laser, railgun, launcher, rack, pod, jet, turboshaft, pumps })[s.form]?.(m, s, half, muzzleOf(s));
  if (['piston', 'turbine', 'motor', 'fuelcell', 'reactor', 'fueltank'].includes(s.form)) groundEngine(m, s, half);
  if (s.cased) for (const side of SIDES) between(m, -0.55 * half[0], 0.55 * half[0], side * 0.94 * half[1], side * half[1], -0.8 * half[2], 0.55 * half[2], 'side');
}

/** A barrel begins in the breech, and is at least so long that it comes out of the armour before it. */
function muzzleOf({ form, body: [x, , z], barrel }) {
  return form === 'gun' ? Math.max(-0.14 * x + barrel, x / 2 + 0.45) : form === 'laser' ? x / 2 + barrel : form === 'railgun' ? Math.max(-0.1 * x + barrel, x / 2 + 0.2)
    : form === 'launcher' ? Math.max(-0.45 * x + barrel, 0.5 * x + 0.4 + 0.6 * z) : -0.5 * x + barrel;
}

/** A breech in a cradle with what takes up the recoil, the block that closes the armour in front, and the barrel. */
function gun(m, s, [hx, hy, hz], muzzle) {
  const long = 2 * hx, back = -hx, thick = s.thick / 2, breech = back + 0.36 * long, top = s.feed ? 0.35 * hz : 0.92 * hz, r = 0.19 * hz;
  m.box([back + 0.08 * long, -0.9 * hy, -0.9 * hz], [breech, 0.9 * hy, top], 'side', { sides: 0.12 * hy })
    .box([back, -0.55 * hy, -0.65 * hz], [back + 0.09 * long, 0.55 * hy, Math.min(0.65 * hz, top)], 'metal').bar([back + 0.04 * long, -0.5 * hy, 0], [back + 0.04 * long, -0.95 * hy, 0.25 * hz], 0.05 * hz, 'dark');
  if (s.feed) {
    const belt = s.feed === 'belt', from = back + 0.12 * long, wide = (belt ? 0.95 : 0.6) * hy;
    m.box([from, -wide, 0.33 * hz], [breech, wide, hz], belt ? 'sideDark' : 'dark');
    for (let i = 0; belt && i < 5; i++) m.box([from + 0.02 * long, 0.88 * hy, (-0.75 + 0.22 * i) * hz], [breech - 0.02 * long, hy, (-0.64 + 0.22 * i) * hz], 'metal');
  }
  m.box([breech, -0.7 * hy, -0.85 * hz], [0.88 * hx, 0.7 * hy, -0.6 * hz], 'sideDark');
  for (const side of SIDES) {
    between(m, breech, 0.88 * hx, side * 0.6 * hy, side * 0.75 * hy, -0.85 * hz, 0.05 * hz, 'sideDark');
    m.round([0.3 * hx, side * 0.72 * hy, 0], [0.3 * hx, side * hy, 0], 0.22 * hz, 0.22 * hz, 'metal').round([breech - 0.02 * hx, side * 0.42 * hy, 0.72 * hz], [0.92 * hx, side * 0.42 * hy, 0.72 * hz], r, r, 'metal', 'dark');
  }
  m.box([hx - 0.14 * long, -hy, -hz], [hx, hy, hz], 'side', { front: 0.07 * long, sides: 0.1 * hy });
  // The recoil of a howitzer needs more way: one cylinder over the barrel and one under it.
  if (s.indirect) for (const over of SIDES) { const z = over * (0.12 * hz + 1.9 * thick); m.round([0.98 * hx, 0, z], [hx + 0.4 * (muzzle - hx), 0, z], 0.8 * thick, 0.8 * thick, 'barrel', 'metal'); }
  const ring = (from, to, k, y, z, paint = 'barrel', ends = paint) => m.round([from, y, z], [to, y, z], k * thick, k * thick, paint, ends, 20);
  for (let i = 0; i < s.number; i++) {
    const [c, n] = circle(i, s.number), y = c * s.ring, z = n * s.ring, sleeve = Math.min(1.5 * thick, 0.6 * hz) / thick;
    ring(breech, hx + 0.02 * long, sleeve, y, z);
    m.round([hx, y, z], [muzzle, y, z], 1.2 * thick, thick, 'metal', 'dark', 20);
    if (s.bore < 0.05) { m.round([muzzle - 5 * thick, y, z], [muzzle, y, z], 1.15 * thick, 1.7 * thick, 'dark'); continue; }
    // The brake turns the gas aside between its two rings, and the swelling sucks it out of a long barrel.
    ring(muzzle - 1.6 * thick, muzzle, 1.65, y, z, 'barrel', 'dark');
    ring(muzzle - 5 * thick, muzzle - 3 * thick, 1.65, y, z, 'barrel', 'dark');
    const middle = hx + 0.55 * (muzzle - hx);
    if (s.bore >= 0.07 && !s.indirect && muzzle - hx > 30 * thick) ring(middle - 5 * thick, middle + 5 * thick, 1.55, y, z);
  }
  if (s.number > 2) for (const along of [0.45, 0.85]) { const x = hx + along * (muzzle - hx); m.round([x, 0, 0], [x + 0.03, 0, 0], s.ring + 1.3 * thick, s.ring + 1.3 * thick, 'dark'); }
  else if (s.number === 2) { const x = hx + 0.45 * (muzzle - hx); m.box([x, -s.ring, -0.5 * thick], [x + 0.04, s.ring, 0.5 * thick], 'dark'); }
}

function laser(m, s, [hx, hy, hz], muzzle) {
  const middle = -0.35 * hx, tube = s.thick / 2;
  m.box([-hx, -0.95 * hy, -0.95 * hz], [middle - 0.06 * hx, 0.95 * hy, 0.8 * hz], 'metal').box([-0.9 * hx, -hy, -0.3 * hz], [middle - 0.16 * hx, hy, 0.2 * hz], 'glass')
    .box([middle, -0.9 * hy, -0.9 * hz], [hx, 0.9 * hy, 0.8 * hz], 'side', { front: 0.1 * hx, sides: 0.2 * hy }).bar([middle - 0.1 * hx, 0, 0], [middle + 0.02 * hx, 0, 0], 0.6 * hz, 'dark');
  for (let i = 0; i < 7; i++) m.box([middle + (0.12 + 0.13 * i) * hx, -0.6 * hy, 0.7 * hz], [middle + (0.17 + 0.13 * i) * hx, 0.6 * hy, hz], 'sideDark');
  m.round([hx - 0.02, 0, 0], [muzzle, 0, 0], 0.85 * tube, tube, 'dark').round([muzzle - 0.06, 0, 0], [muzzle, 0, 0], 1.12 * tube, 1.12 * tube, 'sideDark')
    .round([muzzle - 0.02, 0, 0], [muzzle + 0.02 * s.lens + 0.002, 0, 0], s.lens / 2, s.lens / 2, 'lens');
}

function railgun(m, s, [hx, hy, hz], muzzle) {
  const breech = -0.2 * hx, room = (breech + hx) / s.capacitors, wide = Math.min(0.42 * room, 0.42 * hy);
  m.box([-hx, -0.95 * hy, -0.95 * hz], [breech, 0.95 * hy, 0.15 * hz], 'side').box([breech, -0.85 * hy, -0.95 * hz], [hx, 0.85 * hy, -0.6 * hz], 'sideDark').box([0.82 * hx, -hy, -hz], [hx, hy, hz], 'side', { front: 0.08 * hx });
  for (let i = 0; i < s.capacitors; i++)
    for (const side of SIDES) { const at = z => [-hx + (i + 0.5) * room, side * 0.48 * hy, z * hz]; m.round(at(0.1), at(0.95), wide, wide, i % 2 ? 'canvas' : 'metal', 'dark'); }
  barrelOf(m, s, [muzzle - s.barrel, 0, 0]);
}

/** A missile, bomb or rocket with its tail at a point. */
function munition(m, length, thick, fins, tail) {
  const half = thick / 2, fin = 0.7071 * fins / 2, at = (x, y = 0, z = 0) => add(tail, [x, y, z]);
  m.round(at(0.04 * length), at(length - 4 * half), half, half, 'side').round(at(length - 4 * half), at(length - 1.6 * half), half, 0.7 * half, 'sideDark')
    .round(at(length - 1.6 * half), at(length), 0.7 * half, 0.2 * half, 'metal').round(at(0), at(0.04 * length), 0.7 * half, 0.7 * half, 'dark');
  for (const y of SIDES)
    for (const z of SIDES) {
      const a = at(0.02 * length), b = at(0.2 * length), c = at(0.12 * length, y * fin, z * fin), d = at(0.02 * length, y * fin, z * fin), out = [0, -z, y], thin = mul(norm(out), 0.002);
      m.facing(add(a, thin), add(b, thin), add(c, thin), add(d, thin), out, 'sideDark').facing(sub(a, thin), sub(b, thin), sub(c, thin), sub(d, thin), mul(out, -1), 'sideDark');
    }
}

/** Tubes side by side and one over the other in a frame, each with the nose of its missile at the front. */
function launcher(m, s, [hx, hy, hz], front) {
  const across = s.number === 4 ? 2 : Math.min(3, s.number), over = Math.ceil(s.number / across), wide = 1.84 * hy / across, high = 1.6 * hz / over, tube = Math.min(0.47 * Math.min(wide, high), 0.8 * s.thick), back = -0.9 * hx;
  m.box([-hx, -hy, -hz], [hx, hy, -0.82 * hz], 'sideDark').box([-hx, -0.9 * hy, -0.82 * hz], [back, 0.9 * hy, 0.85 * hz], 'dark');
  for (const x of [-0.55 * hx, 0.6 * hx]) {
    for (const side of SIDES) between(m, x, x + 0.14 * hx, side * 0.92 * hy, side * hy, -0.82 * hz, hz, 'side');
    m.box([x, -0.92 * hy, 0.88 * hz], [x + 0.14 * hx, 0.92 * hy, hz], 'side');
  }
  for (let i = 0; i < s.number; i++) {
    const row = Math.floor(i / across), inRow = Math.min(across, s.number - row * across), y = (i % across - (inRow - 1) / 2) * wide, z = (row - (over - 1) / 2) * high + 0.03 * hz;
    m.round([back, y, z], [front - 0.8 * tube, y, z], tube, tube, 'side', 'dark').round([front - 0.9 * tube - 0.05, y, z], [front - 0.8 * tube + 0.004, y, z], 1.1 * tube, 1.1 * tube, 'sideDark', 'dark')
      .round([front - 0.8 * tube, y, z], [front, y, z], 0.62 * tube, 0.15 * tube, 'metal');
  }
}

/** A rack against the aircraft, a beam ahead from it, and under that what it lets go: never more than two side by side. */
function rack(m, s, [hx, hy, hz]) {
  const across = Math.min(2, s.number), apart = Math.max(1.25 * s.thick, 0.72 * s.fins), beam = -hx + 0.62 * s.barrel;
  m.box([-hx, -hy, 0], [hx, hy, hz], 'sideDark');
  for (let i = 0; i < s.number; i++) {
    const row = Math.floor(i / across), inRow = Math.min(across, s.number - row * across), y = (i % across - (inRow - 1) / 2) * apart, z = -Math.max(s.thick / 2, 0.36 * s.fins) - 0.015 - row * apart;
    munition(m, s.barrel, s.thick, s.fins, [-hx, y, z]);
    m.box([-hx + 0.25 * s.barrel, y - 0.03, z + 0.4 * s.thick], [beam, y + 0.03, row ? z + apart - 0.4 * s.thick : 0.6 * hz], 'dark');
  }
}

/** Two round pods with the noses of the rockets in front. */
function pod(m, s, [hx, hy, hz], muzzle) {
  const rocket = s.thick / 2, wide = s.number === 1 ? 1.5 * rocket : 1.25 * rocket * (1 + Math.sqrt(s.number)), back = -hx, front = muzzle - 1.5 * rocket;
  m.box([-hx, -hy, 0], [hx, hy, hz], 'sideDark');
  for (const side of SIDES) {
    const at = (x, y = 0, z = 0) => [x, side * 1.05 * wide + y, z - wide], neck = back + 0.12 * s.barrel;
    m.round(at(back), at(neck), 0.7 * wide, wide, 'sideDark', 'dark').round(at(neck), at(front), wide, wide, 'side', 'dark').round(at(front - 0.05), at(front + 0.003), 1.04 * wide, 1.04 * wide, 'sideDark', 'dark');
    for (let i = 0; i < s.number; i++) {
      // Like the seeds of a sunflower, which leaves the same room to each.
      const out = s.number === 1 ? 0 : (wide - 1.35 * rocket) * Math.sqrt((i + 0.3) / (s.number - 0.7)), y = out * Math.cos(2.39996 * i), z = out * Math.sin(2.39996 * i);
      m.round(at(front, y, z), at(muzzle, y, z), 0.8 * rocket, 0.2 * rocket, 'metal', 'metal', 8);
    }
  }
}

/** What drives a ground vehicle, or what that runs on, on a bed. */
function groundEngine(m, s, [hx, hy, hz]) {
  const room = 2 * hx, floor = -0.86 * hz, at = (along, y, z) => [-hx + along * room, y * hy, z * hz], small = Math.min(hy, hz);
  for (const side of SIDES) between(m, -hx, hx, side * 0.55 * hy, side * 0.75 * hy, -hz, floor, 'dark');
  if (s.form === 'fueltank') {
    // The tank with its straps and its cap.
    m.box(at(0, -1, -0.86), at(1, 1, 0.8), 'sideDark', { sides: 0.08 * hy });
    for (const along of [0.22, 0.7]) m.box(at(along, -1.005, -0.86), at(along + 0.05, 1.005, 0.83), 'metal', { sides: 0.08 * hy });
    m.round(at(0.5, 0.5, 0.8), at(0.5, 0.5, 0.95), 0.12 * Math.min(hx, hy), 0.12 * Math.min(hx, hy), 'metal');
  } else if (s.form === 'motor')
    m.round(at(0.05, 0, -0.1), at(0.88, 0, -0.1), 0.8 * small, 0.8 * small, 'metal', 'dark').round(at(0.88, 0, -0.1), at(1, 0, -0.1), 0.2 * hz, 0.2 * hz, 'dark').box(at(0.25, -0.4, 0.6), at(0.7, 0.4, 0.95), 'sideDark');
  else if (s.form === 'piston') {
    m.box(at(0.16, -0.5, -0.86), at(0.84, 0.5, 0.1), 'side').box(at(0.02, -0.35, -0.7), at(0.16, 0.35, 0.15), 'sideDark');
    for (const side of SIDES) {
      // A row of cylinders under its cover, and the pipe that takes the exhaust away.
      m.box(at(0.16, side < 0 ? -0.72 : 0.14, 0.1), at(0.84, side < 0 ? -0.14 : 0.72, 0.45), 'sideDark');
      const r = Math.min(0.27 * room / s.number, 0.22 * hy);
      for (let i = 0; i < s.number; i++) {
        const along = 0.16 + 0.68 * (i + 0.5) / s.number;
        m.round(at(along, side * 0.43, 0.45), at(along, side * 0.43, 0.68), r, r, 'metal').bar(at(along, side * 0.7, 0.28), at(along, side * 0.88, 0.12), 0.05 * hz, 'metal');
      }
      m.round(at(0.02, side * 0.88, 0.1), at(0.84, side * 0.88, 0.1), 0.1 * hy, 0.1 * hy, 'metal', 'dark');
    }
    // The air filter, and the radiator with its fan.
    m.round(at(0.22, 0, 0.72), at(0.78, 0, 0.72), 0.16 * hy, 0.16 * hy, 'side').box(at(0.9, -0.85, -0.86), at(1, 0.85, 0.6), 'dark').round(at(0.84, 0, -0.1), at(0.9, 0, -0.1), 0.65 * small, 0.65 * small, 'metal');
  } else if (s.form === 'turbine') {
    const core = 0.5 * small;
    m.round(at(0.72, 0, -0.1), at(1, 0, -0.1), core, 1.5 * core, 'side', 'dark').round(at(0.36, 0, -0.1), at(0.72, 0, -0.1), 1.1 * core, core, 'metal').round(at(0.02, 0, -0.1), at(0.36, 0, -0.1), 1.45 * core, 1.1 * core, 'sideDark', 'dark')
      .box(at(0.3, -0.4, -0.86), at(0.8, 0.4, -0.45), 'sideDark').bar(at(0.16, 0, 0.4), at(0.16, 0, 0.98), 0.5 * core, 'dark');
    // Drums that warm the air with the exhaust.
    if (s.wide > 0) for (const side of SIDES) m.round(at(0.3, side * 0.75, 0.1), at(0.35 + 0.6 * s.wide, side * 0.75, 0.1), 0.24 * hy, 0.24 * hy, 'canvas', 'metal');
  } else if (s.form === 'fuelcell') {
    for (let i = 0; i < s.number; i++) m.box(at(0.03 + 0.94 * i / s.number, -0.9, -0.5), at(0.03 + 0.94 * (i + 0.8) / s.number, 0.9, 0.8), i % 2 ? 'metal' : 'side');
    m.box(at(0.03, -0.8, -0.86), at(0.97, 0.8, -0.5), 'sideDark').bar(at(0.03, 0, 0.88), at(0.97, 0, 0.88), 0.08 * hz, 'canvas');
  } else {
    const core = Math.min(0.4 * room, 0.9 * hy);
    m.round(at(0.5, 0, -0.86), at(0.5, 0, 0.7), core, core, 'side', 'sideDark', 24).round(at(0.5, 0, 0.7), at(0.5, 0, 0.98), 0.7 * core, 0.45 * core, 'metal');
    for (const side of SIDES) m.round(at(0.5, side * 0.6, 0.3), at(0.95, side * 0.6, 0.3), 0.12 * hy, 0.12 * hy, 'canvas').round(at(0.05, side * 0.85, -0.6), at(0.95, side * 0.85, -0.6), 0.1 * hy, 0.1 * hy, 'metal');
  }
}

/** The fan in its cowl, the core, the turbine and the nozzle; with no bypass the cowl is short. */
function jet(m, s, [hx, hy, hz]) {
  const across = Math.min(hy, hz), core = (0.78 - 0.25 * s.wide) * across, fan = -0.15 + 0.3 * (1 - s.wide), at = x => [x * hx, 0, 0];
  m.round(at(fan), at(0.93), 0.98 * across, across, 'side', 'dark', 24).round(at(0.93), at(0.95), across, 0.95 * across, 'metal', 'dark', 24).round(at(0.95), at(1), 0.3 * across, 0.05 * across, 'side')
    .round(at(-0.45), at(fan), core, core, 'sideDark').round(at(-0.72), at(-0.45), 1.08 * core, 1.08 * core, 'metal').round(at(-1), at(-0.72), 0.72 * core, core, 'dark');
  for (let i = 0; i < 8; i++) { const [y, z] = circle(i + 0.5, 8); m.bar([-0.42 * hx, y * 1.04 * core, z * 1.04 * core], [fan * hx, y * 1.04 * core, z * 1.04 * core], 0.04 * across, 'metal'); }
  for (let i = 0; i < 14; i++) { const [y, z] = circle(i, 14); m.bar([0.952 * hx, 0.28 * across * y, 0.28 * across * z], [0.952 * hx, 0.85 * across * y, 0.85 * across * z], 0.02 * across, 'metal'); }
  // The pumps and the generator that it drives.
  m.box([-0.3 * hx, -0.4 * across, -across], [0.05 * hx, 0.4 * across, -0.6 * core], 'sideDark');
}

function turboshaft(m, s, [hx, hy, hz]) {
  const at = (x, y, z) => [x * hx, y * hy, z * hz], core = 0.6 * Math.min(hy, hz);
  m.round(at(-0.35, 0, 0), at(0.4, 0, 0), core, 0.85 * core, 'side').round(at(0.4, 0, 0), at(0.55, 0, 0), 1.35 * core, 1.35 * core, 'sideDark', 'dark').box(at(0.55, -0.55, -0.6), at(0.85, 0.55, 0.6), 'sideDark')
    .round(at(0.85, 0, 0), at(1, 0, 0), 0.2 * core, 0.2 * core, 'metal').round(at(-0.6, 0, 0), at(-0.35, 0, 0), 1.25 * core, 1.25 * core, 'metal').box(at(-0.25, -0.35, 0.5), at(0.35, 0.35, 0.95), 'dark');
  for (const side of SIDES) m.round(at(-0.55, side * 0.25, 0), at(-0.86, side * 0.7, 0), 0.5 * core, 0.42 * core, 'metal', 'dark');
  m.bar(at(-0.3, 0, -0.85), at(0.7, 0, -0.85), 0.12 * hz, 'sideDark');
}

/** A tank of fuel and one of oxidiser, with the turbopump and its pipes before them. The nozzles are in the thrusters. */
function pumps(m, s, [hx, hy, hz]) {
  const at = (x, y, z) => [x * hx, y * hy, z * hz], tank = Math.min(0.48 * hy, 0.9 * hz), pump = 0.3 * hz;
  for (const side of SIDES) {
    const paint = side < 0 ? 'side' : 'canvas', y = side * 0.5;
    m.round(at(-0.8, y, 0), at(0.2, y, 0), tank, tank, paint).round(at(0.2, y, 0), at(0.42, y, 0), tank, 0.45 * tank, paint).round(at(-1, y, 0), at(-0.8, y, 0), 0.45 * tank, tank, paint)
      .bar(at(0.4, y, 0), at(0.7, y, 0), 0.1 * hz, 'metal').bar(at(0.7, y, 0), at(0.7, side * 0.1, 0), 0.1 * hz, 'metal');
  }
  m.round(at(0.72, 0, -0.6), at(0.72, 0, 0.6), pump, pump, 'sideDark', 'metal').round(at(0.72, 0, -0.95), at(0.72, 0, -0.6), 0.5 * pump, 1.4 * pump, 'metal').round(at(0.72, 0, 0), at(1, 0, 0), 0.6 * pump, 0.6 * pump, 'metal', 'dark');
  for (const x of [-0.6, 0.05]) m.box(at(x, -1, -1), at(x + 0.08, 1, -0.75), 'dark');
}

// ---- Tracks, wheels, legs ----

/** Road wheels on the ground, a sprocket at one end and an idler at the other, rollers where there is room for them, and the belt round them all. */
function track(m, [sx, sy, sz], { Wheels: wheels, WheelM: wheelM, TrackStretch: stretch, Rollers: rollers, RearDrive: rear }, left) {
  const wheel = wheelM / 2, wide = sy / 2, belt = 0.09 * wheelM, end = 0.38 * wheelM, low = -sz / 2 + belt + wheel, high = sz / 2 - belt - end, reach = sx / 2 - belt - end;
  // The outermost road wheels are clear of the sprocket and the idler.
  const clear = end + wheel + 0.02, first = reach - Math.sqrt(Math.max(0, clear * clear - (high - low) ** 2)), apart = Math.min(1.04 * wheelM * stretch, 2 * first / (wheels - 1)), last = apart * (wheels - 1) / 2;
  beltOn(m, beltRound([[last, low, wheel], [-last, low, wheel], [reach, high, end], [-reach, high, end]]), belt, wide);
  const stub = (x, z, r) => drum(m, x, z, -left * (wide + 0.052), -left * 0.5 * wide, r, 'metal');
  for (let i = 0; i < wheels; i++) { roadWheel(m, last - i * apart, low, wheel, wide); stub(last - i * apart, low, 0.16 * wheel); }
  const drive = rear ? -reach : reach;
  drum(m, drive, high, -0.8 * wide, 0.8 * wide, 0.62 * end, 'sideDark');
  drum(m, drive, high, -0.86 * wide, 0.86 * wide, 0.3 * end, 'metal');
  for (const side of SIDES) {
    const y = side * 0.62 * wide;
    drum(m, drive, high, y - 0.09 * wide, y + 0.09 * wide, 0.88 * end, 'metal');
    for (let i = 0; i < 12; i++) { const [c, s] = circle(i, 12), tip = end + 0.4 * belt; m.bar([drive + 0.8 * end * c, y, high + 0.8 * end * s], [drive + tip * c, y, high + tip * s], 0.09 * end, 'metal'); }
  }
  roadWheel(m, -drive, high, end, wide);
  const roller = 0.13 * wheelM, over = sz / 2 - belt - roller;
  if (over - roller > low + wheel + 0.01)
    for (let i = 0; i < rollers; i++) { const x = 2 * (reach - end) * ((i + 0.5) / rollers - 0.5); drum(m, x, over, -0.7 * wide, 0.7 * wide, roller, 'sideDark', 'metal'); stub(x, over, 0.5 * roller); }
  // The frame, against the hull.
  const slope = last + 0.3 * wheel - reach;
  between(m, -last - 0.3 * wheel, last + 0.3 * wheel, -left * wide, -left * (wide + 0.052), low - 0.2 * wheel, high + 0.3 * end, 'sideDark', { front: slope, back: slope });
  for (const x of SIDES) stub(x * reach, high, 0.2 * end);
}

/** Two discs with rubber round them, and the hub. */
function roadWheel(m, x, z, r, wide) {
  for (const side of SIDES)
    for (const [from, to, share, paint] of [[0.14, 0.8, 1, 'dark'], [0.2, 0.84, 0.8, 'side'], [0.2, 0.88, 0.55, 'sideDark'], [0, 0.94, 0.24, 'metal']]) drum(m, x, z, side * from * wide, side * to * wide, share * r, paint);
}

/** The shortest band round some circles [x, z, radius], seen from the side: [[x, z], [out x, out z]] all the way round. */
function beltRound(circles) {
  const points = circles.flatMap(([x, z, r]) => Array.from({ length: 40 }, (_, i) => { const [c, s] = circle(i, 40); return [[x + r * c, z + r * s], [c, s]]; })).sort(([a], [b]) => a[0] - b[0] || a[1] - b[1]);
  const half = along => {
    const kept = [];
    for (const p of along) {
      while (kept.length > 1) {
        const [[a], [b]] = kept.slice(-2);
        if ((b[0] - a[0]) * (p[0][1] - a[1]) - (b[1] - a[1]) * (p[0][0] - a[0]) > 1e-7) break;
        kept.pop();
      }
      kept.push(p);
    }
    return kept.slice(0, -1);
  };
  return [...half(points), ...half([...points].reverse())];
}

/** A closed band of rubber, with steel shoes on it at even distances. */
function beltOn(m, way, thick, wide) {
  const slab = ([a, outA], [b, outB], from, to, half, paint, ends) => {
    const at = (end, off, y) => { const [p, out] = end ? [b, outB] : [a, outA]; return [p[0] + off * out[0], y, p[1] + off * out[1]]; };
    const out = [outA[0] + outB[0], 0, outA[1] + outB[1]], along = [b[0] - a[0], 0, b[1] - a[1]];
    m.facing(at(0, to, -half), at(1, to, -half), at(1, to, half), at(0, to, half), out, paint).facing(at(0, from, -half), at(1, from, -half), at(1, from, half), at(0, from, half), mul(out, -1), paint);
    for (const side of SIDES) m.facing(at(0, from, side * half), at(1, from, side * half), at(1, to, side * half), at(0, to, side * half), [0, side, 0], paint);
    if (ends) for (const end of [0, 1]) m.facing(at(end, from, -half), at(end, to, -half), at(end, to, half), at(end, from, half), mul(along, end ? 1 : -1), paint);
  };
  const gone = [0], next = i => way[(i + 1) % way.length];
  way.forEach((p, i) => { slab(p, next(i), 0, 0.6 * thick, 0.94 * wide, 'dark'); gone.push(gone.at(-1) + Math.hypot(next(i)[0][0] - p[0][0], next(i)[0][1] - p[0][1])); });
  const along = metres => {
    const i = clamp(gone.findIndex(g => g > metres) - 1, 0, way.length - 1), [a, outA] = way[i], [b, outB] = next(i), t = (metres - gone[i]) / Math.max(1e-6, gone[i + 1] - gone[i]);
    const x = outA[0] + (outB[0] - outA[0]) * t, z = outA[1] + (outB[1] - outA[1]) * t, long = Math.hypot(x, z) || 1;
    return [[a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t], [x / long, z / long]];
  };
  const shoes = Math.max(12, Math.round(gone.at(-1) / (2.6 * thick)));
  for (let i = 0; i < shoes; i++) slab(along(gone.at(-1) * (i + 0.09) / shoes), along(gone.at(-1) * (i + 0.91) / shoes), 0.45 * thick, thick, wide, 'metal', true);
}

/** A tyre on its rim, round a line across: two of them side by side when it is very wide. */
function tyre(m, y, r, wide) {
  if (wide > 1.2 * r) { for (const side of SIDES) tyre(m, y + side * 0.26 * wide, r, 0.48 * wide); return; }
  const half = wide / 2;
  drum(m, 0, 0, y - 0.72 * half, y + 0.72 * half, r, 'dark');
  for (const side of SIDES) {
    m.round([0, y + side * 0.72 * half, 0], [0, y + side * half, 0], r, 0.84 * r, 'dark', 'dark', 24);
    for (const [out, share, paint] of [[0.012, 0.56, 'side'], [0.024, 0.4, 'sideDark'], [0.045, 0.16, 'metal']]) drum(m, 0, 0, y, y + side * (half + out), share * r, paint);
  }
  for (let i = 0; i < 20; i++) { const [c, s] = circle(i, 20); m.bar([0.985 * r * c, y - 0.74 * half, 0.985 * r * s], [0.985 * r * c, y + 0.74 * half, 0.985 * r * s], 0.035 * r, 'sideDark'); }
}

/** An axle with a wheel at each end: `across` from the outside of one tyre to that of the other. */
function axle(m, across, wheelM, tyreM) {
  const out = (across - tyreM) / 2;
  for (const side of SIDES) tyre(m, side * out, wheelM / 2, tyreM);
  drum(m, 0, 0, -out, out, 0.07 * wheelM, 'metal');
  drum(m, 0, 0, -0.14 * wheelM, 0.14 * wheelM, 0.19 * wheelM, 'sideDark');
  m.round([0, 0, 0], [0.32 * wheelM, 0, 0], 0.12 * wheelM, 0.07 * wheelM, 'sideDark');
}

// ---- What holds an aircraft up and what pushes it along ----

/** From the rear edge over the top to the front edge and back below. */
const WING = [[-1, 0.05], [-0.5, 0.45], [0.1, 0.9], [0.55, 1], [0.88, 0.6], [1, 0], [0.85, -0.5], [0.3, -0.7], [-0.5, -0.35], [-1, -0.05]];

/** A swept wing that gets narrower and thinner to its tip, with its flaps. left is 0 for one that goes across the aircraft. */
function wing(m, [sx, sy, sz], left) {
  for (const side of left ? [left] : SIDES) {
    const at = (i, out) => {
      const [x, z] = WING[i % WING.length];
      return [(x * (1 - 0.4 * out) - 0.35 * out) * sx / 2, left ? side * (out - 0.5) * sy : side * out * sy / 2, z * (1 - 0.45 * out) * sz / 2];
    };
    for (let k = 0; k < 6; k++) {
      const from = k / 6, to = (k + 1) / 6;
      WING.forEach((a, i) => {
        const b = WING[(i + 1) % WING.length];
        m.facing(at(i, from), at(i + 1, from), at(i + 1, to), at(i, to), [(a[0] + b[0]) / 2, 0, 3 * (a[1] + b[1]) / 2], (i === 0 || i === 8) && k > 0 && k < 5 ? 'sideDark' : 'side');
      });
      // The seam of its plates over a rib.
      if (k) for (let i = 0; i < 4; i++) m.bar(add(at(i, from), [0, 0, 0.002]), add(at(i + 1, from), [0, 0, 0.002]), 0.006, 'dark');
    }
    for (const end of left ? [0, 1] : [1]) for (let i = 0; i < 4; i++) m.facing(at(i, end), at(i + 1, end), at(8 - i, end), at(9 - i, end), [0, end ? side : -side, 0], 'sideDark');
  }
}

/** A gearbox with a mast, and the rotor on top of it: `hub` is the height of the blades over the middle of the gearbox. */
function rotor(m, [sx, sy, sz], bladeM, blades, hub, reverse) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], lid = hub - 0.06 - 0.05 * bladeM, round = 0.9 * (lid - hz), mast = 0.28 * hy, chord = 0.03 * bladeM + 0.06, thin = 0.006 * bladeM;
  const up = (from, to, r, rTo, paint) => m.round([0, 0, from], [0, 0, to], r, rTo, paint);
  m.box([-hx, -0.9 * hy, -hz], [hx, 0.9 * hy, 0.1 * hz], 'side', { front: 0.3 * hx, back: 0.3 * hx, sides: 0.15 * hy }).box([-hx - round, -0.27, lid - 0.02], [hx + round, 0.27, lid], 'side');
  up(0.1 * hz, hz, 0.8 * hy, 0.5 * hy, 'sideDark');
  up(hz, hub, mast, mast, 'metal');
  up(lid, lid + 0.03, 1.6 * mast, 1.6 * mast, 'sideDark');
  up(hub - 0.03 * bladeM, hub - 0.022 * bladeM, 0.05 * bladeM, 0.05 * bladeM, 'metal');
  up(hub - 0.012 * bladeM, hub + 0.014 * bladeM, 0.045 * bladeM, 0.035 * bladeM, 'sideDark');
  for (let i = 0; i < blades; i++) {
    // Not straight ahead, where the gun is.
    const turn = reverse ? -1 : 1, [c, s] = circle(turn * i, blades, turn * 0.3), way = [c, s, 0], across = [-s * turn, c * turn, 0];
    const at = (out, to, high) => sum([way, out * bladeM], [across, to * chord], [[0, 0, 1], hub + 0.02 * out * out * bladeM + high * thin]);
    m.bar(at(0.03, 0, 0), at(0.13, 0, 0), 0.4 * chord, 'metal');
    // The front edge is thicker, and the tip is light.
    for (const [from, to, paint] of [[0.11, 0.5, 'dark'], [0.5, 0.93, 'dark'], [0.93, 1, 'canvas']]) {
      for (const over of SIDES) m.facing(at(from, 0.5, over), at(to, 0.5, over), at(to, -0.5, 0.25 * over), at(from, -0.5, 0.25 * over), [0, 0, over], paint);
      m.facing(at(from, 0.5, -1), at(to, 0.5, -1), at(to, 0.5, 1), at(from, 0.5, 1), across, paint).facing(at(from, -0.5, -0.25), at(to, -0.5, -0.25), at(to, -0.5, 0.25), at(from, -0.5, 0.25), mul(across, -1), paint);
    }
    for (const [out, paint, sign] of [[1, 'canvas', 1], [0.11, 'dark', -1]]) m.facing(at(out, 0.5, -1), at(out, 0.5, 1), at(out, -0.5, 0.25), at(out, -0.5, -0.25), mul(way, sign), paint);
  }
}

/** A propeller with its spinner ahead, and behind it the nacelle that holds it when it is on a wing. */
function propeller(m, [sx, sy], blades, nacelle) {
  const reach = sy / 2, front = sx / 2, own = sx - nacelle, r = clamp(0.2 * reach, 0.12, 0.34), disc = front - 0.72 * own;
  const body = (from, to, a, b, paint, ends) => m.round([from, 0, 0], [to, 0, 0], a, b, paint, ends, 20);
  body(disc + 0.16 * own, front - 0.22 * own, r, 0.72 * r, 'side');
  body(front - 0.22 * own, front, 0.72 * r, 0.12 * r, 'side');
  body(disc - 0.16 * own, disc + 0.16 * own, r, r, 'sideDark');
  body(front - own, disc - 0.16 * own, 0.8 * r, 0.8 * r, 'metal');
  if (nacelle > 0) {
    const back = -front, cowl = 1.35 * r;
    body(front - own - 0.12 * nacelle, front - own, cowl, 1.1 * r, 'sideDark', 'dark');
    body(back + 0.45 * nacelle, front - own - 0.12 * nacelle, cowl, cowl, 'side');
    body(back, back + 0.45 * nacelle, 0.45 * cowl, cowl, 'side');
    m.box([back + 0.5 * nacelle, -0.45 * cowl, -1.3 * cowl], [front - own - 0.05 * nacelle, 0.45 * cowl, -0.7 * cowl], 'sideDark', { front: -0.1 * nacelle });
  }
  const chord = 0.13 * reach + 0.05, thick = 0.012 * reach + 0.006, hub = [disc, 0, 0];
  for (let blade = 0; blade < blades; blade++) {
    const [c, s] = circle(blade, blades), way = [0, s, c], across = [0, c, -s];
    m.round(sum([hub, 1], [way, 0.8 * r]), sum([hub, 1], [way, 1.25 * r]), 0.28 * r, 0.22 * r, 'metal');
    // Broad in the middle and twisted: the tip goes round faster, and lies flatter against its way.
    const section = k => {
      const along = k / 6, turn = 0.95 - 0.65 * along, up = Math.sin(turn), flat = Math.cos(turn), wide = chord * (0.55 + 0.45 * Math.sin(Math.PI * (0.1 + 0.75 * along))) / 2, high = thick * (1 - 0.7 * along);
      return [sum([hub, 1], [way, 1.1 * r + along * (reach - 1.1 * r)]), sum([across, wide * flat], [[1, 0, 0], wide * up]), sum([[1, 0, 0], high * flat], [across, -high * up])];
    };
    for (let k = 0; k < 6; k++) {
      const [a, edgeA, upA] = section(k), [b, edgeB, upB] = section(k + 1);
      for (const e of SIDES) for (const u of SIDES)
        m.facing(sum([a, 1], [edgeA, e]), sum([b, 1], [edgeB, e]), sum([b, 1], [upB, u]), sum([a, 1], [upA, u]), sum([edgeA, 0.02 * e], [upA, u]), k === 5 ? 'canvas' : 'dark');
    }
    const [tip, edge, up] = section(6);
    m.facing(sub(tip, edge), sub(tip, up), add(tip, edge), add(tip, up), way, 'canvas');
  }
}

/** The nozzle of a jet with its petals, open to the rear. With an afterburner there is a longer pipe before it, and it glows and burns. */
function exhaust(m, [sx, sy, sz], burns) {
  const front = sx / 2, back = -front, r = Math.min(sy, sz) / 2, throat = back + (burns ? 0.32 : 0.6) * sx, mouth = (burns ? 0.9 : 0.76) * r;
  const body = (from, to, a, b, paint, ends) => m.round([from, 0, 0], [to, 0, 0], a, b, paint, ends, 20);
  body(throat, front, 0.94 * r, 0.94 * r, burns ? 'metal' : 'sideDark', burns ? 'glow' : 'dark');
  body(throat - 0.02 * sx, throat + 0.05 * sx, r, r, 'sideDark', 'dark');
  if (burns) for (const along of [0.3, 0.55, 0.8]) { const x = throat + along * (front - throat); body(x, x + 0.035 * sx, r, r, 'sideDark'); }
  for (let i = 0; i < 16; i++) {
    const at = (x, radius, k) => { const [y, z] = circle(k, 16); return [x, radius * y, radius * z]; }, out = at(0, 1, i + 0.43), to = i + 0.86;
    m.facing(at(throat, 0.96 * r, i), at(throat, 0.96 * r, to), at(back, mouth, to), at(back, mouth, i), out, i % 2 ? 'sideDark' : 'metal')
      .facing(at(throat, 0.94 * r, to), at(throat, 0.94 * r, i + 1), at(back, 0.97 * mouth, i + 1), at(back, 0.97 * mouth, to), out, 'dark')
      .facing(at(throat, 0.86 * r, i), at(throat, 0.86 * r, i + 1), at(back, 0.92 * mouth, i + 1), at(back, 0.92 * mouth, i), mul(out, -1), burns ? 'glow' : 'burnt')
      .facing(at(back, mouth, i), at(back, mouth, to), at(back, 0.92 * mouth, to), at(back, 0.92 * mouth, i), [-1, 0, 0], 'dark');
  }
  if (!burns) { body(throat - 0.03 * sx, back + 0.12 * sx, 0.42 * r, 0.06 * r, 'metal'); return; }
  // The flame, brightest in its middle, with the knots that a fast one has.
  body(throat - 0.03 * sx, back - 0.6 * r, 0.8 * mouth, 0.62 * mouth, 'glow');
  body(back - 0.6 * r, back - 3.4 * r, 0.62 * mouth, 0.06 * mouth, 'glow');
  for (const along of [0.7, 1.6, 2.4]) {
    const x = back - along * r, wide = (0.8 - 0.17 * along) * mouth;
    body(x - 0.28 * r, x, 0.1 * mouth, wide, 'flame');
    body(x, x + 0.28 * r, wide, 0.1 * mouth, 'flame');
  }
}

/** A rocket chamber on its frame, with the nozzle down out of its housing. */
function thruster(m, [sx, sy, sz]) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], r = 0.92 * Math.min(hx, hy);
  for (const [from, to, a, b, paint, ends] of [[0.25, 0.8, 0.5, 0.42, 'side'], [0.8, 1, 0.3, 0.18, 'metal'], [-0.05, 0.25, 0.3, 0.5, 'sideDark'], [-0.05, -0.55, 0.3, 0.66, 'metal'], [-0.55, -1.3, 0.66, 0.88, 'metal', 'burnt'], [-1.22, -1.31, 0.9, 0.9, 'sideDark', 'burnt']])
    m.round([0, 0, from * hz], [0, 0, to * hz], a * r, b * r, paint, ends, 20);
  for (const side of SIDES) {
    m.box([side < 0 ? -hx : 0.66 * hx, -0.5 * hy, 0.2 * hz], [side < 0 ? -0.66 * hx : hx, 0.5 * hy, 0.9 * hz], 'sideDark').bar([side * 0.7 * hx, 0, 0.5 * hz], [side * 0.2 * r, 0, 0.5 * hz], 0.08 * hz, 'metal');
    for (const along of SIDES) m.bar([along * 0.8 * hx, side * 0.85 * hy, 0.95 * hz], [0, side * 0.4 * r, 0.3 * hz], 0.05 * hz, 'metal');
  }
}

// ---- People ----

/** For somebody 1.87 m tall: how somebody is held at the joints, seen from the side, in degrees over straight ahead, and how high the hip is. */
const POSES = {
  Reclining: { torso: 145, head: 108, thigh: 14, shin: -15, upperArm: -50, forearm: 28, hip: 0.17, seated: true, room: [-0.84, 0.92] },
  Sitting: { torso: 96, head: 90, thigh: 28, shin: -90, upperArm: -65, forearm: 12, hip: 0.235, seated: true, room: [-0.29, 0.55] },
  Standing: { torso: 90, head: 90, thigh: -90, shin: -90, upperArm: -76, forearm: 35, hip: 0.85, seated: false, room: [-0.21, 0.33] },
  Bench: { torso: 90, head: 90, thigh: 15, shin: -90, upperArm: -75, forearm: -17, hip: 0.325, seated: true },
};
const PERSON = 1.87, THIGH = 0.09, BACK = 0.16, ELBOW = 0.25;

/** Somebody in a pose: `hip` is between the hips, `ahead` where they look, and `slim` a share of the width, for a narrow seat. */
function person(m, hip, ahead, size, slim, pose) {
  const left = cross([0, 0, 1], ahead), up = [0, 0, 1], way = degrees => sum([ahead, size * Math.cos(degrees * TURN / 360)], [up, size * Math.sin(degrees * TURN / 360)]);
  const part = (from, to, wide, deep, wideTo, deepTo, paint) => m.limb(from, to, left, wide * slim * size, deep * size, wideTo * slim * size, deepTo * size, paint);
  const torso = way(pose.torso), head = way(pose.head), thigh = way(pose.thigh), shin = way(pose.shin), upperArm = way(pose.upperArm), forearm = way(pose.forearm);
  const shoulders = sum([hip, 1], [torso, 0.63]), chest = cross(torso, mul(left, -1));
  let toes = cross(shin, left);
  if (dot(toes, ahead) + dot(toes, up) < 0) toes = mul(toes, -1);
  for (const side of SIDES) {
    const out = k => [left, k * side * slim * size], joint = sum([hip, 1], out(0.1)), knee = sum([joint, 1], [thigh, 0.42]), sole = sum([knee, 1], [shin, 0.43]);
    part(joint, sum([knee, 1], [thigh, 0.05]), 0.085, THIGH, 0.075, 0.075, 'sideDark');
    part(knee, sum([sole, 1], [shin, -0.08]), 0.07, 0.07, 0.06, 0.06, 'sideDark');
    part(sum([sole, 1], [shin, -0.05], [toes, -0.08]), sum([sole, 1], [shin, -0.05], [toes, 0.16]), 0.065, 0.05, 0.06, 0.04, 'dark');
    const shoulder = sum([hip, 1], [torso, 0.57], out(0.205)), elbow = sum([shoulder, 1], [upperArm, 0.27]), hand = sum([elbow, 1], [forearm, 0.23]);
    part(shoulder, elbow, 0.045, 0.06, 0.04, 0.05, 'side');
    part(sum([elbow, 1], [forearm, -0.03]), hand, 0.04, 0.045, 0.035, 0.035, 'side');
    part(hand, sum([hand, 1], [forearm, 0.07]), 0.032, 0.032, 0.028, 0.025, 'skin');
    if (pose.seated) part(sum([hip, 1], [torso, 0.1], [chest, BACK + 0.002], out(0.075)), sum([hip, 1], [torso, 0.62], [chest, BACK - 0.018], out(0.09)), 0.018, 0.008, 0.018, 0.008, 'dark');
  }
  part(sum([hip, 1], [torso, -0.07]), sum([hip, 1], [torso, 0.1]), 0.16, 0.13, 0.16, 0.14, 'sideDark');
  part(sum([hip, 1], [torso, 0.08]), shoulders, 0.155, 0.15, 0.165, 0.14, 'side');
  // The face, and the helmet over it, which is narrower at its top.
  const high = k => sum([shoulders, 1], [head, k]);
  part(high(-0.04), high(0.17), 0.12, 0.13, 0.13, 0.14, 'skin');
  part(high(0.15), high(0.27), 0.19, 0.2, 0.18, 0.19, 'side');
  part(high(0.27), high(0.39), 0.18, 0.19, 0.11, 0.12, 'side');
}

/** One of the crew at a post, on a seat or standing on a plate. `over`: how far that is over what is under it; with more than a gap it stands on a pillar. */
function crew(m, [sx, sy, sz], posture, personM, over) {
  const pose = POSES[posture] ?? POSES.Sitting, size = personM / PERSON, [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], hip = [-(pose.room[0] + pose.room[1]) / 2 * size, 0, -hz + pose.hip * size];
  m.box([-0.96 * hx, -0.8 * hy, -hz], [0.96 * hx, 0.8 * hy, -hz + 0.015], 'sideDark');
  if (over > 0.05) m.box([-0.1, -0.1, -hz - over], [0.1, 0.1, -hz], 'metal');
  if (pose.seated) {
    const turn = pose.torso * TURN / 360, torso = [Math.cos(turn), 0, Math.sin(turn)], pan = hip[2] - THIGH * size, wide = 0.42 * sy, behind = sum([hip, 1], [cross(torso, [0, 1, 0]), (BACK + 0.025) * size]);
    const rear = [hip[0] - 0.16 * size, 0, pan - 0.02], edge = [hip[0] + 0.3 * size, 0, pan + (0.3 * Math.sin(pose.thigh * TURN / 360) - 0.01) * size];
    m.limb(rear, edge, [0, 1, 0], wide, 0.025, wide, 0.025, 'canvas').limb(behind, sum([behind, 1], [torso, 0.6 * size]), [0, 1, 0], wide, 0.025 * size, 0.9 * wide, 0.02 * size, 'canvas');
    for (const side of SIDES) for (const [x, z] of [[rear[0] + 0.05, rear[2]], [edge[0] - 0.05, edge[2] - 0.02]]) m.bar([x, side * 0.7 * wide, z], [x, side * 0.7 * wide, -hz], 0.015, 'metal');
  }
  person(m, hip, [1, 0, 0], size, Math.min(1, sy / (2 * ELBOW * size)), pose);
}

/** A bench along the side of the hull with a soldier on each of its seats, who looks inwards. */
function bench(m, [sx, sy, sz], seats, left, personM) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], pose = POSES.Bench, size = personM / PERSON, each = sx / seats, wall = left * hy, pan = -hz + (pose.hip - THIGH) * size, front = wall - left * (0.07 + 0.55 * size), top = pan + 0.56 * size;
  between(m, -hx, hx, wall, wall - left * 0.02, -hz, top + 0.04, 'sideDark');
  between(m, -hx, hx, front, front + left * 0.04, pan - 0.1, pan - 0.05, 'metal');
  for (let i = 0; i <= seats; i++) { const x = clamp(-hx + i * each, -hx + 0.02, hx - 0.02); between(m, x - 0.02, x + 0.02, front + left * 0.02, wall, -hz, pan - 0.05, 'metal'); }
  for (let i = 0; i < seats; i++) {
    const from = -hx + (i + 0.04) * each, to = -hx + (i + 0.96) * each;
    between(m, from, to, front, wall - left * 0.07, pan - 0.05, pan, 'canvas');
    between(m, from, to, wall - left * 0.02, wall - left * 0.07, pan - 0.05, top, 'canvas');
    person(m, [(from + to) / 2, wall - left * (0.07 + BACK * size), -hz + pose.hip * size], [0, -left, 0], size, Math.min(1, 0.96 * each / (2 * ELBOW * size)), pose);
  }
}

// ---- Stores and equipment ----

/** So many side by side and over one another as fit best: [[y, z]...] and how large each can be across. */
function rows(sy, sz, number) {
  const smaller = over => Math.min(sz / over, sy / Math.ceil(number / over));
  let over = 1;
  for (let k = 2; k <= number; k++) if (smaller(k) > smaller(over)) over = k;
  const abreast = Math.ceil(number / over);
  return { at: Array.from({ length: number }, (_, i) => [((i % abreast + 0.5) / abreast - 0.5) * sy, ((Math.floor(i / abreast) + 0.5) / over - 0.5) * sz]), across: smaller(over) };
}

/** A rack with all its shells, their noses ahead. */
function shells(m, [sx, sy, sz], number) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], { at, across } = rows(0.94 * sy, 0.94 * sz, number), r = 0.45 * across;
  for (const [y, z] of at)
    m.round([-0.96 * hx, y, z], [0.2 * hx, y, z], r, r, 'canvas', 'metal', 8).round([0.2 * hx, y, z], [0.5 * hx, y, z], 0.88 * r, 0.88 * r, 'dark', 'dark', 8).round([0.5 * hx, y, z], [0.96 * hx, y, z], 0.88 * r, 0.2 * r, 'dark', 'dark', 8);
  m.box([-hx, -hy, -hz], [hx, hy, -0.95 * hz], 'sideDark');
  for (const x of [-0.75 * hx, 0]) {
    for (const side of SIDES) between(m, x, x + 0.1 * hx, side * 0.95 * hy, side * hy, -hz, hz, 'sideDark');
    m.box([x, -hy, 0.95 * hz], [x + 0.1 * hx, hy, hz], 'sideDark');
  }
}

/** A box with a belt of cartridges that comes out of its top. */
function belts(m, [sx, sy, sz], shown) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], top = 0.62 * hz, each = 1.7 * hx / shown, r = Math.min(0.42 * each, 0.3 * (hz - top));
  m.box([-hx, -hy, -hz], [hx, hy, top], 'side', { top: 'dark' });
  for (const x of [-0.7, 0.6]) m.box([x * hx, -1.01 * hy, -hz], [(x + 0.1) * hx, 1.01 * hy, 1.02 * top], 'sideDark');
  for (let row = 0; row < 2; row++)
    for (let i = 0; i < shown; i++) {
      const x = -0.85 * hx + (i + 0.5) * each, z = top + (1.1 + 2.2 * row) * r;
      m.round([x, -0.8 * hy, z], [x, 0.3 * hy, z], r, r, 'canvas', 'metal', 6).round([x, 0.3 * hy, z], [x, 0.75 * hy, z], 0.7 * r, 0.15 * r, 'metal', 'metal', 6);
    }
}

/** Bombs, missiles or rockets side by side, as long as the part and in the proportions of what the weapon fires. */
function stores(m, [sx, sy, sz], weapon, number) {
  const { at, across } = rows(sy, sz, number), fins = Math.max(1, weapon.fins / weapon.thick), thick = Math.min(0.96 * across / Math.max(1, 0.7071 * fins), 0.3 * sx);
  for (const [y, z] of at) munition(m, sx, thick, fins * thick, [-sx / 2, y, z]);
}

/** Crates on a pallet, one or two high. */
function crates(m, [sx, sy, sz], number) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], high = number > 2 ? 2 : 1, each = sx / Math.ceil(number / high), floor = -hz + 0.1 * sz, tall = (hz - floor) / high;
  for (const i of [-1, 0, 1]) m.box([-hx, i * 0.8 * hy - 0.08 * sy, -hz], [hx, i * 0.8 * hy + 0.08 * sy, floor], 'dark');
  for (let i = 0; i < number; i++) {
    const x = -hx + (Math.floor(i / high) + 0.02) * each, z = floor + i % high * tall, top = z + 0.97 * tall;
    m.box([x, -0.94 * hy, z], [x + 0.96 * each, 0.94 * hy, top - 0.03 * tall], 'canvas');
    for (const along of [0.06, 0.82]) m.box([x + along * each, -hy, z], [x + (along + 0.08) * each, hy, top], 'sideDark');
    for (const side of SIDES) between(m, x + 0.42 * each, x + 0.52 * each, side * 0.94 * hy, side * hy, z + 0.6 * tall, z + 0.8 * tall, 'metal');
  }
}

/** What a crew looks through: its body in the vehicle, and over the roof ([from, to] over the middle of the part) its head, or the antenna of a radar. */
function optics(m, [sx, sy, sz], roof, radar, thermal) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2];
  m.box([-hx, -hy, -hz], [hx, hy, 0.7 * hz], 'side', { front: 0.15 * hx, sides: 0.1 * hy }).box([-hx, -0.5 * hy, 0.7 * hz], [0.4 * hx, 0.5 * hy, hz], 'sideDark');
  if (!roof) {
    // It looks out below, as the cameras of an aircraft do.
    const lens = 0.6 * Math.min(hx, hy), x = 0.35 * hx;
    m.round([x, 0, -0.9 * hz], [x, 0, -1.25 * hz], 1.15 * lens, 1.15 * lens, 'dark', 'dark', 24).round([x, 0, -1.2 * hz], [x, 0, -1.28 * hz], lens, lens, 'glass', 'glass', 24);
    if (thermal) m.round([-0.5 * hx, 0, -0.9 * hz], [-0.5 * hx, 0, -1.2 * hz], 0.6 * lens, 0.6 * lens, 'dark', 'lens');
    return;
  }
  const [from, to] = roof, neck = 0.3 * Math.min(hx, hy), high = to - from;
  for (const side of SIDES) m.round([-hx, side * 0.4 * hy, 0.2 * hz], [-1.35 * hx, side * 0.4 * hy, 0.2 * hz], 0.22 * hy, 0.22 * hy, 'dark');
  m.round([0, 0, 0.7 * hz], [0, 0, from + 0.2 * high], neck, neck, 'metal');
  if (radar) {
    const wide = 2.6 * hy, low = from + 0.25 * high, lean = { front: 0.2 * hx, back: -0.2 * hx };
    m.round([0, 0, from], [0, 0, low + 0.2 * high], 1.4 * neck, neck, 'sideDark').box([-0.25 * hx, -wide, low], [0.2 * hx, wide, to], 'metal', lean);
    for (let i = 0; i < 7; i++) m.box([0.2 * hx, (i - 3.2) / 3.5 * wide, low], [0.32 * hx, (i - 2.8) / 3.5 * wide, to], 'sideDark', lean);
    return;
  }
  const lens = 0.26 * Math.min(sy, 1.6 * high), z = from + 0.6 * high;
  m.box([-0.9 * hx, -hy, from + 0.15 * high], [0.9 * hx, hy, to], 'side', { front: 0.1 * hx, back: 0.3 * hx, sides: 0.1 * hy });
  for (const side of thermal ? SIDES : [0]) {
    const y = side * 0.48 * hy, r = thermal ? 0.75 * lens : lens;
    m.round([0.6 * hx, y, z], [1.05 * hx, y, z], 1.15 * r, 1.15 * r, 'dark', 'dark', 24).round([0.9 * hx, y, z], [1.08 * hx, y, z], r, r, side > 0 ? 'lens' : 'glass', undefined, 24);
  }
}

/** A workbench with a winch, and through the roof the crane, which leans to the rear. */
function recovery(m, [sx, sy, sz], roof) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], wide = 0.8 * hy, thick = 0.09 * sz, r = 0.36 * Math.min(hx, hz), x = -0.62 * hx, z = -0.85 * hz + 1.25 * r;
  m.box([-hx, -hy, -hz], [hx, hy, -0.85 * hz], 'dark').box([0.1 * hx, -hy, -0.85 * hz], [hx, hy, 0.1 * hz], 'side', { top: 'metal' }).box([0.5 * hx, 0.4 * hy, 0.1 * hz], [0.75 * hx, 0.7 * hy, 0.4 * hz], 'metal');
  for (let i = 0; i < 6; i++) for (const side of SIDES) between(m, (0.16 + 0.14 * i) * hx, (0.26 + 0.14 * i) * hx, side * hy, side * 1.02 * hy, -0.7 * hz, -0.1 * hz, 'sideDark');
  drum(m, x, z, -wide, wide, 0.72 * r, 'metal');
  for (const side of SIDES) drum(m, x, z, side * wide, side * (wide + 0.1 * hy), 1.2 * r, 'sideDark');
  for (let i = 0; i < 9; i++) drum(m, x, z, (0.21 * i - 0.93) * wide, (0.21 * i - 0.78) * wide, 0.86 * r, 'dark');
  if (!roof) return;
  const [from, to] = roof, foot = -0.05 * hx, top = [foot, 0, to - 0.4 * thick], tip = [foot - 1.5 * hx, 0, top[2]], hook = [tip[0], 0, mixed(from, to, 0.35)];
  m.bar([foot, 0, -0.85 * hz], [foot, 0, to], thick, 'side').round([foot, 0, from], [foot, 0, mixed(from, to, 0.12)], 2.2 * thick, 2.2 * thick, 'sideDark').bar(top, tip, 0.75 * thick, 'side')
    .bar([foot, 0, mixed(from, to, 0.35)], mix(top, tip, 0.55), 0.45 * thick, 'metal').bar(tip, hook, 0.12 * thick, 'dark').box(sub(hook, [0.5 * thick, 0.3 * thick, thick]), add(hook, [0.5 * thick, 0.3 * thick, 0.2 * thick]), 'metal');
}
const mixed = (from, to, t) => from + t * (to - from);

/** The smoke dischargers of one side: four tubes for each salvo, that point ahead, out and up. */
function dischargers(m, [sx, sy, sz], salvos, left) {
  const [hx, hy, hz] = [sx / 2, sy / 2, sz / 2], each = sx / salvos, tube = 0.2 * hz, way = norm([0.8, 0.45 * left, 0.55]);
  for (let i = 0; i < salvos; i++) {
    const front = hx - i * each;
    between(m, front - 0.8 * each, front - 0.45 * each, -left * (hy + 0.06), -left * 0.35 * hy, -0.75 * hz, 0.25 * hz, 'sideDark');
    for (let k = 0; k < 4; k++) {
      const up = Math.floor(k / 2), from = [front - (0.72 - 0.1 * up) * each, left * (k % 2 * 0.55 - 0.25) * hy, (up * 0.55 - 0.6) * hz], to = sum([from, 1], [way, 0.55 * each]);
      m.round(from, to, tube, tube, 'side', 'dark', 10).round(sum([to, 1], [way, -0.04]), sum([to, 1], [way, 0.004]), 1.14 * tube, 1.14 * tube, 'metal', 'dark', 10);
    }
  }
}

// ---- The unit ----

/** Which figure a part has, as a function that makes it, and what of the preview's boxes its middle is in. null: it is drawn as what the server gave. */
function figureOf(part, preview, templates) {
  if (part.Slot === 'gear.tail-rotor') return { at: mix(part.Min, part.Max, 0.5), make: m => tailRotor(m, (part.Max[2] - part.Min[2]) / 2) };
  const g = part.Ground, middle = mix(part.Min, part.Max, 0.5), size = sub(part.Max, part.Min);
  if (!g) return null;
  const outside = g.RoomMin && { middle: mix(g.RoomMin, g.RoomMax, 0.5), size: sub(g.RoomMax, g.RoomMin) }, room = outside ?? { middle, size };
  const roof = outside && [g.RoomMin[2] - middle[2], g.RoomMax[2] - middle[2]], left = middle[1] < 0 ? -1 : 1;
  const inside = make => ({ at: middle, make }), beside = make => ({ at: room.middle, make });
  const shape = shapeOf(g, templates), same = () => preview.Parts.filter(p => p.Ground?.Lift === g.Lift);
  if (shape && !shape.carried) return inside(m => mounted(m, shape));
  if (g.Kind === 'RunningGear') {
    if (g.Legs > 0 && outside) {
      const foot = footLong(g.LegM);
      return beside(m => legs(m, room.size, g.Legs, g.Legs < 2 ? 0 : (room.size[0] - 1.2 * foot) / (g.Legs - 1), middle[2] - g.RoomMin[2], foot, left));
    }
    if (g.Mobility === 'Boat' && outside) return beside(m => g.Blades > 0 ? screw(m, room.size, g.Blades) : waterjet(m, room.size));
    if (g.Mobility === 'Hover') return beside(m => skirt(m, room.size));
    if (g.Wheels > 1) return beside(m => track(m, room.size, g, left));
    if (g.Wheels === 1 && g.WheelWideM > 0) return beside(m => axle(m, room.size[1], g.WheelM, g.WheelWideM));
    if (g.Wheels === 1) return beside(m => { tyre(m, 0, g.WheelM / 2, room.size[1]); drum(m, 0, 0, -left * (room.size[1] / 2 + 0.052), -left * 0.25 * room.size[1], 0.09 * g.WheelM, 'metal'); });
  }
  if (g.Lift === 'Wings') return inside(m => wing(m, size, Math.abs(middle[1]) < 0.01 ? 0 : left));
  if (g.Lift === 'Rotors' && outside) return inside(m => rotor(m, size, g.BladeM, g.Blades || 4, outside.middle[2] - middle[2], turnsBack(part, same())));
  if (g.Lift === 'FanPods' && outside) return inside(m => fanPod(m, outside.size, size[0], g.BladeM, g.Blades || 5, left, turnsBack(part, same())));
  if (g.Lift === 'FlappingWings' && outside) {
    // The front pair reaches ahead, the last one to the rear, and those between them straight out.
    const pairs = same().map(p => (p.Min[0] + p.Max[0]) / 2), rear = Math.min(...pairs), long = Math.max(...pairs) - rear, sweep = long < 0.1 ? 0 : 0.36 * ((middle[0] - rear) / long - 0.5);
    return inside(m => beatingWing(m, size, g.BladeM, outside.size[0], sweep, 0.2 + 0.3 * sweep, left));
  }
  if (g.Lift === 'Thrusters') return inside(m => thruster(m, size));
  if (g.Propulsion === 'Propeller') return beside(m => propeller(m, room.size, g.Blades, room.size[0] - g.Size[0] > 0.01 ? room.size[0] - g.Size[0] : 0));
  if (g.Propulsion === 'JetExhaust') return beside(m => exhaust(m, room.size, g.Afterburner));
  if (g.Propulsion === 'ThrustFan') return beside(m => thrustFan(m, room.size, g.Blades || 5, left));
  if (g.Propulsion === 'SwimDrive') return beside(m => part.Slot.endsWith('.vane') ? trimVane(m, room.size) : waterjet(m, room.size));
  if (g.SmokeCharges > 0) return beside(m => dischargers(m, room.size, g.SmokeCharges, left));
  if (g.Seats > 0) return inside(m => bench(m, size, g.Seats, left, preview.PersonM));
  if (g.DeckKg > 0) return inside(m => vehicleDeck(m, size));
  if (g.Kind === 'Crew') return inside(m => crew(m, size, g.Posture, preview.PersonM, overFloor(part, preview)));
  if (g.Kind === 'Ammunition' && g.Rounds > 0) {
    // What a weapon drops or launches looks as it does there.
    const weapon = preview.Parts.find(p => g.FiredBy && p.Ground?.Component === g.FiredBy), fired = weapon && shapeOf(weapon.Ground, templates);
    if (['launcher', 'rack', 'pod'].includes(fired?.form)) return inside(m => stores(m, size, fired, Math.min(g.Rounds, 40)));
    return g.Rounds > 40 ? inside(m => belts(m, size, clamp(Math.round(6 * Math.sqrt(g.Rounds / 100)), 4, 24))) : inside(m => shells(m, size, g.Rounds));
  }
  if (g.SupplyPoints > 0) return inside(m => crates(m, size, clamp(Math.ceil(g.SupplyPoints / 100), 1, 8)));
  if (g.HeadAhead) return inside(m => harvesterHead(m, size, g.HeadAhead));
  if (g.Processes) return inside(m => spiceProcessor(m, size, roof));
  if (g.Repairs) return inside(m => recovery(m, size, roof));
  // An aircraft looks out under its chin.
  if (g.Spots && outside && outside.middle[2] < middle[2]) return inside(m => { optics(m, size, null, g.Radar, g.Thermal); chin(m, sub(outside.middle, middle), outside.size[1] / 2, g.Thermal, g.Radar); });
  if (g.Spots || g.Sight) return inside(m => optics(m, size, roof, g.Radar, g.Thermal));
  return null;
}

/** How far a post of the crew is over what is under it, or over the floor of the hull, where the lowest of them are. */
function overFloor(post, preview) {
  const [x, y] = mix(post.Min, post.Max, 0.5), inside = preview.Parts.filter(p => !p.Slot.startsWith('gear.'));
  const under = inside.filter(p => p.Max[2] < post.Min[2] + 0.01 && p.Min[0] < x && p.Max[0] > x && p.Min[1] < y && p.Max[1] > y).map(p => p.Max[2]);
  return post.Min[2] - Math.max(...under, Math.min(...inside.filter(p => p.Ground?.Kind === 'Crew').map(p => p.Min[2])));
}

/** The desktop's scale of armour, from thin to thick: blue, green, yellow, red. */
function steelColour(mm, thickest) {
  const t = clamp(mm / thickest, 0, 1), scale = [[0.2, 0.4, 1], [0.2, 0.9, 0.4], [1, 0.9, 0.2], [1, 0.25, 0.15]], i = Math.min(2, Math.floor(3 * t));
  return mix(scale[i], scale[i + 1], 3 * t - i);
}

const outsideColour = plate => { const outer = plate.Layers[0] ?? ''; return /skin/i.test(outer) ? [0.72, 0.56, 0.44] : /cloth/i.test(outer) ? [0.42, 0.46, 0.34] : [0.50, 0.54, 0.42]; };

// The damage engine's soldier lies on the back, the head ahead. Here they stand and look ahead: a turn, so that left stays left.
const stand = ([x, y, z]) => [z, -y, x];

export function buildGround(preview, view, templates) {
  const mesh = new Mesh(), present = new Set(), thickest = preview.Person ? 25 : 200;
  if (preview.Hull) skin(mesh, preview.Hull, plate => view.option ? steelColour(plate.SteelMm, thickest) : outsideColour(plate),
    plate => [plate.Layers.join(', '), plate.SteelMm > 0 ? `worth ${plate.SteelMm} mm of steel` : ''].filter(Boolean).join('; '), preview.Person ? stand : undefined);
  for (const part of preview.Parts) {
    const kind = kindOf(part.Category), [name, colour] = KINDS[kind], held = part.Slot === 'gear.weapon', onMount = part.Slot === 'gear.mounted';
    const outside = kind === 'RunningGear' || kind === 'Lift' || kind === 'Propulsion' || !!part.Ground?.HeadAhead || (!preview.Person && part.Slot.startsWith('gear.'));
    present.add(kind);
    mesh.palette = paints(outside ? OLIVE : colour);
    // What is on the near side of the hull goes with that side.
    mesh.item({ name: part.Name, detail: `${name}, ${sizeText(part.Min, part.Max)}`, shell: outside });
    const figure = preview.Person ? null : figureOf(part, preview, templates), weapon = (held || onMount) && part.Ground ? shapeOf(part.Ground, templates) : null;
    if (figure) { mesh.move = figure.at; figure.make(mesh); }
    else if (weapon?.carried) {
      // At the shoulder: the preview has the middle of it where the butt is.
      const at = mix(part.Min, part.Max, 0.5), high = Math.max(weapon.body[2] / 2 + Math.max(0.13, weapon.feed ? weapon.feedSize[2] : 0) + 0.03, weapon.support === 'tripod' ? 0.42 : 0.3);
      mesh.move = stand([at[0] - high, at[1], part.Min[2] + 0.28]);
      carriedWeapon(mesh, weapon);
    } else if (weapon && onMount) {
      // A light gun of a vehicle, over the shoulder of power armour: the middle of its barrel is in the middle of its room.
      mesh.move = sub(stand(mix(part.Min, part.Max, 0.5)), [muzzleOf(weapon) / 2, 0, 0]);
      mounted(mesh, weapon);
    } else {
      mesh.turn = preview.Person ? stand : null;
      if (part.Solids?.length) for (const solid of part.Solids) mesh.solid(solid, 'side');
      else mesh.box(part.Min, part.Max, 'side');
      mesh.turn = null;
    }
    mesh.move = [0, 0, 0];
  }
  const armour = view.option ? [0, 0.25, 0.5, 1].map(t => [`${Math.round(t * thickest)} mm${t === 1 ? ' or more' : ''}`, steelColour(t * thickest, thickest)]) : [['Armour', [0.50, 0.54, 0.42]]];
  return { mesh, legend: [...(preview.Hull ? armour : []), ...Object.keys(KINDS).filter(k => present.has(k)).map(k => KINDS[k])] };
}

/** The flat picture, for a browser without WebGL2: the unit from the side, its nose to the left, with its parts where they are. */
export function paintGround(canvas, preview) {
  const g = canvas.getContext('2d'), W = canvas.width, H = canvas.height;
  g.clearRect(0, 0, W, H);
  if (!preview) return;
  const place = preview.Person ? stand : p => p, boxes = preview.Parts.flatMap(p => [[p, p.Min, p.Max], ...(p.Ground?.RoomMin ? [[p, p.Ground.RoomMin, p.Ground.RoomMax]] : [])]).map(([part, a, b]) => [part, place(a), place(b)]);
  const points = preview.Hull?.Points ?? [], corners = Array.from({ length: points.length / 3 }, (_, i) => place(points.slice(3 * i, 3 * i + 3)));
  const all = [...corners, ...boxes.flatMap(b => b.slice(1))], xs = all.map(p => p[0]), zs = all.map(p => p[2]);
  const [left, right, low, high] = [Math.max(...xs), Math.min(...xs), Math.min(...zs), Math.max(...zs)], scale = Math.min((W - 30) / (left - right || 1), (H - 30) / (high - low || 1));
  const x = p => W / 2 - (p[0] - (left + right) / 2) * scale, y = p => H / 2 - (p[2] - (low + high) / 2) * scale;
  g.fillStyle = g.strokeStyle = '#6b7459';
  const triangles = preview.Hull?.Triangles ?? [];
  g.beginPath();
  for (let i = 0; i < triangles.length; i += 3) {
    const [a, b, c] = [corners[triangles[i]], corners[triangles[i + 1]], corners[triangles[i + 2]]];
    // One way round, so that they add up to one shape.
    const turned = (x(b) - x(a)) * (y(c) - y(a)) - (y(b) - y(a)) * (x(c) - x(a)) < 0;
    for (const [k, p] of (turned ? [a, c, b] : [a, b, c]).entries()) if (k) g.lineTo(x(p), y(p)); else g.moveTo(x(p), y(p));
    g.closePath();
  }
  g.fill();
  for (const [part, a, b] of boxes) {
    const [r, green, blue] = KINDS[kindOf(part.Category)][1].map(c => Math.round(255 * c));
    g.fillStyle = `rgb(${r} ${green} ${blue} / .55)`;
    g.strokeStyle = `rgb(${r} ${green} ${blue})`;
    const box = [Math.min(x(a), x(b)), Math.min(y(a), y(b)), Math.abs(x(a) - x(b)), Math.abs(y(a) - y(b))];
    g.fillRect(...box);
    g.strokeRect(...box);
  }
}

/** The templates by their id, and with them the components, which say what template a part is adjusted by. */
export function templatesOf(forces) {
  const templates = new Map([...(forces?.KitTemplates ?? []), ...(forces?.Fittings ?? [])].map(t => [t.Id, t]));
  templates.parts = new Map((forces?.Components ?? []).map(c => [c.Id, c]));
  return templates;
}

/** The view of a GroundDesigner: update(designer) shows its unit as it stands. */
export class Ground3d extends Viewer3d {
  constructor() {
    super({ label: 'The unit', option: 'Armour thickness', flat: paintGround, build: (preview, view) => buildGround(preview, view, this.templates) });
    this.templates = templatesOf(null);
  }

  update(designer) {
    this.templates = templatesOf(designer.forces);
    this.show(designer.ctx, designer.unit.parts.length ? { Ground: { ...designer.spec(), Name: 'preview' } } : null, 'Add parts to see the unit.');
  }
}
