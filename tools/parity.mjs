// Runs the JS filter (filter-core.mjs) over a session log and writes the forwarded stream,
// one "t key v" line per message, for comparison with midi-filter.exe --replay.
// Usage: node tools/parity.mjs <log.ndjson> <config.json> <out.txt>
import { readFileSync, writeFileSync } from 'node:fs';
import { createFilter } from '../filter-core.mjs';

const [log, cfgPath, outPath] = process.argv.slice(2);
const cfg = JSON.parse(readFileSync(cfgPath, 'utf8'));
const lines = [];
const f = createFilter(
  { ignored: cfg.ignored, blocked: cfg.blocked, drift: cfg.drift || [] },
  (m) => lines.push(`${m.t.toFixed(2)} ${m.key} ${m.v}`),
);
for (const l of readFileSync(log, 'utf8').trim().split('\n')) {
  const r = JSON.parse(l);
  if (r.ev !== 'midi') continue;
  f.process(r.pt);
  f.input({ key: r.key, v: r.v, t: r.pt });
}
f.flush();
console.log(JSON.stringify(f.stats));
writeFileSync(outPath, lines.join('\n') + '\n');
