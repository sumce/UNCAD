// Internal, offline build. Parse the Web3D data island only, never run its scripts.
import { readFileSync, writeFileSync } from 'node:fs';
import { gzipSync } from 'node:zlib';
import { strict as assert } from 'node:assert';

if (!process.argv[2]) throw Error('Usage: node scripts/build-fab-reference.mjs <Web3D/index.html>');
const html = readFileSync(process.argv[2], 'utf8');
const island = html.match(/<script type="application\/json" id="data">([\s\S]*?)<\/script>/);
assert(island, 'Missing survey');
const { axes, groups, panels, table } = JSON.parse(island[1]);
const rows = ['FAB\t1'];
const row = (...values) => {
  assert(values.every(v => v != null && !/[\t\n\r]/.test(String(v))), 'Bad field');
  rows.push(values.join('\t'));
};
const names = new Set();
const integer = n => { assert(Number.isSafeInteger(n) && Math.abs(n) <= 1000000); return n; };
const norm = k => k.normalize('NFKC').trim().toUpperCase();
const key = name => {
  const id = norm(name);
  assert(/^[A-Z0-9]+-[A-Z0-9]+(?:-PP)?-\d+$/.test(id) && !names.has(id), id);
  names.add(id);
  return id;
};
function point(z, axis, dx, dy, x, y, panel = false) {
  const [n, l] = norm(axis).split('/');
  assert(z === 0 || z === 1);
  const baseX = axes[z][0].find(a => norm(a[0]) === n)[1];
  const baseY = axes[z][1].find(a => norm(a[0]) === l)[1];
  assert(Math.abs(baseX + integer(dx) - x) <= 1);
  assert(Math.abs(baseY + integer(dy) - y) <= 1);
  if (!panel) return [2-z, norm(axis), dx, dy, integer(x), integer(y)];
  // The cabinet survey reports rounded axis offsets and millimetres to three
  // decimals at the centre. Keep CAD and the Web view at that same centre.
  for (const mm of [x, y])
    assert(Number.isFinite(mm) && Math.abs(mm) <= 1000000 && +mm.toFixed(3) === mm);
  return [2-z, norm(axis), +(x-baseX).toFixed(3), +(y-baseY).toFixed(3), x, y];
}
for (const [z, plan] of axes.entries())
  for (const [k, lines] of plan.entries())
    for (const [a, v] of lines) row('A', 2-z, k, norm(a), integer(v));
for (const p of panels) {
  assert(/^[UL]\d+$/.test(p.id));
  assert(Number.isFinite(p.rot) && Math.abs(p.rot) <= 360);
  row('P', key(p.name), p.id, ...point(p.z,p.axis,p.dx,p.dy,p.x,p.y,true), p.rot);
}
let buses = 0, ports = 0;
for (const g of groups) for (const f of g.feeds) {
  if (!f.ports.some(p => p[0])) continue;
  assert(/^[UL]P\d+$/.test(g.id) && (g.v === 1 || g.v === 0));
  assert(f.bl == null || (Number.isFinite(f.bl) && f.bl >= 0 && f.bl < 100));
  row('B', norm(f.name), g.id, 2-g.z, g.v, ...[f.center,f.start,f.end].map(integer), f.bl ?? '');
  buses++;
  for (const [n,x,y,a,side,dx,dy,status,,source,kind] of f.ports) {
    if (!n) continue;
    row('S', key(f.name+'-'+n), g.id, ...point(g.z,table[a],dx,dy,x,y), table[kind],
      table[side], table[status], table[source]);
    ports++;
  }
}
assert.deepEqual([panels.length,buses,ports], [468,267,35151]);
const bytes = gzipSync(rows.join('\n')+'\n',{level:9});
const dest = new URL('../src/UNCAD/Resources/FabReference.tsv.gz',import.meta.url);
writeFileSync(dest,bytes);
console.log({ panels:panels.length, buses, ports, bytes:bytes.length });
