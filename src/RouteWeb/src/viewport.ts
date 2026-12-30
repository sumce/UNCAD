import * as T from 'three'
import { box, position, type Box } from './labels.ts'
import { OrbitControls } from 'three/addons/controls/OrbitControls.js'
import { Assembly, v, type Mark } from './solids.ts'
import type { Layers, View, Focus } from './model.ts'

const colors = {
  strong: ['#12468b','#ffffff'], start: ['#1554c5','#ffffff'], end: ['#087864','#ffffff'],
  length: ['#fffcf4f2','#9a3f0d'], run: ['#eff6fff5','#235ea6'], axis: ['#ffffffad','#607895'],
  port: ['#ffffffdd','#314760'], target: ['#354db6','#ffffff'], excess: ['#ae4609','#ffffff'],
  gap: ['#a7450a','#ffffff']
}
const clamp = T.MathUtils.clamp

/** Orthographic engineering view. Redraw on interaction, resize or data change only. */
export class Viewport {
  private renderer: T.WebGLRenderer
  private world = new T.Scene()
  private camera = new T.OrthographicCamera(-1,1,1,-1,.01,5000)
  private controls: OrbitControls
  private resize: ResizeObserver
  private overlay: CanvasRenderingContext2D
  private frame = 0
  private adjusted = false
  private adjusting = () => { this.adjusted = true }
  private width = 1
  private height = 1
  private model = new Assembly()
  private current: View = 'orbit'
  private focus: Focus = 'selection'
  private pointer?: T.Vector2
  private layers?: Layers
  private hits: Array<{ x: number, y: number, w: number, h: number, key: string }> = []
  private pick: (id: string) => void
  private fail: (msg: string) => void

  constructor(stage: HTMLElement, labels: HTMLCanvasElement, choose: (id: string) => void, fail: (msg: string) => void) {
    this.pick = choose
    this.fail = fail
    this.overlay = labels.getContext('2d')!
    this.renderer = new T.WebGLRenderer({ antialias: true, alpha: true, powerPreference: 'high-performance' })
    const canvas = this.renderer.domElement
    canvas.className = 'drawing'
    canvas.setAttribute('aria-label', '三维场景，左键旋转，右键平移，滚轮缩放，双击复位')
    canvas.addEventListener('webglcontextlost', this.lost)
    canvas.addEventListener('webglcontextrestored', this.restored)
    stage.prepend(canvas)
    const key = new T.DirectionalLight(0xfff6e4, 2.0)
    key.position.set(-4,9,6)
    const rim = new T.DirectionalLight(0xddeaff, 1.42)
    rim.position.set(6,2,-4)
    this.world.add(new T.HemisphereLight(0xffffff, 0xbac8da, 1.8),key,rim)
    this.controls = new OrbitControls(this.camera,canvas)
    this.controls.zoomToCursor = true
    this.controls.zoomSpeed = 1.45
    // The frustum is in CSS pixels, so zoom is pixels per metre.
    this.controls.minZoom = .025
    this.controls.maxZoom = 6000
    this.controls.addEventListener('change',this.draw)
    this.controls.addEventListener('start',this.adjusting)
    canvas.addEventListener('pointerdown', this.down)
    canvas.addEventListener('pointerup', this.up)
    canvas.addEventListener('dblclick', this.reset)
    this.resize = new ResizeObserver(() => {
      const w = stage.clientWidth, h = stage.clientHeight
      if (!w || !h || (w === this.width && h === this.height)) return
      this.width = w
      this.height = h
      const ratio = Math.min(2, window.devicePixelRatio)
      this.renderer.setPixelRatio(ratio)
      this.renderer.setSize(w, h, false)
      labels.width = Math.round(w * ratio)
      labels.height = Math.round(h * ratio)
      this.overlay.setTransform(ratio,0,0,ratio,0,0)
      this.camera.left = -w / 2
      this.camera.right = w / 2
      this.camera.top = h / 2
      this.camera.bottom = -h / 2
      if (this.adjusted) {
        this.camera.updateProjectionMatrix()
        this.draw()
      } else this.fit(this.focus)
    })
    this.resize.observe(stage)
  }

  setModel(model: Assembly, preserve = false) {
    this.model.dispose()
    this.model = model
    this.world.add(model.root)
    this.applyLayers()
    if (!preserve) this.fit('selection')
    else if (model.batch && model.current.length && model.current.every(p => {
      const q = this.screen(p)
      return q.x < 0 || q.x > this.width || q.y < 0 || q.y > this.height
    })) this.fit('current')
    else this.draw()
  }

  setLayers(layers: Layers) {
    this.layers = layers
    this.applyLayers()
  }

  private applyLayers() {
    for (const obj of this.model.root.children) {
      const layer = obj.userData.layer as keyof Layers
      obj.visible = this.layers?.[layer] !== false
    }
    this.draw()
  }

  view(value: View) {
    this.current = value
    this.fit(this.focus)
  }

  private reset = () => this.fit('selection')

  fit(focus: Focus = 'selection') {
    this.adjusted = false
    this.focus = focus
    let points = focus === 'overview' ? this.model.all : this.model.fit
    if (focus === 'current' && this.model.current.length) points = this.model.current
    const single = focus === 'start' ? this.model.start : focus === 'end' ? this.model.end
      : focus.startsWith('gap:') ? this.model.marks.find(m => m.key === focus)?.at : null
    const pair = focus === 'compare' && this.model.comparison
    if (pair && this.model.end) points = [pair.target,pair.projection,this.model.end]
    if (single) points = [single]
    if (!points.length) points = [v()]
    const direction = this.current === 'top' ? v(0,1,.00001) : this.current === 'front' ? v(0,0,1) : this.model.sight.clone().normalize()
    const center = new T.Box3().setFromPoints(points).getCenter(v())
    const cam = this.camera
    cam.position.copy(center).addScaledVector(direction, 1200)
    cam.lookAt(center)
    cam.updateMatrixWorld()
    const projected = new T.Box3().setFromPoints(points.map(p => p.clone().applyMatrix4(cam.matrixWorldInverse)))
    const extent = projected.getSize(v())
    const offset = projected.getCenter(v())
    offset.z = 0
    offset.applyQuaternion(cam.quaternion)
    cam.position.add(offset)
    this.controls.target.copy(center).add(offset)
    // Show the neighbouring measured labels as well as the break itself.
    const min = pair ? 5 : single ? (focus.startsWith('gap:') ? 6.4 : 3.2) : .6
    const scale = Math.max(Math.max(min,extent.x) / Math.max(20,this.width - 116),
      Math.max(min,extent.y) / Math.max(20,this.height - 158))
    cam.zoom = clamp(1 / (scale * 1.14),this.controls.minZoom,this.controls.maxZoom)
    cam.updateProjectionMatrix()
    this.controls.update()
    this.draw()
  }

  zoom(ratio: number) {
    this.adjusted = true
    this.camera.zoom = clamp(this.camera.zoom * ratio, this.controls.minZoom, this.controls.maxZoom)
    this.camera.updateProjectionMatrix()
    this.draw()
  }

  private lost = (event: Event) => {
    event.preventDefault()
    this.fail('图形设备暂时不可用，正在等待浏览器恢复。')
  }
  private restored = () => { this.fail(''); this.draw() }

  private down = (e: PointerEvent) => { this.pointer = new T.Vector2(e.clientX,e.clientY) }
  private up = (e: PointerEvent) => {
    if (e.button !== 0 || !this.pointer || this.pointer.distanceTo(new T.Vector2(e.clientX,e.clientY)) > 4) return
    const rect = this.renderer.domElement.getBoundingClientRect()
    const x = e.clientX - rect.left, y = e.clientY - rect.top
    const mark = this.hits.find(h => Math.abs(h.x - x) < h.w/2 && Math.abs(h.y - y) < h.h/2)
    if (mark) { this.pick(mark.key); return }
    if (this.layers?.cable && this.model.batch && this.camera.zoom < 9) {
      let key = '', distance = 4.5
      for (const line of this.model.traces) {
        const a = this.screen(line.a), b = this.screen(line.b)
        const dx = b.x-a.x, dy = b.y-a.y
        const t = clamp(((x-a.x)*dx + (y-a.y)*dy) / (dx*dx+dy*dy || 1),0,1)
        const d = Math.hypot(a.x+t*dx-x,a.y+t*dy-y)
        if (d < distance) { distance = d; key = line.key }
      }
      if (key) { this.pick(key); return }
    }
    const ray = new T.Raycaster()
    ray.setFromCamera(new T.Vector2(2*x/this.width-1,1-2*y/this.height),this.camera)
    const hit = ray.intersectObjects(this.model.objects.filter(m => m.visible),false)
      .find(item => item.instanceId != null && item.object.userData.keys[item.instanceId])
    if (hit) this.pick(hit.object.userData.keys[hit.instanceId!])
  }

  private draw = () => {
    if (this.frame) return
    this.frame = requestAnimationFrame(() => {
      this.frame = 0
      this.renderer.render(this.world,this.camera)
      const ctx = this.overlay
      ctx.clearRect(0,0,this.width,this.height)
      this.hits.length = 0
      if (this.layers?.cable && this.model.batch && this.camera.zoom < 9) this.drawTraces()
      if (this.layers?.grid && !this.distant()) this.drawComparison()
      if (this.layers?.labels) this.drawLabels()
      this.scale()
      this.compass()
    })
  }

  private distant() { return this.model.batch && this.camera.zoom < 6 }

  // At plant scale a true-width tube may cover less than a pixel. Trace its same
  // projected centreline and keep the active cable above the other circuits.
  private drawTraces() {
    const ctx = this.overlay
    const paths = new Map<string,Path2D>(), active = new Map<string,Path2D>()
    for (const line of this.model.traces) {
      const a = this.screen(line.a), b = this.screen(line.b)
      const group = line.active ? active : paths
      let path = group.get(line.color)
      if (!path) { path = new Path2D(); group.set(line.color,path) }
      path.moveTo(a.x,a.y)
      path.lineTo(b.x,b.y)
    }
    ctx.save()
    ctx.lineCap = 'round'
    ctx.globalAlpha = .78
    ctx.lineWidth = 1.4
    for (const [color,path] of paths) { ctx.strokeStyle = color; ctx.stroke(path) }
    ctx.globalAlpha = 1
    ctx.strokeStyle = '#ffffffdf'
    ctx.lineWidth = 5.6
    for (const path of active.values()) ctx.stroke(path)
    ctx.lineWidth = 3.3
    for (const [color,path] of active) { ctx.strokeStyle = color; ctx.stroke(path) }
    ctx.restore()
  }

  private screen(p: T.Vector3) {
    const q = p.clone().project(this.camera)
    return { x: (q.x+1)*this.width/2, y: (1-q.y)*this.height/2 }
  }

  // 只画辅助线，不新增可选电缆。环和落点使用不同形状，在俯视、旋转和缩放时保持可见。
  private drawComparison() {
    const check = this.model.comparison
    if (!check || !this.model.end) return
    const ctx = this.overlay
    const target = this.screen(check.target), foot = this.screen(check.projection)
    const end = this.screen(this.model.end)
    const color = colors[check.alert ? 'excess' : 'target'][0]
    function tie(a: typeof target,b: typeof target,ink: string) {
      ctx.beginPath()
      ctx.moveTo(a.x,a.y)
      ctx.lineTo(b.x,b.y)
      ctx.lineWidth = 4
      ctx.strokeStyle = '#ffffffc0'
      ctx.stroke()
      ctx.lineWidth = 1.8
      ctx.strokeStyle = ink
      ctx.stroke()
    }
    ctx.save()
    ctx.setLineDash([3,4])
    tie(end,foot,colors.end[0])
    ctx.setLineDash([7,5])
    tie(foot,target,color)
    ctx.setLineDash([])
    ctx.beginPath()
    ctx.arc(foot.x,foot.y,4.5,0,Math.PI*2)
    ctx.fillStyle = colors.end[0]
    ctx.fill()
    ctx.strokeStyle = 'white'
    ctx.lineWidth = 1.5
    ctx.stroke()
    ctx.beginPath()
    ctx.arc(target.x,target.y,10,0,Math.PI*2)
    ctx.lineWidth = 5
    ctx.stroke()
    ctx.strokeStyle = color
    ctx.lineWidth = 2.5
    ctx.stroke()
    ctx.restore()
  }

  private drawLabels() {
    const canvas = this.renderer.domElement
    const region = canvas.getBoundingClientRect()
    const boxes: Box[] = Array.from(canvas.parentElement!.querySelectorAll('.floating'), item => {
      const r = item.getBoundingClientRect()
      return box(r.left-region.left+r.width/2,r.top-region.top+r.height/2,r.width,r.height)
    })
    boxes.push(box(this.width-58,this.compassTop(),79,79),box(65,this.height-28,111,40))
    if (this.layers?.grid && this.model.comparison) {
      const p = this.screen(this.model.comparison.target)
      boxes.push(box(p.x,p.y,22,22))
    }
    const ctx = this.overlay
    const chips: Array<{ m:Mark, area:Box, angle:number, font:string }> = []
    for (const m of this.model.marks) {
      if (m.layer !== 'base' && this.layers?.[m.layer] === false) continue
      if (this.distant() && m.tone !== 'axis' && m.tone !== 'end') continue
      const point = this.screen(m.at)
      if (point.x < -40 || point.x > this.width+40 || point.y < -40 || point.y > this.height+40) continue
      let angle = 0
      if (m.direction) {
        const end = this.screen(m.at.clone().add(m.direction))
        angle = Math.atan2(end.y-point.y,end.x-point.x)
        if (angle > Math.PI/2) angle -= Math.PI
        else if (angle < -Math.PI/2) angle += Math.PI
      }
      const pin = m.tone === 'start' || m.tone === 'end' || m.tone === 'strong'
        || m.tone === 'target' || m.tone === 'excess' || m.tone === 'gap'
      const font = pin ? 13 : m.tone === 'axis' || m.tone === 'port' ? 11 : 12
      ctx.font = (pin ? '650 ' : '550 ') + font + 'px "Segoe UI","Microsoft YaHei",sans-serif'
      const w = ctx.measureText(m.text).width + (pin ? 22 : 11), h = pin ? 28 : 19
      const kind = m.tone === 'gap' ? 'gap' : pin ? 'pin' : m.tone === 'run' || m.tone === 'length' ? m.tone : 'other'
      const area = position(point,w,h,angle,kind,boxes,this.width,this.height)
      if (!area) continue
      const {x,y} = area
      boxes.push(area)
      if (pin) {
        ctx.strokeStyle = colors[m.tone][0]
        ctx.beginPath()
        ctx.moveTo(point.x,point.y)
        ctx.lineTo(x,y)
        ctx.stroke()
      }
      chips.push({ m,area,angle,font:ctx.font })
      if (m.key) this.hits.push({ x,y,w,h,key:m.key })
    }
    // Draw leaders first so an endpoint line can never cross the text above it.
    for (const {m,area,angle,font} of chips) {
      ctx.font = font
      this.chip(ctx,m,area.x,area.y,area.w,area.h,angle)
    }
  }

  private chip(ctx: CanvasRenderingContext2D, m: Mark, x: number, y: number, w: number, h: number, a: number) {
    ctx.save()
    ctx.translate(x,y)
    ctx.rotate(a)
    ctx.fillStyle = colors[m.tone][0]
    ctx.beginPath()
    ctx.roundRect(-w/2,-h/2,w,h,5)
    ctx.fill()
    ctx.fillStyle = colors[m.tone][1]
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    ctx.fillText(m.text,0,.4)
    ctx.restore()
  }

  private scale() {
    const ctx = this.overlay
    const target = 92 / this.camera.zoom
    const base = 10 ** Math.floor(Math.log10(target))
    const length = [5,2,1].find(x => x * base <= target)! * base
    const x = 22, y = this.height - 23
    ctx.save()
    ctx.strokeStyle = ctx.fillStyle = '#506784'
    ctx.beginPath()
    ctx.moveTo(x,y-5)
    ctx.lineTo(x,y)
    ctx.lineTo(x+length*this.camera.zoom,y)
    ctx.lineTo(x+length*this.camera.zoom,y-5)
    ctx.stroke()
    ctx.font = '600 11px Segoe UI, sans-serif'
    ctx.fillText(length >= 1 ? length+' m' : Math.round(length*1000)+' mm', x,y-9)
    ctx.restore()
  }

  private compassTop() {
    const menu = this.renderer.domElement.parentElement?.querySelector<HTMLElement>('.batch-menu')
    return menu ? menu.offsetTop + menu.offsetHeight + 49 : 63
  }

  private compass() {
    const ctx = this.overlay
    const p = this.screen(this.controls.target)
    const dx = this.screen(this.controls.target.clone().add(v(1,0,0)))
    const dz = this.screen(this.controls.target.clone().add(v(0,0,-1)))
    const h = this.screen(this.controls.target.clone().add(v(0,1,0)))
    ctx.save()
    ctx.translate(this.width - 58,this.compassTop())
    ctx.textAlign = 'center'
    ctx.textBaseline = 'middle'
    ctx.font = 'bold 11px Segoe UI, sans-serif'
    for (const [to,text,color] of [[dx,'X','#cc6442'],[dz,'Y','#078574'],[h,'Z','#2568c1']] as const) {
      const x = (to.x-p.x)*26/this.camera.zoom, y = (to.y-p.y)*26/this.camera.zoom
      if (Math.hypot(x,y) < 6) continue
      ctx.strokeStyle = ctx.fillStyle = color
      ctx.lineWidth = 2
      ctx.beginPath()
      ctx.moveTo(0,0)
      ctx.lineTo(x,y)
      ctx.stroke()
      ctx.fillText(text,1.46*x,1.46*y)
    }
    ctx.restore()
  }

  dispose() {
    this.resize.disconnect()
    this.controls.removeEventListener('start',this.adjusting)
    this.controls.removeEventListener('change',this.draw)
    this.controls.dispose()
    cancelAnimationFrame(this.frame)
    this.model.dispose()
    const canvas = this.renderer.domElement
    canvas.removeEventListener('pointerdown',this.down)
    canvas.removeEventListener('pointerup',this.up)
    canvas.removeEventListener('dblclick',this.reset)
    canvas.removeEventListener('webglcontextlost',this.lost)
    canvas.removeEventListener('webglcontextrestored',this.restored)
    this.renderer.dispose()
    canvas.remove()
  }
}
