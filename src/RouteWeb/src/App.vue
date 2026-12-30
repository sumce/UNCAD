<script setup lang="ts">
import { ref, computed, watch, onMounted, onBeforeUnmount, shallowRef, nextTick } from 'vue'
import {
  Box, Grid2X2, Columns3, Maximize, Minimize, Minus, Plus, RotateCcw, Focus, Radio,
  PanelRightClose, PanelRightOpen, PanelLeftOpen, PanelLeftClose, CircleHelp, X, Mouse,
  Cable, CircleAlert, RefreshCw, Layers, ArrowLeft, MapPin, Database, Network
} from '@lucide/vue'
import Explorer from './Explorer.vue'
import Inspector from './Inspector.vue'
import { useWorkspace } from './live.ts'
import { Viewport } from './viewport.ts'
import { Assembly } from './solids.ts'
import { buildRoute, buildBatch } from './route.ts'
import { addSurvey } from './plant.ts'
import { anchorMatch, type Equipment } from './survey.ts'
import type { Layers as Visibility, View, Row, Focus as FocusMode } from './model.ts'

const { connected, follow, busy, mode, rows, selected, scene, survey, target, state, activeRow,
  batch, displaying, separate, completed, loadingBatch, leaveBatch, showAll, switchGroup,
  problem, connectionError, surveyError, selectRow, selectEquipment, sync, retry } = useWorkspace()
const stage = ref<HTMLElement>(), overlay = ref<HTMLCanvasElement>(), explorer = ref<InstanceType<typeof Explorer>>()
const viewer = shallowRef<Viewport | null>(null)
const showList = ref(innerWidth >= 790), showInfo = ref(innerWidth >= 1020)
const full = ref(false), help = ref<HTMLDialogElement>()
const graphics = ref(''), angle = ref<View>('orbit'), focusFloor = ref(false), highlight = ref('')
const layers = ref<Visibility>({ cable:true, tray:true, conduit:true, hose:true, grid:true, survey:true, labels:true })
const fromLibrary = computed(() => mode.value === 'survey')
const linked = computed(() => anchorMatch(survey.value, scene.value?.location ?? null))
const aligned = computed(() => linked.value && scene.value?.geometry?.DirectionResolved && scene.value.ground != null)
const layerNames = { cable:'电缆', tray:'桥架', conduit:'线管', hose:'软管', grid:'轴网', survey:'定位环境', labels:'标注' }
const controls = computed(() => {
  const g = scene.value?.geometry
  const options: (keyof Visibility)[] = []
  if (!fromLibrary.value && batch.value) {
    const list = displaying.value
    options.push('cable')
    if (list.some(r => r.data.geometry!.Segments.some(s => s.Channel?.Kind === 'tray'))) options.push('tray')
    if (list.some(r => r.data.geometry!.Segments.some(s => s.Channel?.Kind === 'conduit'))) options.push('conduit')
    if (list.some(r => r.data.geometry!.Hose)) options.push('hose')
    if (!separate.value && list.some(r => r.data.location?.anchored)) options.push('survey')
  } else if (!fromLibrary.value && g) {
    options.push('cable')
    if (g.Segments.some(s => s.Channel?.Kind === 'tray')) options.push('tray')
    if (g.Segments.some(s => s.Channel?.Kind === 'conduit')) options.push('conduit')
    if (g.Hose) options.push('hose')
    if (aligned.value) options.push('survey')
  }
  return options.concat('grid','labels')
})
const message = computed(() => {
  if (graphics.value || connectionError.value) return graphics.value || connectionError.value
  if (!connected.value) return '正在连接 UNCAD…'
  if (fromLibrary.value) return surveyError.value || (!survey.value ? '正在载入 FAB 定位库…'
    : !survey.value.byKey.size ? '当前安装包未包含定位库。可在 U1SET 导入定位表后用 U1U 核对回路。' : '')
  if (state.value.stale) return '图框或定位信息已更改，原路线已隐藏。请回到 U1U 核对。'
  if (batch.value) return displaying.value.length ? '' : batch.value.failed
    ? '本批回路载入失败。请退出全部回路后重试。' : '本批没有可重建的线路。'
  if (problem.value) return problem.value
  if (busy.value) return '正在重建路线…'
  if (!state.value.session) return '打开 U1U 清单确认页后，这里将实时显示当前回路。'
  if (!selected.value) return '请在清单中选择一个图框。'
  if (!scene.value?.geometry) return '这个图框没有可重建的线路。'
  return ''
})
const heading = computed(() => fromLibrary.value ? target.value?.key || 'FAB 定位库'
  : selected.value ? selected.value.machine + ' / ' + selected.value.circuit : '回路重建')
const views = [
  { key:'orbit', icon:Box, title:'三维' },{ key:'top', icon:Grid2X2, title:'俯视' },
  { key:'front', icon:Columns3, title:'立面' }
] as const
function view(key: View) {
  angle.value = key
  viewer.value?.view(key)
}
function focusRoute(which: FocusMode) {
  if (which === 'compare') {
    layers.value.grid = true
    layers.value.labels = true
    view('top')
    if (innerWidth < 1020) showInfo.value = false
  }
  viewer.value?.fit(which)
}
async function focusTall() {
  const tall = batch.value?.tall
  if (!tall?.length) return
  const i = tall.findIndex(item => item.row.index === selected.value?.index)
  chooseRow(tall[(i + 1) % tall.length].row)
  await nextTick()
  focusRoute('current')
}
function openSection(value: 'review' | 'survey') {
  if (value === 'review') {
    if (selected.value && !follow.value) mode.value = value
    else { mode.value = value; sync() }
  } else {
    leaveBatch()
    if (state.value.session) follow.value = false
    mode.value = value
  }
}
function chooseRow(row: Row) {
  if (innerWidth < 790) showList.value = false
  void selectRow(row)
}
function chooseEquipment(item: Equipment) {
  if (innerWidth < 790) showList.value = showInfo.value = false
  selectEquipment(item)
}
function toggleSegment(key: string) {
  highlight.value = key === highlight.value ? '' : key
  if (innerWidth < 1020) showInfo.value = false
}
function focusGap(id: string) {
  layers.value.cable = layers.value.labels = true
  if (innerWidth < 1020) showInfo.value = false
  view('orbit')
  viewer.value?.fit(`gap:${id}`)
}
function pick(key: string) {
  if (key.startsWith('gap:')) { focusGap(key.slice(4)); return }
  if (key.startsWith('circuit:')) {
    const row = rows.value[Number(key.slice(8))]
    if (row) chooseRow(row)
    return
  }
  if (key.startsWith('seg:')) { toggleSegment(key.slice(4)); return }
  const item = survey.value?.byKey.get(key)
  if (item && fromLibrary.value) selectEquipment(item)
}
function render(preserve = false) {
  const viewport = viewer.value
  if (!viewport) return
  try {
    if (fromLibrary.value && survey.value && target.value) {
      const assembly = new Assembly()
      const item = target.value
      addSurvey(assembly,survey.value,item, { route:false, overview:focusFloor.value,
        radius: item.kind === 'bus' ? Math.abs(item.end - item.start)*.54 : 9800 })
      viewport.setModel(assembly.finish(),preserve)
    } else if (!fromLibrary.value && batch.value) {
      viewport.setModel(buildBatch(displaying.value, selected.value?.index ?? -1,
        survey.value,highlight.value,separate.value),preserve)
    } else if (!fromLibrary.value && scene.value?.geometry)
      viewport.setModel(buildRoute(scene.value,survey.value,highlight.value),preserve)
    else viewport.setModel(new Assembly())
  } catch {
    viewport.setModel(new Assembly())
    graphics.value = '三维场景构建失败。可核对右侧明细，或选择其他记录。'
  }
}
watch([scene, mode, target, batch, separate], ([value,section,item,group,loose], [old,prev,last,oldGroup,oldLoose]) => {
  if (section === prev && section === 'survey' && item === last) return
  if (section === prev && section === 'review' && value === old && group === oldGroup && loose === oldLoose) { render(true); return }
  if (focusFloor.value) view('orbit')
  focusFloor.value = false
  highlight.value = ''
  if (graphics.value.startsWith('三维场景')) graphics.value = ''
  render(!!group && group === oldGroup && loose === oldLoose)
})
watch(focusFloor, () => render())
watch(highlight, () => render(true))
// Hiding the context of a route must never blank the independent survey browser.
const shownLayers = computed(() => ({ ...layers.value, survey:fromLibrary.value || layers.value.survey }))
watch(shownLayers, value => viewer.value?.setLayers(value))
watch(heading, label => { document.title = label + ' · UNCAD Web 3D' })
function floorView() {
  focusFloor.value = !focusFloor.value
  view(focusFloor.value ? 'top' : 'orbit')
}
function fullscreen() {
  if (document.fullscreenElement) void document.exitFullscreen()
  else void document.documentElement.requestFullscreen().catch(() => { showList.value = showInfo.value = false })
}
function updateFull() { full.value = !!document.fullscreenElement }
async function keydown(e: KeyboardEvent) {
  if (e.ctrlKey || e.altKey || e.metaKey || help.value?.open ||
    (e.target as HTMLElement).matches('input,select,textarea,[contenteditable]')) return
  if (e.key === '/') {
    e.preventDefault()
    if (!showList.value) togglePanel(true)
    await nextTick()
    explorer.value?.focus()
    return
  }
  else if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    if ((e.target as HTMLElement).closest('.list')) return
    explorer.value?.step(e.key === 'ArrowDown' ? 1 : -1)
  } else if (e.key === 'f' || e.key === 'F') viewer.value?.fit()
  else if (e.key === 'Escape') { highlight.value = ''; if (innerWidth < 790) showList.value = showInfo.value = false }
  else if (e.key === '?') help.value?.showModal()
  else if (e.key === '1' || e.key === '2' || e.key === '3') view(views[Number(e.key)-1].key)
  else return
  e.preventDefault()
}
function togglePanel(left: boolean) {
  if (left) {
    showList.value = !showList.value
    if (innerWidth < 1020 && showList.value) showInfo.value = false
  } else {
    showInfo.value = !showInfo.value
    if (innerWidth < 1020 && showInfo.value) showList.value = false
  }
}
onMounted(() => {
  try {
    viewer.value = new Viewport(stage.value!,overlay.value!,pick,msg => { graphics.value = msg })
    viewer.value.setLayers(shownLayers.value)
    render()
  } catch { graphics.value = '浏览器无法启动 WebGL 2。请启用图形加速，或使用支持 WebGL 2 的浏览器。' }
  window.addEventListener('keydown',keydown)
  document.addEventListener('fullscreenchange',updateFull)
})
onBeforeUnmount(() => {
  viewer.value?.dispose()
  window.removeEventListener('keydown',keydown)
  document.removeEventListener('fullscreenchange',updateFull)
})
</script>

<template>
  <header class="top">
    <div class="brand">
      <svg viewBox="0 0 36 36" fill="none" aria-hidden="true"><path fill="#1556CE" d="M18 0 34 9V27L18 36 2 27V9Z"/>
        <path d="M9 12v11l9 5 9-5V12M18 9v13" stroke="white" stroke-width="3.1" stroke-linecap="square"/></svg>
      <strong>UNCAD</strong><span>Web 3D</span>
    </div>
    <div class="breadcrumb"><button :title="showList?'收起列表':'展开列表'" @click="togglePanel(true)">
      <PanelLeftClose v-if="showList"/><PanelLeftOpen v-else/></button>
      <span class="kind">{{ fromLibrary ? '定位库' : batch ? '全部回路' : '回路重建' }}</span><span class="divider">/</span>
      <b class="truncate">{{ heading }}</b>
    </div>
    <div class="top-actions">
      <span class="status" :class="{ offline:!connected }"><i/>{{ connected ? 'CAD 已连接' : '未连接' }}</span>
      <button class="follow" :aria-pressed="follow" @click="follow ? follow=false : sync()"
              :disabled="!state.session || state.stale" :title="!state.session?'进入 U1U 后自动跟随':follow?'暂停跟随，独立浏览':'返回 CAD 当前图框'">
        <Radio/>{{ follow ? '跟随 CAD' : '恢复跟随' }}</button>
      <button title="操作帮助 (?)" @click="help?.showModal()"><CircleHelp/></button>
      <button title="全屏" @click="fullscreen"><Minimize v-if="full"/><Maximize v-else/></button>
      <button :title="showInfo?'收起详情':'展开详情'" @click="togglePanel(false)">
        <PanelRightClose v-if="showInfo"/><PanelRightOpen v-else/></button>
    </div>
  </header>
  <main>
    <Explorer v-show="showList" ref="explorer" :mode="mode" :survey="survey" :rows="rows" :target="target"
              :active="activeRow" :selected="selected" :stale="state.stale" :badges="batch?.badges"
              @switch="openSection" @row="chooseRow" @equipment="chooseEquipment"/>
    <section class="workspace">
      <div class="stage" ref="stage">
        <canvas ref="overlay" class="overlay"></canvas>
        <div v-if="!fromLibrary && rows.length > 1 && !state.stale" class="batch-menu floating">
          <button class="batch-toggle" :aria-pressed="!!batch || loadingBatch" @click="showAll"
            :title="batch ? '只查看当前回路' : loadingBatch ? '停止载入' : '同场重建本批所有回路，不受左侧筛选影响'">
            <Network/>{{ batch ? '单回路' : loadingBatch ? '取消 ' + completed + ' / ' + rows.length : '全部回路' }}</button>
        </div>
        <div v-if="batch" class="batch-summary floating" role="status">
          <b>{{ separate ? '未定位并排' : '同轴网' }} {{ displaying.length }} / {{ rows.length }}</b>
          <span v-if="separate">仅比较走向</span>
          <span v-else-if="batch.precise < batch.placed.length">{{ batch.placed.length - batch.precise }} 估位</span>
          <button v-if="!separate && batch.tall.length" class="orange" @click="focusTall"
            title="竖向跨度超出初始取景，点击逐条定位，点全貌可看完整范围">竖向超长 {{ batch.tall.length }}</button>
          <button v-if="batch.separate.length && batch.placed.length" @click="switchGroup">
            {{ separate ? '返回轴网 ' + batch.placed.length : '未定位 ' + batch.separate.length }}</button>
          <span v-if="rows.length > batch.placed.length + batch.separate.length" class="orange"
                title="左侧列表标明了无线段和载入失败的图框">未重建 {{ rows.length - batch.placed.length - batch.separate.length }}</span>
          <button v-if="scene?.geometry && displaying.length" @click="focusRoute('current')"><Focus/>聚焦当前</button>
        </div>
        <template v-if="!message">
          <div class="views floating">
            <button v-for="(choice,i) of views" :key="choice.key" :aria-pressed="angle===choice.key"
                    :title="choice.title+' ('+(i+1)+')'" @click="view(choice.key)"><component :is="choice.icon"/>{{ choice.title }}</button>
            <i/>
            <button v-if="fromLibrary" :aria-pressed="focusFloor" @click="floorView"><MapPin/>{{ focusFloor ? '返回局部':'整层' }}</button>
            <button v-else :title="batch ? '显示全部线路与轴网' : '同时显示上下游楼层'" @click="viewer?.fit('overview')"><Layers/>全貌</button>
          </div>
          <div class="zoom floating">
            <button title="放大" @click="viewer?.zoom(1.35)"><Plus/></button>
            <button title="缩小" @click="viewer?.zoom(1/1.35)"><Minus/></button>
            <button title="适应视图 (F)" @click="viewer?.fit()"><Focus/></button>
            <button title="恢复三维视角" @click="focusFloor=false;view('orbit');viewer?.fit()"><RotateCcw/></button>
          </div>
          <div class="layers floating" aria-label="图层">
            <button v-for="k of controls" :key="k" :aria-pressed="layers[k]" :class="k"
                    @click="layers[k]=!layers[k]"><i/>{{ layerNames[k] }}</button>
          </div>
          <button v-if="fromLibrary && state.session && !state.stale" class="back floating" @click="sync">
            <ArrowLeft/>回到当前回路</button>
        </template>
        <div v-else class="message" role="status">
          <CircleAlert v-if="connectionError || graphics || problem || state.stale || surveyError"/>
          <Cable v-else/>
          <strong>{{ message }}</strong>
          <button v-if="!graphics && (connectionError || problem || surveyError)" @click="retry"><RefreshCw/>重试</button>
          <button v-else-if="!fromLibrary && !busy && !graphics && survey" @click="openSection('survey')"><Database/>查看定位库</button>
        </div>
      </div>
      <footer class="strip">
        <span><Mouse/>左键旋转　右键平移　滚轮缩放</span>
        <span v-if="fromLibrary && focusFloor" class="truncate">整层示意 · 盘柜和母线已加粗，位置按定位库显示</span>
        <span v-else-if="fromLibrary && survey" class="truncate">{{ survey.panels.length }} 台盘柜 · {{ survey.buses.length }} 条母线 · {{ survey.ports.length.toLocaleString() }} 个插接口</span>
        <span v-else-if="batch" class="truncate">{{ scene?.geometry ? '橙色为当前回路 · 点击其他线路切换' : '当前图框无可显示的线路' }}</span>
        <span v-else class="truncate">{{ state.stale ? '数据已失效' : aligned ? '内置环境已对齐' : '只读 · 不修改图纸' }}</span>
      </footer>
    </section>
    <Inspector v-show="showInfo" :target="target" :row="selected" :scene="scene" :linked="linked"
               :standalone="fromLibrary" :highlight="highlight" @equipment="chooseEquipment"
               @segment="toggleSegment" @gap="focusGap" @focus="focusRoute"/>
  </main>
  <dialog ref="help">
    <button class="close" title="关闭" @click="help?.close()"><X/></button>
    <h2>查看三维路线</h2>
    <p>在 CAD 执行 U1U，进入清单确认后可实时跟随当前图框。手动查看别的回路或设备时暂停跟随，点击「恢复跟随」返回。</p>
    <p>批量核对时点「全部回路」，整批线路按楼层和轴网叠加。估位使用轴位或推算层高。缺少楼层、轴位或方向的回路单独并排展示，间距不代表现场距离。左侧筛选仅影响列表。</p>
    <dl><dt>旋转 / 平移 / 缩放</dt><dd>左键 / 右键 / 滚轮</dd>
      <dt>切换三维、俯视、立面</dt><dd>1 / 2 / 3</dd>
      <dt>适应视图</dt><dd>双击 / F</dd>
      <dt>搜索 / 上一条 / 下一条</dt><dd>/　↑　↓</dd></dl>
    <p>点击图层名称控制显示，点击线路可高亮对应线段。定位库里的模型外形为示意，坐标与定位依据见右侧详情。网页只读，确认和写入仍需回到 CAD。</p>
  </dialog>
</template>
