import test from 'node:test'
import { strict as assert } from 'node:assert'
import { box, overlaps, position } from '../src/labels.ts'

test('run and millimetre labels on a sloping section can both fit', () => {
  const at = {x:300,y:300}
  for (const angle of [0,.22,Math.PI/4,-Math.PI/3,Math.PI/2]) {
    const a = position(at,66,19,angle,'length',[],600,600)
    const b = position(at,110,19,angle,'run',[a],600,600)
    assert.equal(overlaps(a,b),false)
    assert.equal(overlaps(b,a),false)
    assert.equal(overlaps(a,a),true)
    assert.ok(Math.abs((a.x+b.x)/2 - at.x) < 1e-6)
    assert.ok(Math.abs((a.y+b.y)/2 - at.y) < 1e-6)
  }
})

test('missing-length pin keeps the vertical break visible near the edge', () => {
  for (const x of [5,160,316]) {
    const pin = position({x,y:110},76,28,0,'gap',[],320,260)
    assert.ok(pin && Math.abs(pin.x-x) > pin.w/2)
    assert.ok(!overlaps(pin,box(x,110,10,120)))
  }
})

test('line labels flip or stay anchored when space is scarce, only pins can move away', () => {
  const at = {x:110,y:80}
  const a = position(at,54,19,0,'length',[box(110,62,54,19)],240,175)
  assert.equal(a.x,110)
  assert.equal(a.y,97)
  const b = position(at,54,19,0,'length',[box(110,80,160,90)],240,175)
  assert.equal(b.x,110)
  assert.equal(Math.abs(b.y-at.y),17)
  const pin = position(at,65,28,0,'pin',[box(110,80,28,170)],240,175)
  assert.ok(Math.abs(pin.x-at.x)>50)
  assert.equal(position({x:1,y:1},54,19,0,'length',[],240,175),null)
})
