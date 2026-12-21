// Serves the published browser probe and runs it in headless Chromium (Playwright); prints what the page logs.
// usage: node run-browser.mjs <publish/wwwroot folder>
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
let playwright;
try { playwright = require('playwright'); } catch { playwright = require(require.resolve('playwright', { paths: [process.env.PLAYWRIGHT_PATH || '/usr/lib/node_modules'] })); }

const root = process.argv[2];
const types = { '.html': 'text/html', '.js': 'text/javascript', '.mjs': 'text/javascript', '.wasm': 'application/wasm', '.json': 'application/json', '.dll': 'application/octet-stream', '.dat': 'application/octet-stream' };
const server = createServer(async (req, res) => {
  const path = normalize(join(root, decodeURIComponent(new URL(req.url, 'http://x').pathname)));
  try {
    const body = await readFile(path.endsWith('/') ? join(path, 'index.html') : path);
    res.writeHead(200, { 'content-type': types[extname(path)] || 'application/octet-stream' }); res.end(body);
  } catch { res.writeHead(404); res.end(); }
}).listen(0);
const port = server.address().port;
const browser = await playwright.chromium.launch();
const page = await browser.newPage();
let exit = null;
const done = new Promise(resolve => page.on('console', m => {
  const t = m.text(); console.log(t);
  const e = /^jolt-probe exit (\d+)/.exec(t); if (e) { exit = +e[1]; resolve(); }
}));
page.on('pageerror', e => console.log('pageerror: ' + e.message));
await page.goto(`http://localhost:${port}/index.html`);
await Promise.race([done, new Promise(r => setTimeout(r, 60000))]);
await browser.close(); server.close();
process.exit(exit === 0 ? 0 : 1);
