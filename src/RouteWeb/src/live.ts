import { computed, onBeforeUnmount, onMounted, ref, shallowRef } from 'vue'
import type { Review, Row, SceneData } from './model.ts'
import { planBatch, type Batch } from './batch.ts'
import { parseSurvey, type Equipment, type Survey } from './survey.ts'

function getTicket(): string {
  const id = 'uncad-route-key'
  const token = location.hash.slice(1)
  if (token) history.replaceState(null, '', location.pathname)
  try {
    if (token) sessionStorage.setItem(id, token)
    return token || sessionStorage.getItem(id) || ''
  } catch { return token }
}

export function useWorkspace() {
  const key = getTicket()
  const connected = ref(false), follow = ref(true), busy = ref(false)
  const mode = ref<'review' | 'survey'>('survey')
  const rows = shallowRef<Row[]>([]), selected = shallowRef<Row | null>(null)
  const scene = shallowRef<SceneData | null>(null), survey = shallowRef<Survey | null>(null)
  const target = shallowRef<Equipment | null>(null)
  const batch = shallowRef<Batch | null>(null), separate = ref(false), completed = ref(-1)
  const displaying = computed(() => (separate.value ? batch.value?.separate : batch.value?.placed) ?? [])
  const loadingBatch = computed(() => completed.value >= 0)
  let batchRequest: AbortController | undefined
  const problem = ref(''), surveyError = ref(''), connectionError = ref('')
  const state = shallowRef<Review>({ type: 'review', session: '', selected: -1, stale: false, revision: -1 })
  const activeRow = computed(() => rows.value[state.value.selected] ?? null)
  let sock: WebSocket | null = null, timer = 0, attempt = 0, closed = false
  let active: AbortController | undefined, catalog: AbortController | undefined, reference: AbortController | undefined

  function request(path: string, signal: AbortSignal) {
    return fetch(path, { signal, cache: 'no-store', redirect: 'error', credentials: 'omit',
      headers: { Authorization: 'Bearer ' + key } }).then(r => {
        if (!r.ok) throw Error(String(r.status))
        return r
      })
  }
  function clearScene() {
    active?.abort()
    selected.value = null
    scene.value = null
    problem.value = ''
    busy.value = false
  }
  function leaveBatch() {
    batchRequest?.abort()
    batchRequest = undefined
    batch.value = null
    completed.value = -1
    separate.value = false
  }
  function clearReview() {
    leaveBatch()
    catalog?.abort()
    catalog = undefined
    rows.value = []
    clearScene()
  }
  async function loadSurvey() {
    reference?.abort()
    const ctl = reference = new AbortController()
    surveyError.value = ''
    try {
      const text = await (await request('/reference', ctl.signal)).text()
      if (ctl.signal.aborted) return
      const data = parseSurvey(text)
      survey.value = data
      // Focus the middle of the first surveyed bank on initial open. No fabricated circuit.
      const bank = data.buses.find(b => b.bl != null && b.ports.length >= 6)
      target.value = bank?.ports[Math.floor(bank.ports.length / 2)] ?? data.panels[0] ?? null
    } catch {
      if (!ctl.signal.aborted) surveyError.value = '定位库载入失败，请重试。'
    }
  }
  async function selectRow(row: Row | null, manual = true) {
    if (manual) follow.value = false
    mode.value = 'review'
    clearScene()
    if (!row || !state.value.session || state.value.stale) return
    selected.value = row
    const cached = batch.value?.scenes.get(row.index)
    if (cached) {
      scene.value = cached
      if (cached.geometry?.Segments.length) separate.value = batch.value!.badges.get(row.index) === '未定位'
      return
    }
    busy.value = true
    const ctl = active = new AbortController()
    try {
      const value: SceneData = await (await request('/scene/' + state.value.session + '/' + row.index, ctl.signal)).json()
      if (!ctl.signal.aborted) {
        scene.value = value
        // Rejoin the group on a successful retry instead of leaving a fresh
        // inspector beside stale geometry and the previous failure count.
        if (batch.value && row.ready) {
          const cache = new Map(batch.value.scenes).set(row.index,value)
          batch.value = planBatch(rows.value,cache)
          if (value.geometry?.Segments.length) separate.value = batch.value.badges.get(row.index) === '未定位'
        }
      }
    } catch {
      if (!ctl.signal.aborted) problem.value = '回路载入失败，请重试或回到 CAD 检查当前图框。'
    } finally {
      if (!ctl.signal.aborted) busy.value = false
    }
  }
  async function showAll() {
    if (batch.value || loadingBatch.value) { leaveBatch(); return }
    const { session, stale } = state.value
    const list = rows.value
    if (!session || stale || list.length < 2) return
    const ctl = batchRequest = new AbortController()
    follow.value = false
    mode.value = 'review'
    problem.value = ''
    const cache = new Map<number,SceneData>()
    if (selected.value && scene.value) cache.set(selected.value.index,scene.value)
    const todo = list.filter(row => row.ready && !cache.has(row.index))
    completed.value = list.length - todo.length
    let cursor = 0
    async function worker() {
      while (cursor < todo.length && !ctl.signal.aborted) {
        const row = todo[cursor++]
        try {
          const value = await (await request('/scene/' + session + '/' + row.index,ctl.signal)).json()
          if (!ctl.signal.aborted) cache.set(row.index,value)
        } catch {
          // A single failed frame does not discard the rest of the review.
        }
        if (!ctl.signal.aborted) completed.value++
      }
    }
    await Promise.all(Array.from({ length:Math.min(5,todo.length) },worker))
    if (ctl.signal.aborted || state.value.session !== session || state.value.stale) return
    completed.value = -1
    batchRequest = undefined
    const result = planBatch(list, cache)
    batch.value = result
    separate.value = !result.placed.length
    if (!displaying.value.some(e => e.row === selected.value) && displaying.value.length)
      void selectRow(displaying.value[0].row,false)
  }
  function switchGroup() {
    const group = separate.value ? batch.value?.placed : batch.value?.separate
    if (group?.length) void selectRow(group[0].row)
  }
  function selectEquipment(item: Equipment) {
    leaveBatch()
    if (state.value.session) follow.value = false
    mode.value = 'survey'
    target.value = item
  }
  function sync() {
    leaveBatch()
    follow.value = true
    if (state.value.session) void selectRow(activeRow.value, false)
  }
  async function update(next: Review) {
    const previous = state.value
    if (next.revision < previous.revision) return
    state.value = next
    if (!next.session || next.stale) {
      clearReview()
      if (!next.session) {
        follow.value = true
        mode.value = 'survey'
      } else mode.value = 'review'
      return
    }
    // While one catalog is in flight, selection changes only update state. The
    // response below resolves the latest row without refetching all frame names.
    if (previous.session === next.session && !previous.stale && catalog) return
    if (previous.session !== next.session || previous.stale || !rows.value.length) {
      clearReview()
      follow.value = true
      mode.value = 'review'
      busy.value = true
      const ctl = catalog = new AbortController()
      try {
        const list: Row[] = await (await request('/review/' + next.session, ctl.signal)).json()
        if (ctl.signal.aborted) return
        rows.value = list
        busy.value = false
      } catch {
        if (!ctl.signal.aborted) {
          problem.value = '未能读取本批图框，请重试。'
          busy.value = false
        }
        return
      } finally {
        if (catalog === ctl) catalog = undefined
      }
    }
    if (follow.value) void selectRow(activeRow.value, false)
  }
  function connect() {
    window.clearTimeout(timer)
    if (!/^[a-f0-9]{64}$/.test(key) || location.hostname !== '127.0.0.1') {
      connectionError.value = '请从 UNCAD 的 U1U 或 U1SET 点击「打开 Web 3D」。'
      return
    }
    if (closed || (sock && sock.readyState <= WebSocket.OPEN)) return
    connectionError.value = ''
    sock = new WebSocket('ws://' + location.host + '/live', ['uncad.v1', 'key.' + key])
    sock.onopen = () => {
      attempt = 0
      connected.value = true
      void loadSurvey()
    }
    sock.onmessage = event => {
      try {
        const msg: Review = JSON.parse(event.data)
        if (msg.type === 'review') void update(msg)
      } catch { sock?.close() }
    }
    sock.onclose = () => {
      connected.value = false
      clearReview()
      state.value = { type: 'review', session: '', selected: -1, stale: false, revision: -1 }
      reference?.abort()
      target.value = survey.value = null
      if (closed) return
      connectionError.value = '已断开连接。请确认 Web 服务正在运行，端口变更后请从 UNCAD 重新打开。'
      if (++attempt <= 6) timer = window.setTimeout(connect, Math.min(1000 * 2 ** (attempt - 1), 12000))
    }
  }
  function retry() {
    if (!connected.value) { attempt = 0; connect() }
    else if (problem.value && selected.value) void selectRow(selected.value, false)
    else if (problem.value) void update(state.value)
    else void loadSurvey()
  }
  onMounted(connect)
  onBeforeUnmount(() => {
    closed = true
    window.clearTimeout(timer)
    sock?.close()
    clearReview()
    reference?.abort()
  })
  return { connected, follow, busy, mode, rows, selected, scene, survey, target, state, activeRow,
    batch, displaying, separate, completed, loadingBatch, leaveBatch, showAll, switchGroup,
    problem, connectionError, surveyError, selectRow, selectEquipment, sync, retry }
}
