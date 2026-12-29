// The page's ground figures without a browser: reads { Forces, Units: [{ Name, Preview }] } and says what the mesh of each unit is like.
// Usage: node BrowserGroundFigures.mjs <folder of the page's modules>

import { pathToFileURL } from 'node:url';

globalThis.document = { addEventListener() {} };
globalThis.addEventListener = () => {};
globalThis.window = globalThis;
globalThis.localStorage = { getItem() { return null; }, setItem() {} };

const { buildGround, templatesOf } = await import(pathToFileURL(`${process.argv[2]}/ground-3d.js`));
let text = '';
for await (const chunk of process.stdin) text += chunk;
const { Forces, Units } = JSON.parse(text);
const templates = templatesOf(Forces);

process.stdout.write(JSON.stringify(Units.map(({ Name, Preview }) => {
  const { mesh, legend } = buildGround(Preview, { option: false }, templates);
  // The hull is made first; the parts are the last items, in the order of the preview.
  const first = mesh.items.length - Preview.Parts.length;
  const parts = Preview.Parts.map((part, i) => {
    const low = [Infinity, Infinity, Infinity], high = [-Infinity, -Infinity, -Infinity];
    let triangles = 0;
    mesh.owners.forEach((owner, t) => {
      if (owner !== first + i) return;
      triangles++;
      for (let k = 0; k < 9; k++) { const at = mesh.positions[9 * t + k]; low[k % 3] = Math.min(low[k % 3], at); high[k % 3] = Math.max(high[k % 3], at); }
    });
    return { slot: part.Slot, name: mesh.items[first + i].name, triangles, low, high };
  });
  return { name: Name, finite: [...mesh.positions, ...mesh.normals, ...mesh.colours].every(Number.isFinite), legend: legend.map(l => l[0]), parts };
})));
