<script setup lang="ts">
import { computed } from 'vue'
import { TriangleAlert, ChevronLeft, ChevronRight, ArrowUpRight, MapPin, LocateFixed, Info, CornerDownRight } from '@lucide/vue'
import { metres, type Row, type SceneData } from './model.ts'
import { trustedPoint, type Equipment, type SurveyPoint } from './survey.ts'
const props = defineProps<{
  target: Equipment | null, row: Row | null, scene: SceneData | null, highlight: string,
  linked: SurveyPoint | null, standalone: boolean
}>()
const emit = defineEmits<{
  equipment: [p: Equipment], segment: [key: string], gap: [id: string], focus: [which: 'start' | 'end' | 'compare']
}>()
const geo = computed(() => props.scene?.geometry)
const device = computed(() => geo.value?.DirectionResolved ? geo.value.DeviceAxis : null)
const bays = computed(() => {
  const d = device.value
  if (!d) return ''
  const rounded = Number(d.DeviationBays.toFixed(2))
  return (d.ExceedsLimit && rounded <= d.LimitBays ? '> ' + d.LimitBays : rounded) + ' 跨'
})
const signed = (n: number) => (n > .5 ? '+' : '') + metres(n)
const upstream = computed(() => props.scene?.location)
const directions = computed(() => [...new Set(geo.value?.DirectionDiagnostics?.filter(
  item => item && item !== device.value?.Issue) ?? [])])
const warnings = computed(() => [...new Set([
  ...props.scene?.issues ?? [], ...geo.value?.RouteIssues ?? [], ...(geo.value?.DirectionResolved ? [] : directions.value),
  upstream.value?.warning, geo.value?.AnyTrayWidthAssumedDefault ? '部分桥架宽度采用默认值 200 mm。' : ''
].filter(item => item && item !== device.value?.Issue))])
const distance = computed(() => geo.value?.Segments.reduce((sum,item) => sum + item.DistanceMillimetres,0))
const bus = computed(() => props.target?.kind === 'bus' ? props.target : props.target?.bus)
const port = computed(() => props.target?.kind === 'port' ? props.target : null)
const index = computed(() => port.value && bus.value ? bus.value.ports.indexOf(port.value) : -1)
const name = { panel:'I-Line 盘', port:'母线插接口', bus:'母线' }
const shift = (x: number, a: string, b: string) => (x < 0 ? a : x ? b : '') + ' ' + Math.abs(x) + ' mm'
</script>

<template>
  <aside class="inspector">
    <template v-if="standalone && target">
      <section>
        <div class="eyebrow"><MapPin/>{{ name[target.kind] }}<span>{{ target.ref }}</span></div>
        <h2>{{ target.key }}</h2>
        <div class="metrics">
          <div><small>所在楼层</small><b>{{ target.floor }}F</b></div>
          <div v-if="target.kind!=='bus'"><small>最近轴位</small><b>{{ target.axis }}</b></div>
          <div v-else><small>带号口位</small><b>{{ target.ports.length }}</b></div>
          <div v-if="bus"><small>BL+</small><b>{{ metres(bus.bl) }}</b></div>
        </div>
        <div v-if="bus && port" class="adjacent">
          <button :disabled="index<=0" @click="emit('equipment',bus.ports[index-1])"><ChevronLeft/>上一口</button>
          <button :disabled="index>=bus.ports.length-1" @click="emit('equipment',bus.ports[index+1])">下一口<ChevronRight/></button>
        </div>
      </section>
      <section v-if="target.kind!=='bus'">
        <h3>平面位置</h3>
        <dl>
          <dt>数字轴偏移</dt><dd>{{ shift(target.dx,'左','右') }}</dd>
          <dt>字母轴偏移</dt><dd>{{ shift(target.dy,'下','上') }}</dd>
          <dt>X 坐标</dt><dd>{{ target.x.toLocaleString() }} mm</dd>
          <dt>Y 坐标</dt><dd>{{ target.y.toLocaleString() }} mm</dd>
          <template v-if="port"><dt>口位方向</dt><dd>{{ port.side }}侧</dd></template>
          <template v-else><dt>盘柜朝向</dt><dd>{{ target.rotation }}°</dd></template>
        </dl>
      </section>
      <section v-if="target.kind!=='bus'">
        <h3>定位依据</h3>
        <dl>
          <dt>定位点</dt><dd>{{ target.evidence }}</dd>
          <template v-if="port && bus">
            <dt>所属母线</dt><dd><button class="link" @click="emit('equipment',bus)">{{ bus.key }}<ArrowUpRight/></button></dd>
            <dt>编号来源</dt><dd>{{ port.source }}</dd>
            <dt>盘线对应</dt><dd>{{ port.status }}</dd>
          </template>
        </dl>
        <p v-if="!trustedPoint(target)" class="warn"><TriangleAlert/>缺少唯一轮廓，此点仅供核对。</p>
      </section>
      <section v-else>
        <h3>插接口 <span>{{ target.ports.length }}</span></h3>
        <div class="ports">
          <button v-for="p of target.ports" :key="p.key" :title="p.key+' · '+p.axis" :class="{dubious:!trustedPoint(p)}"
                  @click="emit('equipment',p)">{{ p.key.split('-').at(-1) }}</button>
        </div>
      </section>
      <section class="muted-note"><Info/>
        <span v-if="bus">标高以 {{ bus.floor }}F 地面为基准。{{ bus.bl == null ? '该母线缺少 BL+，仅供核对平面位置。' : '口位编号不代表已接线或可用。' }}</span>
        <span v-else>盘柜按柜心和朝向定位，外观尺寸仅作示意。</span>
      </section>
    </template>
    <template v-else-if="row && scene">
      <section>
        <div class="eyebrow"><MapPin/>{{ row.machine }}<span>#{{ row.handle || row.index+1 }}</span></div>
        <h2>{{ row.circuit }}</h2>
        <div class="metrics" v-if="geo">
          <div><small>电缆实测</small><b>{{ metres(distance) }}</b></div>
          <div><small>线段</small><b>{{ geo.Segments.length }}</b></div>
          <div v-if="geo.Hose"><small>软管</small><b>{{ metres(geo.Hose.LengthMillimetres) }}</b></div>
        </div>
        <p v-else class="warn"><TriangleAlert/>没有可重建的带标线路。</p>
        <div v-if="geo?.UnmeasuredLinks?.length" class="route-breaks">
          <button v-for="link of geo.UnmeasuredLinks" :key="link.Id"
            :title="'定位缺标竖段 #' + link.Id" @click="emit('gap',link.Id)">
            <i aria-hidden="true"></i>缺毫米标 <span>#{{ link.Id }}</span><LocateFixed/>定位
          </button>
          <small>虚线不计量，后续标高待核实。</small>
        </div>
      </section>
      <section v-if="device" class="axis-check" :class="{ exceeded:device.ExceedsLimit }">
        <h3>设备轴位<button class="link" @click="emit('focus','compare')"
          title="俯视设备目标轴位和线路终点，显示轴网与标注"><LocateFixed/>俯视对比</button></h3>
        <div class="axis-pair">
          <div><small>设备应在</small><b>{{ device.ExpectedAxis }}</b></div>
          <div><small>终点最近轴位</small><b>{{ device.NearestAxis ?? '—' }}</b></div>
        </div>
        <div class="axis-distance"><span>平面偏差</span>
          <strong>{{ metres(device.DistanceMillimetres) }} · {{ bays }}</strong></div>
        <p v-if="device.ExceedsLimit" class="warn"><TriangleAlert/>超过 {{ device.LimitBays }} 跨，请核对设备轴位和沿线毫米标。</p>
        <details class="diagnosis" :key="row.index">
          <summary>偏差怎么算</summary>
          <p>数字轴 {{ signed(device.NumberOffset) }}，每跨 {{ metres(device.NumberPitch) }}。<br>
            字母轴 {{ signed(device.LetterOffset) }}，每跨 {{ metres(device.LetterPitch) }}。</p>
          <p>正值表示轴号增大。两方向按目标交点对应侧的轴距换算，取平面直线距离，超过 {{ device.LimitBays }} 跨才提示。标高单独核对。</p>
          <p v-if="device.Issue">{{ device.Issue }}</p>
          <p v-if="!device.NearestAxis">终点位于两轴正中或超出可编号范围，未指定最近轴位。</p>
        </details>
      </section>
      <section>
        <h3>上游定位</h3>
        <strong class="key">{{ row.upstream || '无上游编号' }}</strong>
        <p v-if="upstream">{{ upstream.caption }}</p>
        <p v-if="upstream" class="muted">{{ upstream.detail }}</p>
        <p v-else-if="geo">{{ geo.AxisSummary }}</p>
        <button v-if="linked" class="link" @click="emit('equipment',linked)">查看定位库<ArrowUpRight/></button>
        <p class="muted" v-else-if="upstream?.anchored">未叠加内置环境，按当前定位数据展示。</p>
        <div class="adjacent" v-if="geo?.DirectionResolved">
          <button @click="emit('focus','start')"><LocateFixed/>上游 {{ geo.UpstreamAxisLabel }}</button>
          <button @click="emit('focus','end')"><LocateFixed/>重建终点</button>
        </div>
        <p v-else-if="geo" class="warn"><TriangleAlert/>路线方向未确认，暂不绑定端点。</p>
        <details v-if="geo?.DirectionResolved && directions.length" class="diagnosis" :key="row.index">
          <summary>端点判定依据</summary>
          <p v-for="line of directions" :key="line">{{ line }}</p>
        </details>
      </section>
      <section v-if="warnings.length" class="warnings">
        <h3><TriangleAlert/>需核对 <span>{{ warnings.length }}</span></h3>
        <p v-for="item of warnings.slice(0,3)" :key="item">{{ item }}</p>
        <details v-if="warnings.length > 3" :key="row.index">
          <summary>其余 {{ warnings.length-3 }} 项</summary>
          <p v-for="item of warnings.slice(3)" :key="item">{{ item }}</p>
        </details>
      </section>
      <section v-if="scene.runs?.length">
        <h3>桥架与线管</h3>
        <div class="run" v-for="(item,i) of scene.runs" :key="i" :title="item.source">
          <span>{{ item.label }}</span><strong>{{ metres(item.length) }}</strong>
        </div>
      </section>
      <section v-if="geo">
        <h3>线路明细 <span>{{ geo.Segments.length }}</span></h3>
        <button v-for="(s,i) of geo.Segments" :key="s.Id" class="segment" :aria-pressed="highlight===s.Id"
                :title="'图元 '+s.Id" @click="emit('segment',s.Id)">
          <CornerDownRight/>{{ String(i+1).padStart(2,'0') }} · {{ s.Channel?.Kind==='tray' ? '桥架内' : s.Channel ? '线管内' : '电缆' }}
          <strong>{{ s.DistanceMillimetres }} mm</strong>
        </button>
        <p class="muted">{{ geo.RecognitionSummary }}</p>
      </section>
    </template>
    <div class="muted-note empty-aside" v-else><Info/>选中回路或定位记录后查看详情</div>
  </aside>
</template>
