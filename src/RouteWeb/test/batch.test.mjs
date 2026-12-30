import test from 'node:test'
import assert from 'node:assert/strict'
import { plantTransform, planBatch } from '../src/batch.ts'

const origin = { X:11000, Y:-500, Z:4900 }
const scene = { geometry:{
  DirectionResolved:true, GridAnchor:{ X:9500, Y:1476, Z:0 }, UpstreamEndpoint:origin,
  NumericAxisIsX:false, Diagonal:18000, Segments:[{ Start:origin, End:{...origin, Z:200} }],
  BatchPlacement:{ IncreasingNumbers:false, IncreasingLetters:true, NumberMm:57600,
    LetterMm:24000, ElevationShift:7800, Precise:true }
} }

test('surveyed origin, grid handedness and bus height are applied once', () => {
  const project = plantTransform(scene.geometry)
  assert.deepEqual(project(origin), [59.576,12.7,-25.5])
  const rotated = plantTransform({ ...scene.geometry, NumericAxisIsX:true, GridAnchor:{ X:9024,Y:1000 },
    BatchPlacement:{ ...scene.geometry.BatchPlacement, IncreasingNumbers:true, IncreasingLetters:false } })
  assert.deepEqual(rotated(origin), project(origin))
  assert.deepEqual(project({ ...origin, Z:0 }),[59.576,7.8,-25.5])
})
test('same names remain independent; absent frames, failed loads and unlocated routes are distinct', () => {
  const rows = Array.from({length:6},(_,index) => ({ index, circuit:'DIW Heater', ready:index!==3 }))
  const loose = { geometry:{ ...scene.geometry, BatchPlacement:null } }
  const other = { geometry:{ ...scene.geometry, DirectionResolved:false } }
  const plan = planBatch(rows,new Map([[0,scene],[1,loose],[2,other],[5,scene]]))
  assert.deepEqual(plan.placed.map(x => x.row.index), [0,5])
  assert.equal(plan.precise,2)
  assert.equal(plan.separate.length,2)
  assert.notDeepEqual(plan.separate[0].map(origin),plan.separate[1].map(origin))
  assert.equal(plan.failed,1)
  assert.equal(plan.badges.get(3),'无线段')
  assert.equal(plan.badges.get(4),'载入失败')
})
test('an extreme rise remains selectable and dimensionally unchanged', () => {
  const rows = Array.from({length:3},(_,index) => ({ index, ready:true }))
  const extreme = { geometry:{...scene.geometry, Segments:[{ Start:origin, End:{...origin,Z:1002700} }] } }
  const plan = planBatch(rows,new Map([[0,scene],[1,extreme],[2,scene]]))
  assert.equal(plan.placed.length,3)
  assert.deepEqual(plan.tall.map(x => x.row.index), [1])
  assert.equal(plan.badges.get(1),'竖向超长')
  assert.equal(plan.tall[0].map(extreme.geometry.Segments[0].End)[1],1010.5)
  assert.equal(planBatch(rows,new Map([[0,extreme],[1,extreme],[2,scene]])).tall.length,0)
})
