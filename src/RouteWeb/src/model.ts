export type Point = { X: number, Y: number, Z: number }
export type DeviceAxis = {
  ExpectedAxis: string, NearestAxis: string | null, Target: Point,
  NumberOffset: number, LetterOffset: number, NumberPitch: number, LetterPitch: number,
  DistanceMillimetres: number, DeviationBays: number, LimitBays: number, ExceedsLimit: boolean, Issue: string | null
}
export type Label = Point & { Text: string, DirectionX: number, DirectionY: number, DirectionZ: number }
export type Segment = {
  Id: string, Start: Point, End: Point, DistanceMillimetres: number, Completed: boolean, Axis: string,
  Channel: null | { Kind: 'tray' | 'conduit', A1: Point, A2: Point, B1: Point, B2: Point }
}
export type UnmeasuredLink = { Id: string, Start: Point, End: Point }
export type Placement = {
  NumberMm: number, LetterMm: number, ElevationShift: number, Precise: boolean,
  IncreasingNumbers: boolean, IncreasingLetters: boolean
}
export type OrbitGeometry = {
  GridAnchor: Point | null, BatchPlacement: Placement | null,
  UpstreamEndpoint: Point | null, DownstreamEndpoint: Point | null, DirectionResolved: boolean,
  DeviceAxis: DeviceAxis | null, DeviceFloorZ: number | null,
  UpstreamAxisLabel: string, DownstreamAxisLabel: string, AxisSummary: string,
  NumericAxisIsX: boolean, Diagonal: number, DirectionDiagnostics: string[], RouteIssues: string[],
  UnmeasuredLinks?: UnmeasuredLink[],
  Segments: Segment[], SegmentLabels: Label[], RunLabels: Label[], AxisEdgeLabels: Label[],
  NumericTicks: Label[], LetterLabels: Label[], ColumnGridLines: Point[],
  RecognitionSummary: string, AnyTrayWidthAssumedDefault: boolean,
  Floors: Array<{ Label: string, ElevationText: string, Z: number,
    MinX: number, MaxX: number, MinY: number, MaxY: number, GridLines: Point[] }>,
  Cabinet: null | { Label: string, BaseZ: number, CenterX: number, CenterY: number, SizeX: number,
    SizeY: number, Height: number, Connection: Point, MountingFloorZ: number | null },
  Hose: null | { Start: Point, End: Point, LengthMillimetres: number, Label: string }
}
export type Review = { type: 'review', revision: number, session: string, selected: number, stale: boolean }
export type Row = {
  index: number, machine: string, circuit: string, upstream: string, handle: string,
  ready: boolean, issues: number, key: string | null, floor: number | null, axis: string | null
}
export type Anchor = {
  key: string | null, axis: string | null, floor: number | null, dx: number, dy: number,
  bl: number | null, port: boolean, anchored: boolean, caption: string, detail: string, warning: string
}
export type Run = { kind: string, label: string, length: number | null, width: number | null, segments: string[], source: string }
export type SceneData = {
  geometry: OrbitGeometry | null, location: Anchor | null, ground: number | null,
  runs: Run[] | null, issues: string[], hose: null | { LengthMillimetres: number, DiameterMillimetres: number | null }
}
export type Layers = { cable: boolean, tray: boolean, conduit: boolean, hose: boolean, grid: boolean,
  survey: boolean, labels: boolean }
export type View = 'orbit' | 'top' | 'front'
export type Focus = 'selection' | 'current' | 'overview' | 'start' | 'end' | 'compare' | `gap:${string}`
export const metres = (value: number | null | undefined) => value == null ? '—' : Number((value / 1000).toFixed(3)) + ' m'
