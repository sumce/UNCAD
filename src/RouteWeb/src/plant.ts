import * as T from 'three'
import { Assembly, v, type Group } from './solids.ts'
import { planPosition, trustedPoint, type Survey, type Equipment } from './survey.ts'

export function cabinet(model: Assembly, center: T.Vector3, key: string, angle = 0, layer: Group = 'survey',
  size = v(.84, 2.12, .62), highlight = false) {
  const q = new T.Quaternion().setFromAxisAngle(v(0, 1), angle * Math.PI / 180)
  const part = (x: number, y: number, z: number, width: number, height: number, depth: number, color: string) => {
    const pos = v(x, y, z).multiply(size).applyQuaternion(q).add(center)
    model.box(layer, pos, size.clone().multiply(v(width, height, depth)), color, key, q)
  }
  const trim = highlight ? '#1554c5' : '#627992'
  part(0, .035, 0, .93, .07, .94, '#33485e')
  part(0, .525, 0, 1, .93, 1, trim)
  part(0, .995, 0, 1.02, .022, 1.02, '#c2d2e2')
  part(0, .53, .51, .94, .89, .04, highlight ? '#e1edff' : '#d4e1e8')
  part(0, .846, .545, .71, .115, .044, '#253f59')
  part(-.19, .848, .571, .235, .061, .014, '#8fdaca')
  for (let i = 0; i < 3; i++) part(.07 + .085 * i, .842, .574, .05, .02, .018, ['#ffae50','#54d5bc','#98b8cc'][i])
  part(.34, .54, .57, .046, .102, .064, '#394b62')
  for (const y of [.16, .185, .21, .235]) part(-.01, y, .535, .63, .012, .015, trim)
  part(0, .713, .54, .42, .04, .02, '#f2b436')
}

type Options = { route: boolean, overview: boolean, radius: number, offset?: T.Vector3 }

export function addSurvey(model: Assembly, data: Survey, selected: Equipment, options: Options) {
  const { route, overview, radius } = options
  const [ox, oy, oh] = planPosition(selected)
  const originY = route ? oh : 0
  const offset = options.offset ?? v()
  const pos = (x: number, y: number, height = 0) => v((x - ox) / 1000, (height - originY) / 1000, (oy - y) / 1000).add(offset)
  const focus = pos(ox, oy, oh)
  const chosen = selected.kind === 'bus' ? selected : selected.bus
  const group = chosen?.ref
  const near = (x: number, y: number, range = radius) => Math.abs(x - ox) < range && Math.abs(y - oy) < range
  const muted = route || overview
  const axes = data.axes.get(selected.floor)

  if (!route && axes) {
    const numbers = [...axes[0]], letters = [...axes[1]]
    const [x0, x1] = overview ? [numbers[0][1], numbers.at(-1)![1]] : [ox - radius, ox + radius]
    const [y0, y1] = overview ? [letters[0][1], letters.at(-1)![1]] : [oy - radius, oy + radius]
    for (const [name, x] of numbers) if (x >= x0 && x <= x1) {
      model.line('grid', pos(x,y0), pos(x,y1), '#a7bbd0', overview ? .34 : .64)
      model.marks.push({ at: pos(x, overview ? y0 : Math.max(y0, oy - 3500)), text: name, tone: 'axis', layer: 'grid' })
    }
    for (const [name, y] of letters) if (y >= y0 && y <= y1) {
      model.line('grid', pos(x0,y), pos(x1,y), '#a7bbd0', overview ? .34 : .64)
      model.marks.push({ at: pos(overview ? x0 : Math.max(x0, ox - 3500), y), text: name, tone: 'axis', layer: 'grid' })
    }
    if (overview) {
      model.fit.push(...[pos(x0,y0), pos(x0,y1), pos(x1,y0), pos(x1,y1)])
    }
  }

  for (const panel of data.panels) {
    if (panel.floor !== selected.floor || (!overview && !near(panel.x,panel.y))) continue
    const base = pos(panel.x, panel.y)
    if (overview || (muted && panel !== selected)) {
      model.box('survey', base.clone().add(v(0,1,0)),
        overview ? v(1.35,2,1.18) : v(.84,2,.62),
        panel === selected ? '#075bd9' : overview ? '#4c6680' : '#98aac0',panel.key)
    } else cabinet(model, base, panel.key, panel.rotation, 'survey', undefined, panel === selected)
    if (panel === selected && !route && !overview) {
      model.focus(base.clone().add(v(0,1.05,0)), v(1.3,1.46,1.22))
      model.sight = v(.62,.56,1).applyAxisAngle(v(0,1), panel.rotation * Math.PI / 180)
    }
    if (!muted && panel !== selected && near(panel.x, panel.y, 3800))
      model.marks.push({ at: base.clone().add(v(0,2.24,0)), text: panel.key, tone: 'port', key: panel.key, layer: 'survey' })
  }

  const palette = ['#346ea8','#108780','#b8823b','#625c9d']
  const heights = [...new Set(data.buses.filter(b => b.ref === group && b.floor === selected.floor && b.bl != null)
    .map(b => b.bl!))].sort((a,b) => b-a)
  for (const bus of data.buses) {
    if (bus.floor !== selected.floor) continue
    const longitudinal = bus.vertical ? oy : ox
    const cross = bus.vertical ? ox : oy
    const start = Math.min(bus.start, bus.end), end = Math.max(bus.start, bus.end)
    if (!overview && (Math.abs(bus.center - cross) > radius || start > longitudinal + radius || end < longitudinal - radius)) continue
    if (bus.bl == null && (route || !chosen || chosen.bl != null)) continue
    const z = bus.bl ?? 0
    const related = bus.ref === group
    const detailed = !muted && related
    const color = bus.bl == null ? '#97a4b4' : detailed ? palette[heights.indexOf(z) % palette.length]
      : bus === chosen ? '#1457c0' : overview ? (bus.vertical ? '#15867d' : '#286dad') : '#a7bdd2'
    const a = overview ? start : Math.max(start, longitudinal - radius)
    const b = overview ? end : Math.min(end, longitudinal + radius)
    const at = (u: number, side = 0, dz = 0) => bus.vertical
      ? pos(bus.center + side, u, z + dz) : pos(u, bus.center + side, z + dz)
    const size = (across: number, high: number, along: number) => bus.vertical
      ? v(across, high, along) : v(along, high, across)
    const beam = (side: number, dz: number, width: number, depth: number, tone: string) =>
      model.box('survey', at((a + b) / 2, side, dz), size(width, depth, (b - a) / 1000), tone, bus.key)
    // At site scale, use map strokes around the surveyed centreline. Detail views stay metric.
    beam(0, 0, overview ? (bus === chosen ? 1.62 : .87) : .19, .228, color)
    if (detailed) {
      for (const sign of [-1, 1]) {
        beam(0, sign * 118, .225, .022, '#526b84')
        beam(0, sign * 134, .231, .018, '#b3c6d7')
        beam(sign * 96, -77, .012, .024, '#e2ecf5')
      }
      for (let t = start + 3000; t < b; t += 3000) if (t > a) {
        model.box('survey', at(t), size(.245, .31, .125), '#425671', bus.key)
        model.box('survey', at(t), size(.252, .317, .085), '#aebfd2', bus.key)
      }
    }
    if (overview) continue
    for (const port of bus.ports) {
      if (!near(port.x, port.y) || (!detailed && port !== selected)) continue
      const center = pos(port.x, port.y, z)
      const side = ['左','下'].includes(port.side) ? -1 : 1
      const offset = (amount: number, lift = 0) => center.clone().add(bus.vertical
        ? v(side * amount, lift, 0) : v(0, lift, -side * amount))
      const hot = port === selected
      const tone = !trustedPoint(port) ? '#c8945c' : hot ? '#ff7c26' : '#293f57'
      model.box('survey', center, size(.064, .164, .264), tone, port.key)
      model.box('survey', offset(.033), size(.014, .125, .218), hot ? '#fff2cb' : '#b9cfdd', port.key)
      model.box('survey', offset(.042, -.008), size(.012, .081, .16), tone, port.key)
      if (detailed && near(port.x, port.y, 3300)) {
        for (const t of [-.048, 0, .048]) {
          const point = offset(.049, -.008)
          if (bus.vertical) point.z += t
          else point.x += t
          model.box('survey', point, size(.008,.046,.013), hot ? '#572c1f' : '#93acbf', port.key)
        }
        if (!hot && (bus === chosen || selected.kind === 'bus') && (selected.kind !== 'port' || port.side === selected.side))
          model.marks.push({ at: offset(.24, .05), text: port.key.split('-').at(-1)!, key: port.key, tone: 'port', layer: 'survey' })
      }
      if (hot) {
        model.box('survey', offset(.003), size(.08,.195,.292), '#ff8525', port.key)
        model.joint('survey', offset(.059), .036, '#fff7c9', port.key)
        if (!route) {
          if (bus.vertical) model.sight = v(side * 1.32,.72,1)
          else model.sight = v(1,.72,-side * 1.32)
          const levels = heights.length ? heights : [z]
          const mid = (levels[0] + levels.at(-1)!) / 2
          const h = Math.max(.92, (levels[0] - levels.at(-1)!) / 2000 + .36)
          model.focus(pos(ox, oy, mid), size(.42, h, 1.82))
        }
      }
    }
    if (selected === bus && !route) {
      model.fit.push(at(a),at(b))
      model.sight = bus.vertical ? v(1, .86, .36) : v(.36,.86,1)
    }
  }
  if (!route) {
    model.start = focus
    model.marks.push({ at: focus.clone().add(v(0, selected.kind === 'panel' ? 2.32 : .25, 0)),
      text: selected.key, tone: 'strong', layer: 'survey', priority: 10 })
    if (overview) model.joint('survey',focus,2.25,'#f37324',selected.key)
    if (oh > 0 && !overview) {
      const base = pos(ox, oy)
      model.line('grid', focus, base, '#4291e5')
      model.all.push(base)
    }
  }
  model.all.push(...model.fit)
}
