import * as T from 'three'
import type { Layers } from './model.ts'

export type Group = Exclude<keyof Layers, 'labels'> | 'base'
export type Mark = {
  at: T.Vector3, text: string, layer: Group, tone: 'strong' | 'start' | 'end' | 'length' | 'run' | 'axis' | 'port' | 'target' | 'excess' | 'gap',
  direction?: T.Vector3, key?: string, priority?: number
}
type Instance = { matrix: T.Matrix4, color: T.Color, key: string }
type Shape = 'box' | 'tube' | 'joint'
const up = new T.Vector3(0, 1, 0)
const unit = new T.Quaternion()
export const v = (x = 0, y = 0, z = 0) => new T.Vector3(x, y, z)

// One instanced draw per material/layer, even for an entire floor of ports.
export class Assembly {
  root = new T.Group()
  marks: Mark[] = []
  objects: T.InstancedMesh[] = []
  fit: T.Vector3[] = []
  current: T.Vector3[] = []
  batch = false
  traces: { a:T.Vector3, b:T.Vector3, key:string, color:string, active:boolean }[] = []
  all: T.Vector3[] = []
  start?: T.Vector3
  end?: T.Vector3
  comparison?: { target: T.Vector3, projection: T.Vector3, alert: boolean }
  sight = v(1.1, .88, 1.45)
  private solids = new Map<string, Instance[]>()
  private lines = new Map<string, number[]>()

  private solid(layer: Group, type: Shape, pos: T.Vector3, scale: T.Vector3, rotation: T.Quaternion,
    color: string, key: string) {
    const id = layer + ':' + type
    if (!this.solids.has(id)) this.solids.set(id, [])
    this.solids.get(id)!.push({ matrix: new T.Matrix4().compose(pos, rotation, scale), color: new T.Color(color), key })
  }

  box(layer: Group, pos: T.Vector3, size: T.Vector3, color: string, key = '', rotation = unit) {
    this.solid(layer, 'box', pos, size, rotation, color, key)
  }

  beam(layer: Group, a: T.Vector3, b: T.Vector3, width: number, depth: number, color: string, key = '') {
    this.along('box', layer, a, b, width, depth, color, key)
  }

  tube(layer: Group, a: T.Vector3, b: T.Vector3, r: number, color: string, key = '') {
    this.along('tube', layer, a, b, r, r, color, key)
  }

  private along(shape: Shape, layer: Group, a: T.Vector3, b: T.Vector3, width: number, depth: number,
    color: string, key: string) {
    const axis = b.clone().sub(a)
    const length = axis.length()
    if (!length) return
    this.solid(layer, shape, a.clone().lerp(b, .5), v(width, length, depth),
      new T.Quaternion().setFromUnitVectors(up, axis.normalize()), color, key)
  }

  joint(layer: Group, point: T.Vector3, r: number, color: string, key = '') {
    this.solid(layer, 'joint', point, v(r, r, r), unit, color, key)
  }

  line(layer: Group, a: T.Vector3, b: T.Vector3, color = '#a7bbd0', opacity = .64) {
    const id = [layer, color, opacity].join(':')
    if (!this.lines.has(id)) this.lines.set(id, [])
    this.lines.get(id)!.push(...a.toArray(), ...b.toArray())
  }

  focus(at: T.Vector3, half: T.Vector3) {
    for (const dx of [-1, 1]) for (const dy of [-1, 1]) for (const dz of [-1, 1])
      this.fit.push(at.clone().add(v(half.x * dx, half.y * dy, half.z * dz)))
  }

  finish() {
    for (const [id, items] of this.solids) {
      const [layer, shape] = id.split(':')
      const geometry = shape === 'tube' ? new T.CylinderGeometry(1, 1, 1, 16)
        : shape === 'joint' ? new T.SphereGeometry(1, 14, 10) : new T.BoxGeometry()
      const batch = new T.InstancedMesh(geometry,
        new T.MeshStandardMaterial({ roughness: .67, metalness: .06 }), items.length)
      items.forEach(({ matrix, color }, index) => {
        batch.setMatrixAt(index, matrix)
        batch.setColorAt(index, color)
      })
      batch.userData = { layer, keys: items.map(i => i.key) }
      this.objects.push(batch)
      this.root.add(batch)
    }
    for (const [id, coords] of this.lines) {
      const [layer, color, opacity] = id.split(':')
      const geometry = new T.BufferGeometry()
      geometry.setAttribute('position', new T.Float32BufferAttribute(coords, 3))
      const lines = new T.LineSegments(geometry,
        new T.LineBasicMaterial({ color, transparent: true, opacity: +opacity, depthWrite: false }))
      lines.userData.layer = layer
      this.root.add(lines)
    }
    this.marks.sort((a, b) => (b.priority ?? 0) - (a.priority ?? 0))
    this.solids.clear()
    this.lines.clear()
    return this
  }

  dispose() {
    this.root.traverse(item => {
      if (item instanceof T.InstancedMesh) item.dispose()
      if (item instanceof T.Mesh || item instanceof T.LineSegments) {
        item.geometry.dispose()
        item.material.dispose()
      }
    })
    this.root.removeFromParent()
  }
}
