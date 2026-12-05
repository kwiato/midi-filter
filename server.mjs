// Local server for the MIDI mapper: static files + log/state sink. Listens on 127.0.0.1 only.
// Web MIDI needs a secure context; localhost counts.
import { createServer } from 'node:http';
import { readFile, appendFile, writeFile, mkdir } from 'node:fs/promises';
import { extname, join, normalize } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('.', import.meta.url));
const logDir = join(root, 'logs');
const port = Number(process.env.PORT) || 5178;
const types = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.json': 'application/json' };
const MAX_BODY = 8 * 1024 * 1024;

await mkdir(logDir, { recursive: true });

function readBody(req) {
  return new Promise((resolve, reject) => {
    let size = 0; const chunks = [];
    req.on('data', (c) => { size += c.length; if (size > MAX_BODY) { reject(new Error('too large')); req.destroy(); } else chunks.push(c); });
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

createServer(async (req, res) => {
  const url = new URL(req.url, 'http://x');
  try {
    if (req.method === 'POST' && url.pathname === '/log') {
      // session id comes from the page; keep it to safe characters
      const session = (url.searchParams.get('s') || 'unknown').replace(/[^\w.-]/g, '').slice(0, 64);
      const body = await readBody(req);
      if (body) await appendFile(join(logDir, `session-${session}.ndjson`), body.endsWith('\n') ? body : body + '\n');
      res.writeHead(204).end(); return;
    }
    if (req.method === 'POST' && url.pathname === '/state') {
      const body = await readBody(req);
      JSON.parse(body); // refuse anything that is not JSON
      await writeFile(join(root, 'midi-map.json'), body);
      res.writeHead(204).end(); return;
    }
    if (req.method !== 'GET') { res.writeHead(405).end(); return; }
    const path = normalize(decodeURIComponent(url.pathname)).replace(/^([/\\])+/, '');
    const file = join(root, path || 'index.html');
    if (!file.startsWith(root)) { res.writeHead(403).end(); return; }
    const body = await readFile(file);
    res.writeHead(200, { 'content-type': types[extname(file)] || 'application/octet-stream', 'cache-control': 'no-store' });
    res.end(body);
  } catch (err) {
    res.writeHead(err.code === 'ENOENT' ? 404 : 500).end(String(err.message || err));
  }
}).listen(port, '127.0.0.1', () => console.log(`MIDI mapper: http://localhost:${port}/  (logs in ${logDir})`));
