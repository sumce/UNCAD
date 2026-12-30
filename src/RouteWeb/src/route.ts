import * as T from 'three'
import { Assembly, v, type Group } from './solids.ts'
import type { Label, Point, SceneData, UnmeasuredLink } from './model.ts'
import type { PlacedRoute, Transform } from './batch.ts'
import { anchorMatch, localPoint, type Survey } from './survey.ts'
import { addSurvey, cabinet } from './plant.ts'

export function buildRoute(data: SceneData, survey: Survey | null, highlight: string) {
  const model = new Assembly()
  appendRoute(model, data, survey, highlight)
  return model.finish()
}

// A visual break has neither a measured segment nor a length label. In a
// batch the context dashes select the circuit, only the active one gets a pin.
function addBreaks(model: Assembly, links: UnmeasuredLink[] | undefined,
  point: (p: Point) => T.Vector3, radius: number, circuit?: string) {
  for (const link of links ?? []) {
    const a = point(link.Start), b = point(link.End)
    const key = circuit ?? 'gap:' + link.Id
    const color = circuit ? '#a16a37' : '#b55408'
    for (let i = 0; i < 4; i++)
      model.tube('cable',a.clone().lerp(b,(i+.2)/4),a.clone().lerp(b,(i+.8)/4),
        Math.min(.078, radius * .62),color,key)
    if (!circuit) model.marks.push({ at:a.clone().lerp(b,.5),layer:'cable',
      text:'缺毫米标',tone:'gap',priority:14,key })
  }
}

function appendRoute(model: Assembly, data: SceneData, survey: Survey | null, highlight: string, map?: Transform) {
  const g = data.geometry
  if (!g) return
  const match = anchorMatch(survey, data.location)
  const upstream = g.UpstreamEndpoint
  const attach = match && upstream && g.DirectionResolved && data.ground != null
  // The geometry already contains route lift, including BL+ relative to the bus floor.
  const ref: Point = upstream ? { ...upstream, Z: attach && match.kind === 'panel' ? data.ground! : upstream.Z }
    : g.Segments[0].Start
  const point = (p: Point) => v(...(map ? map(p) : localPoint(p, ref, g.NumericAxisIsX)))
  const diagonal = g.Diagonal / 1000
  const radius = T.MathUtils.clamp(diagonal * .0034, map ? .135 : .027, map ? .23 : .155)
  const marker = radius * 2.2
  const extreme = (a: T.Vector3, b: T.Vector3) => { model.fit.push(a, b) }
  if (attach && survey) addSurvey(model, survey, match,
    { route: true, overview: false, radius: Math.max(4500, Math.min(g.Diagonal * .65, 36000)),
      offset: map ? point(ref) : undefined })
  if (!map) {
    function grid(points: Point[]) {
      for (let i = 0; i + 1 < points.length; i += 2) {
        const a = point(points[i]), b = point(points[i+1])
        model.line('grid', a, b, '#92a9c2', .5)
        model.all.push(a, b)
      }
    }
    for (const floor of g.Floors) {
      const corners = [[floor.MinX,floor.MinY],[floor.MaxX,floor.MinY],
        [floor.MaxX,floor.MaxY],[floor.MinX,floor.MaxY]].map(([X,Y]) => point({ X, Y, Z: floor.Z }))
      corners.forEach((p,i) => model.line('grid', p, corners[(i+1)%4], '#708ead', .86))
      grid(floor.GridLines)
      model.all.push(...corners)
      model.marks.push({ layer: 'grid', at: corners[0], text: floor.Label + '  ' + floor.ElevationText, tone: 'axis', priority: 3 })
    }
    if (!g.Floors.length) grid(g.ColumnGridLines)
    for (const axis of g.AxisEdgeLabels.length ? g.AxisEdgeLabels : [...g.NumericTicks, ...g.LetterLabels])
      model.marks.push({ at: point(axis), tone: 'axis', layer: 'grid', text: axis.Text })
  }

  for (const segment of g.Segments) {
    const a = point(segment.Start), b = point(segment.End)
    extreme(a,b)
    const key = 'seg:' + segment.Id
    const selected = segment.Id === highlight
    const c = selected ? '#ffbb13' : (segment.Completed || map ? '#ed6424' : '#b4834d')
    const width = selected ? radius * 1.52 : radius
    if (model.batch) model.traces.push({ a,b,key,color:c,active:true })
    model.tube('cable', a,b,width,c,key)
    model.joint('cable',a,width,c,key)
    model.joint('cable',b,width,c,key)
    const channel = segment.Channel
    if (!channel) continue
    const p = point(channel.A1), q = point(channel.A2), r = point(channel.B1), s = point(channel.B2)
    const offset = p.clone().sub(r).normalize()
    const spacing = Math.max(p.distanceTo(r) / 2, width * 1.95)
    const rails = [1,-1].map(sign => {
      const delta = offset.clone().multiplyScalar(sign * spacing)
      return [a.clone().add(delta), b.clone().add(delta)]
    })
    if (channel.Kind === 'tray') {
      const rail = Math.max(.02, width * .4)
      for (const [from,to] of rails) model.beam('tray', from,to,rail,rail,'#226fb7',key)
      const count = Math.min(64, Math.max(2, Math.floor(a.distanceTo(b) / Math.max(.3, radius * 7))))
      for (let i = 0; i <= count; i++) {
        const [left, right] = rails.map(([start,end]) => start.clone().lerp(end,i/count))
        model.beam('tray', left,right,rail * .6,rail * .6,'#5f96ca',key)
      }
    } else {
      for (const [from,to] of rails) model.tube('conduit',from,to,width * .44,'#6654c5',key)
      for (const [from,to] of [[p,r],[q,s]]) model.line('conduit',from,to,'#6554bf')
    }
  }
  addBreaks(model,g.UnmeasuredLinks,point,radius)
  if (g.Hose) {
    const a = point(g.Hose.Start), b = point(g.Hose.End)
    extreme(a,b)
    const r = Math.max(radius * 1.14, (data.hose?.DiameterMillimetres ?? 30) / 2000)
    model.tube('hose',a,b,r,'#218e7b')
    const count = Math.min(44, Math.max(2, Math.round(a.distanceTo(b) / (r*.94))))
    for (let i = 0; i < count; i++)
      model.tube('hose',a.clone().lerp(b,i/count),a.clone().lerp(b,(i+.34)/count),r*1.1,'#64bca9')
    model.marks.push({ layer: 'hose', tone: 'run', text: g.Hose.Label || '软管', at: a.clone().lerp(b,.5),
      direction: b.clone().sub(a), priority: 14 })
  }

  if (g.Cabinet && !attach) {
    const box = g.Cabinet
    const center = point({ X: box.CenterX, Y: box.CenterY, Z: box.BaseZ })
    const size = v((g.NumericAxisIsX ? box.SizeX : box.SizeY)/1000, box.Height/1000,
      (g.NumericAxisIsX ? box.SizeY : box.SizeX)/1000)
    if (box.MountingFloorZ != null && box.MountingFloorZ < box.BaseZ) {
      const base = point({ X:box.CenterX, Y:box.CenterY, Z:box.MountingFloorZ })
      const leg = Math.min(.055, size.x * .065)
      for (const sign of [-1,1]) {
        const offset = v(sign * size.x * .34, 0, 0)
        model.beam('base',base.clone().add(offset),center.clone().add(offset),leg,leg,'#556b84')
      }
      model.fit.push(base)
    }
    cabinet(model,center,'',0,'base',size,true)
    if (box.Label) model.marks.push({ layer:'base', tone:'port', text:box.Label,
      at:center.clone().add(v(0,-marker,0)), priority:8 })
    model.focus(center.clone().add(v(0,size.y/2,0)),size.clone().multiplyScalar(.5))
  }
  function note(label: Label, layer: Group, run = false) {
    const at = point(label)
    const direction = point({ X: label.X + label.DirectionX, Y: label.Y + label.DirectionY,
      Z: label.Z + label.DirectionZ }).sub(at)
    model.marks.push({ layer, at, text: label.Text, tone: run ? 'run' : 'length', direction,
      priority: run ? 15 : 16 })
  }
  for (const label of g.SegmentLabels) note(label,'cable')
  for (const label of g.RunLabels) note(label, /管/.test(label.Text) ? 'conduit' : 'tray', true)

  if (g.DirectionResolved && upstream && g.DownstreamEndpoint) {
    model.start = point(upstream)
    model.end = point(g.DownstreamEndpoint)
    model.joint('base', model.start,marker,'#0759d7')
    model.joint('base', model.end,marker,'#098574')
    model.marks.push({ layer: 'base', at: model.start, text: ('上游  ' + g.UpstreamAxisLabel).trim(),
      tone: 'start', priority: 12 })
    const device = g.DeviceAxis
    let endpoint = '设备端'
    if (device) {
      // 两点投影到同一平面。跨层高差不计入平面偏差，投影线也不属于路由。
      const target = point({ ...device.Target, Z: g.DeviceFloorZ ?? device.Target.Z })
      const projection = model.end.clone()
      projection.y = target.y
      const alert = device.ExceedsLimit
      model.comparison = { target, projection, alert }
      const cross = T.MathUtils.clamp(Math.min(device.NumberPitch,device.LetterPitch) / 3000,.6,3.2)
      for (const delta of [v(cross,0,0),v(0,0,cross)]) {
        const a = target.clone().sub(delta), b = target.clone().add(delta)
        model.line('grid',a,b,alert ? '#bc540e' : '#3157ca',.94)
      }
      model.all.push(target,projection)
      // 极远的疑似错号不压缩整条线路，仍可从“俯视对比”查看两端。
      if (projection.distanceTo(target) <= Math.max(8,diagonal * 1.35))
        model.fit.push(target,projection)
      if (device.DistanceMillimetres > 1) {
        model.marks.push({ layer:'grid', at:target, text:'应在  ' + device.ExpectedAxis,
          tone:alert ? 'excess' : 'target', priority:13 })
        endpoint = device.NearestAxis && device.NearestAxis !== device.ExpectedAxis
          ? '终点近  ' + device.NearestAxis : '重建终点'
      } else endpoint = '设备  ' + device.ExpectedAxis
    }
    model.marks.push({ layer: 'base', at: model.end, text:endpoint, tone:'end', priority:11 })
    // View long paths across the screen, not straight down their centreline.
    const d = model.end.clone().sub(model.start)
    if (d.x * d.z > 0) model.sight.x *= -1
  }
  model.all.push(...model.fit)
}

export function buildBatch(routes: PlacedRoute[], current: number, survey: Survey | null,
  highlight: string, separate: boolean) {
  const model = new Assembly()
  model.batch = true
  const active = routes.find(item => item.row.index === current)
  if (active) {
    appendRoute(model, active.data, separate ? null : survey, highlight, active.map)
    model.current = model.fit.slice()
    if (active.tall) model.fit.length = 0
  }
  const axes = new Map<string,{ a:T.Vector3, b:T.Vector3 }>()
  const marks = new Map<string,{ at:T.Vector3, text:string }>(), cabinets = new Set<string>()
  const palette = ['#2675b9','#54739f','#39868e','#626eaf','#477ba4']
  // Merge the context routes in the same instanced buffers. Detailed rails, fittings,
  // dimension tags and the nearby survey are reserved for the current circuit.
  for (const item of routes) {
    const { row, data, map } = item
    const g = data.geometry!
    const point = (p: Point) => v(...map(p))
    const key = 'circuit:' + row.index
    const color = palette[row.index % palette.length]
    if (!separate) {
      for (const floor of g.Floors) {
        const lines = floor.GridLines
        for (let i = 0; i + 1 < lines.length; i += 2) {
          const a = point(lines[i]), b = point(lines[i+1])
          // Merge adjacent cells and duplicate floor grids before drawing. Otherwise
          // hundreds of superimposed translucent strokes look like a solid wall.
          const along = Math.abs(a.x-b.x) > Math.abs(a.z-b.z) ? 'x' : 'z'
          const id = [a.y.toFixed(3),along,a[along === 'x' ? 'z' : 'x'].toFixed(3)].join('/')
          const line = axes.get(id)
          if (!line) axes.set(id,a[along] < b[along] ? { a,b } : { a:b,b:a })
          else {
            line.a[along] = Math.min(line.a[along],a[along],b[along])
            line.b[along] = Math.max(line.b[along],a[along],b[along])
          }
        }
        const at = point({ X:floor.MinX, Y:floor.MinY, Z:floor.Z })
        const id = floor.Label + '/' + at.y.toFixed(3)
        if (!marks.has(id)) marks.set(id,{at,text:floor.Label})
      }
      for (const label of g.AxisEdgeLabels) {
        const at = point(label)
        const id = routes.length > 32 ? label.Text : label.Text + '/' + at.y.toFixed(3)
        const old = marks.get(id)
        if (!old || (/^\d+$/.test(label.Text) ? at.z > old.at.z : at.x < old.at.x))
          marks.set(id,{at,text:label.Text})
      }
      if (g.UpstreamEndpoint && data.location?.anchored && data.location.key) {
        const id = data.location.key
        if (!cabinets.has(id) && id !== active?.data.location?.key) {
          cabinets.add(id)
          const p = point(g.UpstreamEndpoint)
          if (data.location.port) model.box('survey',p,v(.52,.38,.38),'#496685',key)
          else if (data.ground != null)
            model.box('survey',point({ ...g.UpstreamEndpoint, Z:data.ground + 1000 }),v(.84,2,.62),'#657e9a',key)
        }
      }
    }
    // Keep XY placement even when a suspect rise is outside the initial camera.
    // The full extent and the current circuit always use the measured endpoints.
    if (item.tall) model.fit.push(point(g.UpstreamEndpoint!))
    if (item === active) continue
    const bounds = item.tall ? model.all : model.fit
    const radius = T.MathUtils.clamp(g.Diagonal * .0000023,.064,.106)
    for (const segment of g.Segments) {
      const a = point(segment.Start), b = point(segment.End)
      bounds.push(a,b)
      model.traces.push({a,b,key,color,active:false})
      model.tube('cable',a,b,radius,color,key)
      const c = segment.Channel
      if (c) {
        const rail = c.Kind === 'tray'
        const pair = [[c.A1,c.A2],[c.B1,c.B2]]
        for (const [p,q] of pair) model.beam(c.Kind,point(p),point(q),.052,.055,rail ? '#6594be' : '#8d81c7',key)
      }
    }
    addBreaks(model,g.UnmeasuredLinks,point,radius,key)
    if (g.Hose) {
      const a = point(g.Hose.Start), b = point(g.Hose.End)
      model.tube('hose',a,b,radius,'#308c83',key)
      bounds.push(a,b)
    }
    const end = point(g.DownstreamEndpoint ?? g.Segments[g.Segments.length-1].End)
    model.joint('cable',end,radius*1.55,color,key)
    if (routes.length <= 32 || separate) model.marks.push({ at:end, layer:'cable',
      text:row.circuit || '#' + row.handle, tone:'port', key, priority:5 })
  }
  let left = Infinity, near = -Infinity
  for (const {a,b} of axes.values()) {
    model.line('grid',a,b,'#92a9c2',routes.length > 32 ? .23 : .33)
    left = Math.min(left,a.x,b.x)
    near = Math.max(near,a.z,b.z)
    model.all.push(a,b)
  }
  for (const [id,mark] of marks) {
    if (id === mark.text && axes.size) {
      if (/^\d+$/.test(id)) mark.at.z = near + 2
      else mark.at.x = left - 2
    }
    model.marks.push({...mark,layer:'grid',tone:'axis'})
  }
  // Avoid spreading a large batch into function arguments on 400+ frame drawings.
  for (const p of model.fit) model.all.push(p)
  return model.finish()
}
