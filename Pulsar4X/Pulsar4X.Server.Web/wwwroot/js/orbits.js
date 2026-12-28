// Where things are at a given moment, from the orbits the server sent once (it does not stream positions). The same sums as the
// desktop client's SnapshotOrbits.cs. Lengths in metres, angles in radians, times in Unix milliseconds of game time.

import { num, time } from './format.js';

const TWO_PI = 2 * Math.PI;

/** Eccentric anomaly (hyperbolic anomaly when e >= 1) from the mean anomaly. */
export function anomaly(meanAnomaly, e) {
  if (e < 1) {
    let m = meanAnomaly % TWO_PI;
    if (m > Math.PI) m -= TWO_PI; else if (m < -Math.PI) m += TWO_PI;
    let x = e < 0.8 ? m : Math.PI * Math.sign(m || 1);
    for (let i = 0; i < 30; i++) {
      const step = (x - e * Math.sin(x) - m) / (1 - e * Math.cos(x));
      x -= step;
      if (Math.abs(step) < 1e-12) break;
    }
    return x;
  }
  let x = Math.asinh(meanAnomaly / e);
  for (let i = 0; i < 50; i++) {
    const step = (e * Math.sinh(x) - x - meanAnomaly) / (e * Math.cosh(x) - 1);
    x -= step;
    if (Math.abs(step) < 1e-12) break;
  }
  return x;
}

/** The orbit as the few numbers drawing needs, worked out once per snapshot. Null when there is nothing to propagate. */
export function toConic(orbit) {
  if (!orbit || !(num(orbit.StandardGravParameter) > 0)) return null;
  const a = num(orbit.SemiMajorAxisM), e = num(orbit.Eccentricity);
  const node = num(orbit.LongitudeOfAscendingNodeRad), peri = num(orbit.ArgumentOfPeriapsisRad), inc = num(orbit.InclinationRad);
  const cn = Math.cos(node), sn = Math.sin(node), cp = Math.cos(peri), sp = Math.sin(peri), ci = Math.cos(inc);
  const b = Math.abs(a) * Math.sqrt(Math.abs(1 - e * e));
  return {
    a, e, b,
    // The orbit plane's axes (toward periapsis, and a quarter turn on) seen from above the system.
    px: cn * cp - sn * sp * ci, py: sn * cp + cn * sp * ci,
    qx: -cn * sp - sn * cp * ci, qy: -sn * sp + cn * cp * ci,
    meanAnomaly: num(orbit.MeanAnomalyAtEpochRad), meanMotion: num(orbit.MeanMotionRadPerSec), epoch: time(orbit.Epoch),
    parent: orbit.ParentId ?? null, soi: num(orbit.ParentSoiRadiusM),
  };
}

export function anomalyAt(conic, at) {
  return anomaly(conic.meanAnomaly + conic.meanMotion * (at - conic.epoch) / 1000, conic.e);
}

/** The point of the orbit at this eccentric anomaly, relative to the body it goes around. */
export function pointAt(conic, x) {
  const { a, e, b } = conic;
  const along = e < 1 ? a * (Math.cos(x) - e) : Math.abs(a) * (e - Math.cosh(x));
  const across = e < 1 ? b * Math.sin(x) : b * Math.sinh(x);
  return { x: along * conic.px + across * conic.qx, y: along * conic.py + across * conic.qy };
}

/**
 * Points along the orbit, relative to the body it goes around, closest together near where the entity is now, so the line still
 * runs through it when the map is zoomed far in.
 */
export function samplePath(conic, at, steps = 128) {
  const now = anomalyAt(conic, at);
  const points = [];
  if (conic.e < 1) {
    for (let i = -steps / 2; i <= steps / 2; i++) {
      const t = i / (steps / 2);
      points.push(pointAt(conic, now + Math.PI * Math.sign(t) * Math.abs(t) ** 2.5));
    }
    return points;
  }
  // An open orbit: from here to the edge of the parent's sphere of influence, both ways.
  const reach = Number.isFinite(conic.soi) && conic.soi > 0 ? conic.soi : Math.abs(conic.a) * 40;
  const edge = Math.acosh(Math.max(1, (reach / Math.abs(conic.a) + 1) / conic.e));
  for (let i = 0; i <= steps; i++) points.push(pointAt(conic, -edge + 2 * edge * i / steps));
  return points;
}

/** The entity's position in its system. `system.entities` is a Map by id; `memo` holds this frame's answers. */
export function positionOf(entity, system, at, memo = new Map(), depth = 0) {
  const known = memo.get(entity.id);
  if (known) return known;
  const from = id => {
    const parent = id == null || depth > 12 ? null : system.entities.get(id);
    return parent && parent !== entity ? positionOf(parent, system, at, memo, depth + 1) : { x: 0, y: 0 };
  };

  let result;
  const line = entity.views.LinearMotionView, position = entity.views.PositionView;
  if (entity.conic) {
    const rel = pointAt(entity.conic, anomalyAt(entity.conic, at)), base = from(entity.conic.parent);
    result = { x: base.x + rel.x, y: base.y + rel.y };
  } else if (line) {
    const seconds = (at - time(line.Epoch)) / 1000, base = from(line.ParentId);
    result = {
      x: base.x + num(line.RelativePosition.X) + num(line.Velocity.X) * seconds,
      y: base.y + num(line.RelativePosition.Y) + num(line.Velocity.Y) * seconds,
    };
  } else if (position && system.entities.get(position.ParentId)?.kind === 'Ship') {   // a hull in tow hangs off its tug
    const base = from(position.ParentId);
    result = { x: base.x + num(position.RelativePosition.X), y: base.y + num(position.RelativePosition.Y) };
  } else {
    result = position ? { x: num(position.AbsolutePosition.X), y: num(position.AbsolutePosition.Y) } : { x: 0, y: 0 };
  }
  memo.set(entity.id, result);
  return result;
}
