// The page's words for march forecasts, without a browser: reads an array of GroundMarchForecast and writes what the page says of each.
// Usage: node BrowserMarchText.mjs <folder of the page's modules>

import { pathToFileURL } from 'node:url';

globalThis.document = { addEventListener() {} };
globalThis.addEventListener = () => {};
globalThis.window = globalThis;
globalThis.localStorage = { getItem() { return null; }, setItem() {} };

const { marchText } = await import(pathToFileURL(`${process.argv[2]}/ground.js`));
let text = '';
for await (const chunk of process.stdin) text += chunk;
process.stdout.write(JSON.stringify(JSON.parse(text).map(marchText)));
