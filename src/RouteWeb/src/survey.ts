import type { Anchor, Point } from './model.ts'

export type SurveyPoint = {
  kind: 'panel' | 'port', key: string, ref: string, floor: number, axis: string,
  dx: number, dy: number, x: number, y: number, rotation: number,
  evidence: string, side: string, status: string, source: string, bus?: Bus
}
export type Bus = {
  kind: 'bus', key: string, ref: string, floor: number, vertical: boolean,
  center: number, start: number, end: number, bl: number | null, ports: SurveyPoint[]
}
export type Equipment = SurveyPoint | Bus
export type Axes = [Map<string, number>, Map<string, number>]
export type Survey = {
  axes: Map<number, Axes>, panels: SurveyPoint[], buses: Bus[], ports: SurveyPoint[],
  byKey: Map<string, Equipment>
}

// The survey is static and deliberately kept outside Vue's deep reactivity.
export function parseSurvey(tsv: string): Survey {
  const lines = tsv.trimEnd().split(/\r?\n/)
  if (lines.shift() !== 'FAB\t1') throw Error('定位库格式不匹配，请重新安装 UNCAD。')
  const survey: Survey = { axes: new Map(), panels: [], buses: [], ports: [], byKey: new Map() }
  let bus: Bus | undefined
  for (const line of lines) {
    const f = line.split('\t')
    if (f[0] === 'A') {
      const floor = +f[1]
      if (!survey.axes.has(floor)) survey.axes.set(floor, [new Map(), new Map()])
      survey.axes.get(floor)![+f[2]].set(f[3], +f[4])
      continue
    }
    const id = { key: f[1], ref: f[2], floor: +f[3] }
    if (survey.byKey.has(id.key)) throw Error('定位编号重复')
    if (f[0] === 'B') {
      bus = { ...id, kind: 'bus', vertical: f[4] === '1', center: +f[5],
        start: +f[6], end: +f[7], bl: f[8] === '' ? null : +f[8] * 1000, ports: [] }
      survey.buses.push(bus)
      survey.byKey.set(id.key, bus)
      continue
    }
    const port = f[0] === 'S'
    if (port ? (!bus || !id.key.startsWith(bus.key + '-') || bus.floor !== id.floor || f.length !== 13)
      : (f[0] !== 'P' || f.length !== 10)) throw Error('定位库记录不完整')
    const point: SurveyPoint = {
      ...id, kind: port ? 'port' : 'panel', axis: f[4], dx: +f[5], dy: +f[6], x: +f[7], y: +f[8],
      rotation: port ? 0 : +f[9], evidence: port ? f[9] : '柜心', side: f[10] ?? '',
      status: f[11] ?? '', source: f[12] ?? '', bus: port ? bus : undefined
    }
    if (port) { bus!.ports.push(point); survey.ports.push(point) }
    else survey.panels.push(point)
    survey.byKey.set(point.key, point)
  }
  return survey
}

export function trustedPoint(p: SurveyPoint): boolean {
  return p.kind === 'panel' || ['本线轮廓', '本线短边', '图面轮廓', '图面短边'].includes(p.evidence)
}

export function anchorMatch(survey: Survey | null, location: Anchor | null): SurveyPoint | null {
  if (!survey || !location?.anchored || !location.key) return null
  const p = survey.byKey.get(location.key)
  if (!p || p.kind === 'bus' || !trustedPoint(p) || (p.kind === 'port') !== location.port
    || p.floor !== location.floor || p.axis !== location.axis
    || Math.abs(p.dx - location.dx) > 1 || Math.abs(p.dy - location.dy) > 1) return null
  if (p.kind === 'port' && (p.bus?.bl == null || location.bl == null || Math.abs(p.bus.bl - location.bl) > 1)) return null
  return p
}

export function planPosition(p: Equipment): [number, number, number] {
  if (p.kind === 'bus') {
    const mid = (p.start + p.end) / 2
    return p.vertical ? [p.center, mid, p.bl ?? 0] : [mid, p.center, p.bl ?? 0]
  }
  return [p.x, p.y, p.bus?.bl ?? 0]
}

// CAD uses millimetres and Z-up. Map to metres, numbers right and letters toward the back.
export function localPoint(p: Point, origin: Point, numericX: boolean): [number, number, number] {
  const dx = (p.X - origin.X) / 1000, dy = (p.Y - origin.Y) / 1000
  return [numericX ? dx : -dy, (p.Z - origin.Z) / 1000, numericX ? dy : -dx]
}

export function normalize(value: string): string {
  return value.normalize('NFKC').toUpperCase().trim()
    .replace(/[‐‑‒–—]/g, '-').replace(/\s*-\s*/g, '-')
    .replace(/^(\S+-\S*[A-Z])\s+(\d+)(?=\s*(?:\(|$))/, '$1-$2')
    .replace(/-UPS-(?=\d+D\d+)/g, '-UPS')
    .replace(/(?:-\d{3,5}A)?\s*-\s*0*(\d+)(?=\s*(?:\(|$))/, (m, n, offset, raw) =>
      raw.slice(0, offset).endsWith('-PP') ? m.trim() : '-' + n)
    .replace(/\s+/g, '')
}

export function searchSurvey(data: Survey, text: string, floor: number, kind: Equipment['kind'] | 'all'): Equipment[] {
  const key = normalize(text).replace(/\([^()]*\)$/, '')
  const pool: Equipment[] = []
  const include = (item: Equipment) => {
    if (floor && item.floor !== floor) return
    if (kind !== 'all' && kind !== item.kind) return
    if (!key || item.key.includes(key) || item.ref.includes(key) || (item.kind !== 'bus' && item.axis === key)) pool.push(item)
  }
  if (kind === 'all' || kind === 'panel') data.panels.forEach(include)
  if (kind === 'all' || kind === 'bus') data.buses.forEach(include)
  if (kind === 'all' || kind === 'port') data.ports.forEach(include)
  const exact = data.byKey.get(key)
  if (exact && pool.indexOf(exact) > 0) {
    pool.splice(pool.indexOf(exact), 1)
    pool.unshift(exact)
  }
  return pool
}
