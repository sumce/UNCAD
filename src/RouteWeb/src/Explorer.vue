<script setup lang="ts">
import { ref, computed, nextTick, watch } from 'vue'
import { Cable, Database, Search, X, Plug, Columns3, Network, TriangleAlert, ChevronLeft, ChevronRight, Radio } from '@lucide/vue'
import type { Row } from './model.ts'
import { normalize, searchSurvey, type Survey, type Equipment } from './survey.ts'

const props = defineProps<{
  mode: 'review' | 'survey', survey: Survey | null, rows: Row[], active: Row | null,
  selected: Row | null, target: Equipment | null, stale: boolean, badges?: Map<number,string>
}>()
const emit = defineEmits<{
  switch: [value: 'review' | 'survey'], row: [value: Row], equipment: [value: Equipment]
}>()
const search = ref<HTMLInputElement>(), list = ref<HTMLElement>()
const routeTerm = ref(''), surveyTerm = ref(''), kind = ref<Equipment['kind'] | 'all'>('all')
const floor = ref(0), local = ref(false), page = ref(0)
const reviewing = computed(() => props.mode === 'review')
const term = computed({
  get: () => reviewing.value ? routeTerm.value : surveyTerm.value,
  set: value => { if (reviewing.value) routeTerm.value = value; else surveyTerm.value = value }
})
const machine = computed(() => props.selected?.machine ?? props.active?.machine)
const results = computed(() => {
  if (reviewing.value) {
    const query = normalize(routeTerm.value).replace(/^#/,'')
    return props.rows.filter(row => (!local.value || !machine.value || row.machine === machine.value)
      && (!query || [row.machine,row.circuit,row.upstream,row.handle,row.axis].some(value => value && normalize(value).includes(query))))
  }
  return props.survey ? searchSurvey(props.survey,surveyTerm.value,floor.value,kind.value) : []
})
const size = 80
const pages = computed(() => Math.ceil(results.value.length / size))
const visible = computed(() => results.value.slice(page.value*size,(page.value+1)*size))
const icons = { panel: Columns3, bus: Network, port: Plug }
const types = { panel: 'I-Line 盘', bus: '母线', port: '插接口' }
const marked = (row: Row | Equipment) => 'index' in row ? row === props.selected : row === props.target
function choose(row?: Row | Equipment) {
  if (!row) return
  if ('index' in row) emit('row',row)
  else emit('equipment',row)
}
function step(by: number) {
  const items = results.value
  const i = items.findIndex(marked)
  if (items.length) choose(items[i < 0 ? 0 : Math.min(items.length-1, Math.max(0, i+by))])
}
function clear() { term.value = ''; kind.value = 'all'; floor.value = 0; local.value = false }
async function reveal() {
  const i = results.value.findIndex(marked)
  if (i < 0) return
  page.value = Math.floor(i/size)
  await nextTick()
  const item = list.value?.querySelector('[aria-current="true"]')
  if (!item || !list.value) return
  const outer = list.value.getBoundingClientRect(), rect = item.getBoundingClientRect()
  if (rect.top < outer.top || rect.bottom > outer.bottom) item.scrollIntoView({ block:'center' })
}
watch([term,kind,local,floor,reviewing,() => props.rows,() => props.survey, () => local.value && reviewing.value && machine.value], () => {
  page.value = 0
  list.value?.scrollTo(0,0)
})
watch([() => props.target,() => props.selected,reviewing], () => {
  if (reviewing.value && props.selected && !results.value.some(marked)) clear()
  if (!reviewing.value && props.target && !results.value.some(marked)) clear()
  void reveal()
}, { flush: 'post' })
watch(page, () => list.value?.scrollTo(0,0))
defineExpose({ focus: () => { search.value?.focus(); search.value?.select() }, step })
</script>

<template>
  <aside class="explorer">
    <div class="tabs">
      <button :aria-pressed="reviewing" @click="emit('switch','review')"><Cable/>回路
        <span v-if="rows.length">{{ rows.length }}</span></button>
      <button :aria-pressed="!reviewing" @click="emit('switch','survey')"><Database/>定位库</button>
    </div>
    <div class="filter">
      <label class="search"><Search/>
        <input ref="search" v-model="term" :placeholder="reviewing ? '机台、回路、图框或上游' : '盘号、母线、口号或轴位'"
               aria-label="搜索" @keydown.enter.prevent="choose(results[0])" @keydown.esc="term = ''">
        <button v-if="term" title="清空" @click="term = ''"><X/></button>
        <kbd v-else>/</kbd>
      </label>
      <div v-if="reviewing" class="scope">
        <button :aria-pressed="!local" @click="local=false">整批</button>
        <button :aria-pressed="local" :disabled="!machine" @click="local=true">同机台</button>
        <span v-if="local" class="truncate">{{ machine }}</span>
      </div>
      <div v-else class="selects">
        <select v-model="kind" aria-label="设备类型">
          <option value="all">全部类型</option>
          <option value="panel">I-Line 盘</option>
          <option value="bus">母线</option>
          <option value="port">插接口</option>
        </select>
        <select v-model="floor" aria-label="楼层">
          <option :value="0">全部楼层</option>
          <option :value="2">2F</option><option :value="1">1F</option>
        </select>
      </div>
    </div>
    <div class="result-count">
      <span>{{ reviewing ? '图框' : '定位记录' }} · {{ results.length.toLocaleString() }}</span>
      <button v-if="term || floor || local || kind!=='all'" @click="clear">清除筛选</button>
      <button v-else-if="results.length" @click="reveal">定位当前</button>
    </div>
    <div ref="list" class="list" role="list" @keydown.down.prevent="step(1)" @keydown.up.prevent="step(-1)">
      <button v-for="item in visible" :key="'index' in item ? item.index : item.key" class="entry"
              :aria-current="marked(item)" @click="choose(item)">
        <template v-if="'index' in item">
          <div class="route-title"><strong class="truncate" :title="item.circuit">{{ item.circuit || '未命名回路' }}</strong>
            <span v-if="badges?.has(item.index)" class="batch-badge">{{ badges.get(item.index) }}</span>
            <Radio v-if="item===active" class="blue" aria-label="CAD 当前选中"/>
            <TriangleAlert v-if="item.issues || !item.ready" class="orange" aria-label="待核对"/>
          </div>
          <small class="truncate">{{ item.machine }} · #{{ item.handle || item.index+1 }}</small>
          <small class="truncate" :title="item.upstream">{{ item.upstream || '无上游编号' }}</small>
        </template>
        <template v-else>
          <span class="entry-icon"><component :is="icons[item.kind]"/></span>
          <div class="entry-data">
            <strong class="truncate" :title="item.key">{{ item.key }}</strong>
            <small>{{ types[item.kind] }} · {{ item.floor }}F · {{ item.kind==='bus' ? item.ports.length+' 个口位' : item.axis }}</small>
          </div>
        </template>
      </button>
      <div v-if="!results.length" class="empty-list">
        {{ reviewing && !rows.length ? stale ? '当前核对已失效' : '等待 U1U 清单确认' : '没有匹配结果' }}
        <button v-if="rows.length || !reviewing" @click="clear">重置筛选</button>
      </div>
    </div>
    <footer class="pagination" v-if="pages > 1">
      <button title="上一页" :disabled="!page" @click="page--"><ChevronLeft/></button>
      <span>第 {{ page+1 }} / {{ pages }} 页</span>
      <button title="下一页" :disabled="page >= pages-1" @click="page++"><ChevronRight/></button>
    </footer>
  </aside>
</template>
