import test from 'node:test'
import { strict as assert } from 'node:assert'
import { readFileSync } from 'node:fs'
import { anchorMatch, localPoint, parseSurvey, planPosition, searchSurvey, trustedPoint } from '../src/survey.ts'
const file = new URL('./synthetic-survey.tsv',import.meta.url)
const data = parseSurvey(readFileSync(file,'utf8'))
const item = data.byKey.get('DEMO-BUSA-83')
const match = { ...item, port: true, bl: 4900, anchored: true }

test('only axes, panels, buses and numbered ports are accepted', () => {
  assert.equal(data.panels.length,3)
  assert.equal(data.ports.length,9)
  assert.equal(data.buses.length,2)
  assert.equal(data.byKey.size,14)
  assert.equal(data.buses.reduce((n,b) => n+b.ports.length,0),9)
  assert.equal(data.axes.size,2)
  assert.throws(() => parseSurvey('FAB\t1\nT\tTRAY'))
  assert.throws(() => parseSurvey('FAB\t1\nS\t1'))
})

test('measured cabinet centres and rotations retain survey precision', () => {
  const p = data.byKey.get('DEMO-BAY-PP-03')
  assert.deepEqual([p.x,p.y,p.dx,p.dy],[38078.75,34150.125,-321.25,550.125])
  assert.equal(data.byKey.get('DEMO-AUX-PP-01').rotation,178.125)
  for (const panel of data.panels) {
    const [n,l] = panel.axis.split('/')
    const [xs,ys] = data.axes.get(panel.floor)
    assert.ok(Math.abs(xs.get(n) + panel.dx - panel.x) < 1e-6,panel.key)
    assert.ok(Math.abs(ys.get(l) + panel.dy - panel.y) < 1e-6,panel.key)
  }
})

test('all offsets are tied to the right floor axes within one millimetre', () => {
  for (const p of [...data.panels,...data.ports]) {
    const [n,l] = p.axis.split('/')
    const [xs,ys] = data.axes.get(p.floor)
    assert.ok(Math.abs(xs.get(n) + p.dx - p.x) <= 1,p.key)
    assert.ok(Math.abs(ys.get(l) + p.dy - p.y) <= 1,p.key)
  }
  assert.deepEqual(planPosition(item),[34500,25200,4900])
  assert.deepEqual(planPosition(data.byKey.get('DEMO-DECK-PP-02')),[4050,62800,0])
})

test('lookup separates floors, upstream numbering, ratings and exact matches', () => {
  const find = (t,f=0,k='all') => searchSurvey(data,t,f,k)
  assert.equal(find('demo-busa-1600a-083（8/F）')[0],item)
  assert.equal(find('DEMO-BUSA 083')[0],item)
  assert.equal(find('DEMO - BUSA - 1600A - 83 (8/F)')[0],item)
  assert.equal(find('demo-busa-8')[0].key,'DEMO-BUSA-8')
  assert.equal(find('DEMO-BUSA')[0],item.bus)
  assert.equal(find('DEMO-BUSA-83',1).length,0)
  assert.equal(find('DEMO-DECK-PP-02',2,'panel')[0].ref,'U001')
  assert.ok(find('8/F',2,'port').includes(item))
  assert.equal(find('UP008',2,'panel').length,0)
})

test('rejected, ambiguous and divergent custom imports never silently attach to the plant', () => {
  assert.equal(anchorMatch(data,match),item)
  for (const changed of [{anchored:false},{axis:'7/G'},{floor:1},{dx:896},{dy:1210},{bl:null},{bl:4500},{port:false}])
    assert.equal(anchorMatch(data,{ ...match, ...changed }),null)
  const weak = data.ports.filter(p => !trustedPoint(p))
  assert.equal(weak.length,1)
  for (const p of weak) assert.equal(anchorMatch(data,{ ...p, port:true, anchored:true, bl:p.bus.bl }),null)
})

test('CAD axis rotation and height conversion use the upstream point once', () => {
  const origin = {X:300,Y:400,Z:4900}
  assert.deepEqual(localPoint({X:1300,Y:-1600,Z:7800},origin,false),[2,2.9,-1])
  assert.deepEqual(localPoint({X:2300,Y:-600,Z:7800},origin,true),[2,2.9,-1])
})
