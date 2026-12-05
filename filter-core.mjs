// MIDI filter core: decides which incoming messages get forwarded. Pure logic, no I/O,
// so the same code runs in the browser page and in tests over recorded logs.
//
// Rules, in order:
//   ignored  - keys marked "Ignoruj" in the mapper (signals that belong to no control)
//   blocked  - keys marked "Uszkodzona"
//   burst    - many different controls report within a few ms: the controller is re-sending
//              everything (seen when the faulty control moves). No hand moves 8 controls in 15 ms.
//   twin     - two different controls change to the same value within a few ms: they are reading
//              one shared signal (seen on CC3 + CC4 when the faulty control moves).
//   drift    - only for keys marked as drifting: a change passes when the control moved at least
//              driftMin steps within driftWindow ms (a hand), and for driftActive ms after that
//              (settling). Slow creep of a worn slider (1 step per 0.3-1.5 s) does not pass.
//   repeat   - same value as the last forwarded one for that key (noise chatter, re-sends).
// Messages wait `delayMs` before a decision, so a burst or twin is seen before its first messages go out.

export const DEFAULTS = { delayMs: 5, burstWindow: 15, burstMin: 8, burstHold: 300, twinMs: 3, twinTol: 1, twinHold: 300, driftWindow: 250, driftMin: 2, driftActive: 300 };

export function createFilter(options = {}, forward = () => {}, drop = () => {}) {
  const cfg = { ...DEFAULTS };
  for (const k of Object.keys(DEFAULTS)) if (Number.isFinite(options[k])) cfg[k] = options[k];
  const ignored = new Set(options.ignored || []);
  const toKey = (b) => (typeof b === 'string' ? b : `${b.kind}:${b.ch}:${b.num}`);
  const blocked = new Set((options.blocked || []).map(toKey));
  const drift = new Set((options.drift || []).map(toKey));
  const driftHist = new Map();   // key -> [{t, v}] raw values over the last driftWindow
  const driftActive = new Map(); // key -> active-until time

  const pending = [];            // messages waiting for a decision, in arrival order
  const recent = [];             // non-ignored messages inside the burst window
  const recentChanges = [];      // value changes inside the twin window
  const lastRaw = new Map();     // key -> last value seen from the controller
  const lastOut = new Map();     // key -> last value forwarded
  const bursts = [];             // [start, end] time ranges
  const twins = new Map();       // key -> [start, end]
  const stats = { in: 0, forwarded: 0, ignored: 0, blocked: 0, burst: 0, twin: 0, drift: 0, repeat: 0, bursts: 0, twinEvents: 0 };
  const events = [];             // burst / twin detections, for the log

  function addRange(list, start, end) {
    const last = list[list.length - 1];
    if (last && start <= last[1]) { last[1] = Math.max(last[1], end); return false; }
    list.push([start, end]); return true;
  }

  function input(m) {
    stats.in++;
    pending.push(m);
    if (ignored.has(m.key) || blocked.has(m.key)) return;

    recent.push(m);
    while (recent.length && recent[0].t < m.t - cfg.burstWindow) recent.shift();
    const distinct = new Set(recent.map((r) => r.key));
    if (distinct.size >= cfg.burstMin) {
      if (addRange(bursts, recent[0].t, m.t + cfg.burstHold)) { stats.bursts++; events.push({ type: 'burst', t: m.t, keys: [...distinct] }); }
    }

    if (lastRaw.get(m.key) !== m.v) {
      while (recentChanges.length && recentChanges[0].t < m.t - cfg.twinMs) recentChanges.shift();
      for (const o of recentChanges) {
        if (o.key !== m.key && Math.abs(o.v - m.v) <= cfg.twinTol) {
          for (const k of [o.key, m.key]) {
            const r = twins.get(k);
            if (r && o.t <= r[1]) r[1] = Math.max(r[1], m.t + cfg.twinHold);
            else twins.set(k, [o.t, m.t + cfg.twinHold]);
          }
          stats.twinEvents++; events.push({ type: 'twin', t: m.t, keys: [o.key, m.key], v: m.v });
        }
      }
      recentChanges.push(m);
    }
    lastRaw.set(m.key, m.v);
  }

  const inBurst = (t) => bursts.some(([a, b]) => t >= a && t <= b);

  // Speed gate for drifting keys. Uses raw values (as they arrived), not forwarded ones.
  function driftPasses(m) {
    let h = driftHist.get(m.key);
    if (!h) { h = []; driftHist.set(m.key, h); }
    h.push({ t: m.t, v: m.v });
    let old = h[0];
    for (const x of h) { if (x.t <= m.t - cfg.driftWindow) old = x; else break; }
    while (h.length > 2 && h[1].t <= m.t - cfg.driftWindow) h.shift();
    if (Math.abs(m.v - old.v) >= cfg.driftMin) { driftActive.set(m.key, m.t + cfg.driftActive); return true; }
    return m.t <= (driftActive.get(m.key) ?? -1);
  }

  function decide(m) {
    let why = null;
    if (ignored.has(m.key)) why = 'ignored';
    else if (blocked.has(m.key)) why = 'blocked';
    else if (inBurst(m.t)) why = 'burst';
    else { const r = twins.get(m.key); if (r && m.t >= r[0] && m.t <= r[1]) why = 'twin'; }
    if (!why && drift.has(m.key) && !driftPasses(m)) why = lastOut.get(m.key) === m.v ? 'repeat' : 'drift';
    if (!why && lastOut.get(m.key) === m.v) why = 'repeat';
    if (why) { stats[why]++; drop(m, why); return; }
    lastOut.set(m.key, m.v); stats.forwarded++; forward(m);
  }

  // Release every message older than delayMs. Call this often (every few ms) with the current time.
  function process(now) {
    while (pending.length && pending[0].t <= now - cfg.delayMs) decide(pending.shift());
    while (bursts.length > 1 && bursts[0][1] < now - 1000) bursts.shift();
  }

  return {
    cfg, stats, events,
    input, process,
    flush: (now = Infinity) => { process(now); while (pending.length) decide(pending.shift()); },
    setIgnored: (keys) => { ignored.clear(); keys.forEach((k) => ignored.add(k)); },
    setBlocked: (keys) => { blocked.clear(); keys.forEach((k) => blocked.add(toKey(k))); },
    setDrift: (keys) => { drift.clear(); keys.forEach((k) => drift.add(toKey(k))); },
  };
}
