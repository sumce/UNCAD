// Projection and collision checks in CSS pixels. A segment label may only flip across its own line.
export type Point2 = { x: number, y: number }
export type Box = Point2 & { w: number, h: number, c: number, s: number }
export function box(x: number, y: number, w: number, h: number, angle = 0): Box {
  return { x, y, w, h, c: Math.cos(angle), s: Math.sin(angle) }
}

// Test separating axes of both rotated boxes. Screen-aligned bounding boxes would hide
// the annotation on the opposite side of a diagonal cable.
export function overlaps(a: Box, b: Box, gap = 2): boolean {
  const x = b.x - a.x, y = b.y - a.y
  const dot = Math.abs(a.c * b.c + a.s * b.s), cross = Math.abs(a.c * b.s - a.s * b.c)
  return Math.abs(a.c*x + a.s*y) < (a.w + b.w*dot + b.h*cross)/2 + gap &&
    Math.abs(a.c*y - a.s*x) < (a.h + b.h*dot + b.w*cross)/2 + gap &&
    Math.abs(b.c*x + b.s*y) < (b.w + a.w*dot + a.h*cross)/2 + gap &&
    Math.abs(b.c*y - b.s*x) < (b.h + a.h*dot + a.w*cross)/2 + gap
}

export function position(point: Point2, w: number, h: number, angle: number,
  kind: 'pin' | 'run' | 'length' | 'gap' | 'other', used: Box[], width: number, height: number): Box | null {
  const c = Math.cos(angle), s = Math.sin(angle)
  const bw = (Math.abs(w*c) + Math.abs(h*s))/2, bh = (Math.abs(h*c) + Math.abs(w*s))/2
  const fixed = kind === 'length' || kind === 'run'
  const side = kind === 'run' ? 17 : -17
  const offsets = fixed ? [side,-side] : kind === 'pin' ? [-36,36,-68,68] : kind === 'gap' ? [] : [0]
  let least: Box | null = null, score = Infinity
  function tryAt(x: number, y: number) {
    if (x-bw < 4 || x+bw > width-4 || y-bh < 4 || y+bh > height-4) return false
    const candidate = box(x,y,w,h,angle)
    let n = 0
    for (const other of used) if (overlaps(candidate,other)) n++
    if (n < score) { score = n; least = candidate }
    return n === 0
  }
  for (const delta of offsets)
    if (tryAt(point.x-s*delta, point.y+c*delta)) return least
  // Keep a missing-label pin beside its vertical dashes even at high zoom.
  if (kind === 'pin' || kind === 'gap') {
    for (const dx of [-w/2-36, w/2+36])
      for (const dy of [-30,30,0,-62,62])
        if (tryAt(point.x+dx,point.y+dy)) return least
  }
  return fixed || kind === 'pin' || kind === 'gap' ? least : null
}
