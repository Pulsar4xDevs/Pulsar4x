// The ship designer's 3D view: the armour skin, and each component in the shape and the place that the layout gives it. The server
// works both out (Web3dPreview.cs), from the same damage model as the desktop's 3D view.

import { Mesh, Viewer3d, sizeText } from './webgl-engine.js';

/** The desktop's colours (PartColours). */
const CATEGORIES = {
  Weapon: ['Weapons', [0.90, 0.20, 0.25]],
  Magazine: ['Magazines', [0.95, 0.30, 0.80]],
  Engine: ['Engines', [0.95, 0.50, 0.15]],
  FuelTank: ['Fuel', [0.25, 0.80, 0.35]],
  Reactor: ['Power', [0.70, 0.45, 0.95]],
  Bridge: ['Crew and bridge', [0.30, 0.55, 1.00]],
  Sensor: ['Sensors', [0.25, 0.85, 0.90]],
  Cargo: ['Cargo', [0.60, 0.45, 0.28]],
  Structure: ['Structure', [1.00, 0.85, 0.30]],
  HullSection: ['Hull sections', [0.72, 0.76, 0.84]],
  Other: ['Other', [0.58, 0.60, 0.66]],
};
const ARMOUR = [0.55, 0.62, 0.72], DOOR = [0.40, 0.44, 0.50];

/** Puts a skin into a mesh, each kind of plate an item of its own. `colour` and `detail` are of a plate. */
export function skin(mesh, hull, colour, detail, turn = p => p) {
  const { Points: points, Triangles: corners, PlateOf: plateOf } = hull;
  const corner = i => turn([points[3 * corners[i]], points[3 * corners[i] + 1], points[3 * corners[i] + 2]]);
  hull.Plates.forEach((plate, k) => {
    mesh.item({ name: plate.Place, detail: detail(plate), shell: true, hull: true });
    const paint = colour(plate);
    plateOf.forEach((of, t) => { if (of === k) mesh.tri(corner(3 * t), corner(3 * t + 1), corner(3 * t + 2), paint); });
  });
}

export function buildShip(preview) {
  const mesh = new Mesh(), present = new Set();
  if (preview.Hull) skin(mesh, preview.Hull, plate => plate.Place === 'Bay door' ? DOOR : ARMOUR, plate => plate.Layers.join(', '));
  for (const part of preview.Parts) {
    const category = CATEGORIES[part.Category] ? part.Category : 'Other', [name, colour] = CATEGORIES[category];
    present.add(category);
    mesh.item({ name: part.Name, detail: `${name}, ${sizeText(part.Min, part.Max)}`, shell: part.Shell, hull: part.Shell });
    if (part.Solids?.length) for (const solid of part.Solids) mesh.solid(solid, colour);
    else mesh.box(part.Min, part.Max, colour);
  }
  const legend = Object.keys(CATEGORIES).filter(c => present.has(c)).map(c => CATEGORIES[c]);
  return { mesh, legend: preview.Hull ? [['Armour', ARMOUR], ...legend] : legend };
}

/** The view of a ShipDesigner. mount(canvas) puts it before the designer's own side view, and update(designer) shows the class as it stands. */
export class Ship3d extends Viewer3d {
  constructor() { super({ label: 'The class', build: buildShip }); }

  update(designer) {
    const ready = designer.parts.length > 0 && designer.armorId;
    this.show(designer.ctx, ready ? { Ship: {
      DesignId: designer.designId, Components: designer.parts.map(p => ({ ComponentDesignId: p.id, Count: p.count })),
      ArmorId: designer.armorId, ArmorThickness: designer.thickness, Station: designer.station,
    } } : null, designer.parts.length ? '' : 'Add components to see the class.');
  }
}
