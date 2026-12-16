// A/B in the running copy: alternates variants and reports paired means. import { ab } or see usage below.
import { call } from './perf.mjs';
export async function ab(name, on, off, { rounds = 3, seconds = 5 } = {}) {
  const a = [], b = [];
  const run = async f => typeof f === 'function' ? f() : f && call('eval', { code: f }, 120);
  for (let i = 0; i < rounds; i++) {
    await run(off); await call('eval', { code: 'yield return P.Seconds(1f);' }); a.push(await call('measure', { seconds }));
    await run(on); await call('eval', { code: 'yield return P.Seconds(1f);' }); b.push(await call('measure', { seconds }));
  }
  await run(off);
  const m = (l, k) => l.reduce((s, x) => s + x[k], 0) / l.length;
  const A = m(a, 'meanMs'), B = m(b, 'meanMs');
  console.log(`${name.padEnd(44)} off ${A.toFixed(2)} ms  on ${B.toFixed(2)} ms  saves ${(A - B).toFixed(2)} ms  (${(1000 / A).toFixed(0)} -> ${(1000 / B).toFixed(0)} fps)  off[${a.map(x => x.meanMs).join(' ')}] on[${b.map(x => x.meanMs).join(' ')}]`);
  return { name, off: A, on: B };
}
