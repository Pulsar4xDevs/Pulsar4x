// Runs the browser's ship designer against the design data a browser is sent.
import fs from 'node:fs';
import { pathToFileURL } from 'node:url';

class Element {
  constructor(tag) { this.tag = tag; this.children = []; this.attrs = {}; this.dataset = {}; this.listeners = {}; this.style = {}; }
  append(...children) { this.children.push(...children); }
  setAttribute(name, value) { this.attrs[name] = value; }
  addEventListener(name, listener) { this.listeners[name] = listener; }
  replaceChildren(...children) { this.children = children; }
  contains() { return false; }
  querySelector() { return null; }
  getContext() { return null; }
}
globalThis.document = { createElement: tag => new Element(tag), createElementNS: (ns, tag) => new Element(tag), activeElement: null, addEventListener() {} };
globalThis.addEventListener = () => {};
globalThis.window = globalThis;
globalThis.localStorage = { getItem() { return null; }, setItem() {} };

const input = JSON.parse(fs.readFileSync(0, 'utf8'));
const { ShipDesigner } = await import(pathToFileURL(process.argv[2]).href);

function all(element, result = []) {
  if (Array.isArray(element)) { for (const e of element) all(e, result); return result; }
  if (element && typeof element === 'object') {
    result.push(element);
    for (const c of element.children ?? []) all(c, result);
  }
  return result;
}

const commands = [];
let stateIndex = 0;
const designer = new ShipDesigner({
  request: async op => op === 'designData' ? { Json: input.Json } : {},
  designs: () => input.Designs,
  factionId: () => input.Faction,
  command: async command => { commands.push(command); return { Accepted: true }; },
  say() {},
});
await designer.loadArmors();

async function state() {
  const elements = all(designer.layout());
  const label = elements.find(e => e.tag === 'label' && e.attrs.for === 'dz-thick');
  const field = elements.find(e => e.attrs.id === 'dz-thick');
  designer.preview = null;
  const estimate = designer.sums();
  if (input.Previews) {
    designer.previewKey = JSON.stringify(designer.previewSpec());
    designer.preview = input.Previews[stateIndex];
  }
  stateIndex++;
  const sums = designer.sums();
  await designer.save();
  return {
    thickness: designer.thickness,
    armorId: designer.armorId,
    armorMass: sums.armorMass,
    estimatedArmorMass: estimate.armorMass,
    total: sums.total,
    volume: sums.volume,
    label: label?.children.join(''),
    min: field?.attrs.min,
    max: field?.attrs.max ?? null,
    step: field?.attrs.step,
    inputValue: field?.value,
    preview: designer.previewSpec(),
    command: commands.at(-1),
  };
}

const stock = input.Designs.ShipDesigns.find(s => s.Name === 'Newton Tug');
for (const p of stock.Parts) for (let i = 0; i < p.Count; i++) designer.add(p.DesignId);
const fresh = await state();

function change(value) {
  const field = all(designer.layout()).find(e => e.attrs.id === 'dz-thick');
  field.listeners.change({ target: { value: String(value) } });
}
change(input.Thickness ?? 6);
const edited = await state();
change(0);
const bare = await state();

designer.load(stock, false);
const held = await state();
designer.load(stock, true);
const copy = await state();

clearTimeout(designer.wait);
process.stdout.write(JSON.stringify({ fresh, edited, bare, held, copy }));
process.exit(0);
