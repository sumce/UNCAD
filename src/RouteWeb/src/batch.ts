import type { OrbitGeometry, Point, Row, SceneData } from './model.ts'

export type Transform = (point: Point) => [number,number,number]
export type PlacedRoute = { row: Row, data: SceneData, map: Transform, tall?: boolean }
export type Batch = {
  placed: PlacedRoute[], separate: PlacedRoute[], scenes: Map<number,SceneData>,
  precise: number, failed: number, badges: Map<number,string>, tall: PlacedRoute[]
}

// Three.js is Y-up. The plant's increasing number and letter axes point along +X and -Z.
// GridAnchor already includes the surveyed cabinet/port offsets or the fitted axis shift.
export function plantTransform(g: OrbitGeometry): Transform | null {
  const at = g.GridAnchor, p = g.BatchPlacement
  if (!at || !p || !g.DirectionResolved || !g.UpstreamEndpoint) return null
  const numberSign = p.IncreasingNumbers ? 1 : -1
  const letterSign = p.IncreasingLetters ? 1 : -1
  return q => {
    const dx = q.X - at.X, dy = q.Y - at.Y
    return [(p.NumberMm + numberSign * (g.NumericAxisIsX ? dx : dy)) / 1000,
      (p.ElevationShift + q.Z) / 1000,
      -(p.LetterMm + letterSign * (g.NumericAxisIsX ? dy : dx)) / 1000]
  }
}

export function planBatch(rows: Row[], scenes: Map<number,SceneData>): Batch {
  const batch: Batch = { placed: [], separate: [], scenes, precise:0, failed:0, badges:new Map(), tall:[] }
  const loose: Array<{ row: Row, data: SceneData, origin: Point }> = []
  let size = 1
  for (const row of rows) {
    const data = scenes.get(row.index), g = data?.geometry
    if (!data || !g?.Segments.length) {
      if (row.ready && !data) batch.failed++
      batch.badges.set(row.index, row.ready && !data ? '载入失败' : '无线段')
      continue
    }
    const map = plantTransform(g)
    if (map) {
      batch.placed.push({ row, data, map })
      if (g.BatchPlacement?.Precise) batch.precise++
      else batch.badges.set(row.index, '估位')
    } else {
      // Without a dependable common coordinate system, keep the routes side by side
      // in a separate view. Never place unrelated local origins on one another.
      batch.badges.set(row.index, '未定位')
      loose.push({ row,data,origin:g.Segments[0].Start })
      size = Math.max(size, g.Diagonal / 1000)
    }
  }
  // Only the initial camera changes. Preserve the full measured geometry, issue a
  // navigable indication, and retain the original extent in the overview.
  const rises = batch.placed.map(route => {
    let lo = Infinity, hi = -Infinity
    for (const s of route.data.geometry!.Segments) {
      lo = Math.min(lo,s.Start.Z,s.End.Z)
      hi = Math.max(hi,s.Start.Z,s.End.Z)
    }
    return hi - lo
  })
  const sorted = [...rises].sort((a,b) => a-b)
  const threshold = Math.max(80000,8 * (sorted[Math.floor(sorted.length / 2)] ?? 0))
  if (rises.length > 2) rises.forEach((rise,i) => {
    if (rise <= threshold) return
    const route = batch.placed[i]
    route.tall = true
    batch.tall.push(route)
    batch.badges.set(route.row.index, '竖向超长')
  })
  const columns = Math.ceil(Math.sqrt(loose.length))
  loose.forEach(({ row,data,origin }, i) => {
    const x = i % columns * size * 2.4, z = Math.floor(i / columns) * size * 2.4
    batch.separate.push({ row, data, map: p => [x + (p.X - origin.X) / 1000,
      (p.Z - origin.Z) / 1000, z - (p.Y - origin.Y) / 1000] })
  })
  return batch
}
