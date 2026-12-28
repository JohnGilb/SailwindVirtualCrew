// node report.mjs <loadprof-*.txt> [other]: phases, plugins, long frames; for a deep run also time by mod and method in each phase.
import fs from 'node:fs';
const read = f => fs.readFileSync(f, 'utf8').split('\n').map(l => l.split('\t'));
const files = process.argv.slice(2), all = files.map(read);
const phases = r => Object.fromEntries(r.filter(x => /^PHASE|^SCENE/.test(x[1] || '')).map(x => [x[1], +x[0]]));
const P = all.map(phases); for (const k of Object.keys(P[0])) console.log(k.padEnd(40) + P.map(p => String(p[k]).padStart(8)).join(''));
const pl = all.map(r => Object.fromEntries(r.filter(x => x[1] === 'PLUGIN').map(x => [x[3], +x[2]])));
console.log('\nPLUGINS'); for (const k of Object.keys(pl.at(-1)).sort((a, b) => pl.at(-1)[b] - pl.at(-1)[a]).slice(0, 14)) console.log(k.padEnd(40) + pl.map(p => String(p[k]).padStart(8)).join(''));
for (const [i, r] of all.entries()) {
  console.log('\nFRAMES over 700 ms: ' + files[i].split('/').pop());
  for (const x of r) if (x[1] === 'FRAME' && +x[2] > 700) console.log(x[0].padStart(8), x[2].padStart(7), x[3], x[4] || '');
  const m = r.filter(x => x[1] === 'M').map(x => ({ ph: x[2].startsWith('mod ') ? 'plugins' : x[2], self: +x[3], total: +x[4], n: +x[5], worst: +x[6], kind: x[7], asm: x[8], name: x[9] }));
  for (const ph of new Set(m.map(x => x.ph))) {
    const q = new Map(); for (const x of m.filter(x => x.ph === ph)) { const k = x.kind + ' ' + x.name, o = q.get(k); if (o) { o.self += x.self; o.total += x.total; o.n += x.n; } else q.set(k, { ...x }); }
    const rows = [...q.values()], by = {}; for (const x of rows) by[x.asm] = (by[x.asm] || 0) + x.self;
    console.log(`\n== ${ph}: timed ${Math.round(rows.reduce((s, x) => s + x.self, 0))} ms\nBY OWNER ` + Object.entries(by).sort((a, b) => b[1] - a[1]).slice(0, 18).map(([k, v]) => `${k} ${Math.round(v)}`).join(', '));
    console.log('SELF'); for (const x of rows.sort((a, b) => b.self - a.self).slice(0, 28)) console.log(`${x.self.toFixed(0).padStart(7)} total ${x.total.toFixed(0).padStart(6)} x${String(x.n).padEnd(6)} worst ${x.worst.toFixed(0).padStart(5)} ${x.kind.padEnd(10)} ${x.name}`);
    console.log('TOTAL'); for (const x of rows.sort((a, b) => b.total - a.total).slice(0, 22)) console.log(`${x.total.toFixed(0).padStart(7)} self ${x.self.toFixed(0).padStart(6)} x${String(x.n).padEnd(6)} ${x.kind.padEnd(10)} ${x.name}`);
  }
}
