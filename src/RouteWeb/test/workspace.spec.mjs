import { test, expect } from '@playwright/test'
import { start } from './fixture.mjs'
import { join } from 'node:path'
import { mkdirSync } from 'node:fs'

let host
let errors
const shot = async (page,name) => {
  if (!process.env.UNCAD_WEB_SHOTS) return
  mkdirSync(process.env.UNCAD_WEB_SHOTS,{ recursive:true })
  await page.evaluate(() => new Promise(ok => requestAnimationFrame(() => requestAnimationFrame(ok))))
  await page.screenshot({ path:join(process.env.UNCAD_WEB_SHOTS,name+'.png') })
}
test.beforeEach(async ({ page }) => {
  host = await start()
  await page.addInitScript(() => {
    const proto = CanvasRenderingContext2D.prototype
    const clear = proto.clearRect, text = proto.fillText
    window.rendered = []
    proto.clearRect = function(...args) {
      if (this.canvas.classList.contains('overlay')) window.rendered = []
      return clear.apply(this,args)
    }
    proto.fillText = function(...args) {
      if (this.canvas.classList.contains('overlay')) window.rendered.push(args[0])
      return text.apply(this,args)
    }
  })
  errors = []
  page.on('pageerror',e => errors.push(e.message))
  page.on('request',r => {
    if (new URL(r.url()).hostname !== '127.0.0.1') errors.push('nonlocal request')
  })
  await page.goto(host.url)
  await expect(page.locator('.status')).toHaveText('CAD 已连接')
  await expect(page.locator('.inspector h2')).toBeVisible()
  expect(new URL(page.url()).hash).toBe('')
})
test.afterEach(async () => {
  if (host) await host.close()
  host = null
  expect(errors).toEqual([])
})

test('survey search, adjacent numbered ports, floors, overlays and reload',async ({ page }) => {
  const search = page.getByRole('textbox',{name:'搜索'})
  await search.fill('DEMO-BUSA-1600A-83(8/F)')
  await search.press('Enter')
  await expect(page.locator('.inspector h2')).toHaveText('DEMO-BUSA-83')
  await expect(page.locator('.inspector')).toContainText('右 900 mm')
  await expect(page.locator('.inspector')).toContainText('上 1200 mm')
  await expect(page.locator('.inspector')).toContainText('4.9 m')
  await expect(page.locator('canvas.drawing')).toBeVisible()
  await expect(page.locator('.message')).toHaveCount(0)
  await shot(page,'equipment')
  await page.getByText('下一口').click()
  await expect(page.locator('.inspector h2')).toHaveText('DEMO-BUSA-84')
  await page.getByText('上一口').click()
  await expect(page.locator('.inspector h2')).toHaveText('DEMO-BUSA-83')
  await page.locator('.inspector .link').click()
  await expect(page.locator('.ports button').first()).toBeVisible()
  await page.locator('.ports button').first().click()
  await page.getByText('整层',{exact:true}).click()
  await expect(page.getByText('返回局部')).toBeVisible()
  await shot(page,'floor')
  await page.getByText('返回局部').click()
  await search.fill('DEMO-DECK-PP-02')
  await search.press('Enter')
  await expect(page.locator('.inspector h2')).toHaveText('DEMO-DECK-PP-02')
  await expect(page.locator('.inspector')).toContainText('2/P')
  await shot(page,'cabinet')
  await page.getByLabel('楼层',{exact:true}).selectOption('1')
  await expect(page.getByText('没有匹配结果',{exact:false})).toBeVisible()
  await page.getByText('重置筛选').click()
  await page.reload()
  await expect(page.locator('.status')).toHaveText('CAD 已连接')
  await expect(page.locator('.inspector h2')).toBeVisible()
})

test('real event stream, 464 same-name rows, independent inspection and invalidation',async ({ page }) => {
  const key = page.locator('.inspector .key')
  const measure = page.locator('.metrics').first()
  host.send('batch')
  await expect(key).toHaveText('DEMO-BUSA-83')
  await expect(page.locator('.result-count')).toContainText('464')
  await expect(page.locator('.layers button')).toHaveCount(7)
  await expect(measure).toContainText('35.2 m')
  await expect.poll(() => page.evaluate(() => window.rendered.join(' '))).toMatch(/1400mm.*9600mm.*14400mm.*4800mm.*5000mm.*上游/)
  await expect.poll(() => page.evaluate(() => window.rendered.join(' '))).toContain('应在  11/J')
  await shot(page,'route')
  await page.getByText('同机台',{exact:true}).click()
  await expect(page.locator('.entry')).toHaveCount(2)
  await page.locator('.entry').nth(1).click()
  await expect(key).toHaveText('DEMO-DECK-PP-02')
  await expect(page.locator('.follow')).toHaveText('恢复跟随')
  host.send('3')
  await expect(page.getByLabel('CAD 当前选中')).toHaveCount(0)
  await expect(page.locator('.list [aria-current="true"]')).toContainText('LAB001')
  await expect(page.locator('.follow')).toHaveText('恢复跟随')
  await page.locator('.follow').click()
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 2')
  await expect(key).toHaveText('DEMO-DECK-PP-02')
  await shot(page,'panel-route')
  host.send('2')
  await expect(page.locator('.message')).toContainText('没有可重建')
  await expect(page.locator('.segment')).toHaveCount(0)
  await expect(page.locator('.inspector .key')).toHaveText('DEMO-BUSA-83')
  host.send('stale')
  await expect(page.locator('.message')).toContainText('原路线已隐藏')
  await expect(page.locator('.entry')).toHaveCount(0)
  await expect(key).toHaveCount(0)
  host.send('0')
  await expect(key).toHaveText('DEMO-BUSA-83')
  await page.getByText('整批',{exact:true}).click()
  for (let i=0;i<464;i++) host.send(String(i))
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 232',{ timeout:10000 })
  await expect(key).toHaveText('DEMO-DECK-PP-02')
  await expect(page.locator('.list [aria-current="true"]')).toContainText('LAB232')
  host.send('end')
  await expect(key).toHaveCount(0)
  await expect(page.locator('.tabs button').nth(1)).toHaveAttribute('aria-pressed','true')
  await expect(page.locator('.inspector')).not.toContainText('LAB232')
})

test('device target and nearest intersection use the CAD result, with strict alert threshold and one-click plan view',async ({ page }) => {
  const card = page.locator('.axis-check')
  const rendered = () => page.evaluate(() => window.rendered.join(' '))
  host.send('batch')
  await expect(card).toContainText('11/J')
  host.send('8')
  await expect(card).toContainText('44/V')
  await expect(card).toContainText('45/V')
  await expect(card).toContainText('6 m · 1.25 跨')
  await expect(card.locator('.warn')).toHaveCount(0)
  await expect(page.locator('.entry[aria-current=true] .orange')).toHaveCount(0)
  await expect.poll(rendered).toContain('应在  44/V')
  await expect.poll(rendered).toContain('终点近  45/V')
  await page.locator('.layers .grid').click()
  await expect.poll(rendered).not.toContain('应在')
  await page.locator('.layers .labels').click()
  await card.getByText('俯视对比').click()
  await expect(page.locator('.views [aria-pressed=true]')).toContainText('俯视')
  await expect.poll(rendered).toContain('应在  44/V')
  await shot(page,'axis-limit')
  host.send('10')
  await expect(card.locator('.warn')).toContainText('超过 1.25 跨')
  await expect(page.locator('.entry[aria-current=true] .orange')).toHaveCount(1)
  await expect(page.locator('.warnings')).toHaveCount(0)
  await expect(card).toContainText('6.001 m')
  await card.getByText('偏差怎么算').click()
  await expect(card).toContainText('每跨 4.8 m')
  await card.getByText('俯视对比').click()
  await shot(page,'axis-over')
  host.send('12')
  await expect(page.locator('.inspector h2')).toHaveText('轴位测试 12')
  await expect(card).toHaveCount(0)
  await expect.poll(rendered).not.toContain('应在')
})

test('unmeasured vertical stays out of totals and can be located in single and batch views', async ({ page }) => {
  const rendered = () => page.evaluate(() => window.rendered.join(' '))
  let expected
  await page.route('**/scene/*/3',async route => {
    const response = await route.fetch()
    const json = await response.json()
    const g = json.geometry
    const leg = g.Segments[0]
    const previous = { ...leg.End, Z:leg.End.Z-1100 }
    g.UnmeasuredLinks = [{ Id:'A5F', Start:previous, End:leg.End }]
    leg.End = previous
    leg.DistanceMillimetres -= 1100
    g.SegmentLabels[0].Text = leg.DistanceMillimetres + 'mm'
    expected = g.Segments.reduce((sum,s) => sum + s.DistanceMillimetres,0) / 1000
    await route.fulfill({response,json})
  })
  host.send('nine')
  const button = page.locator('.route-breaks button')
  await expect(button).toContainText('#A5F')
  await expect(page.locator('.metrics b').first()).toHaveText(expected + ' m')
  await expect(page.locator('.segment')).toHaveCount(5)
  await expect.poll(rendered).toContain('缺毫米标')
  await page.getByText('俯视',{exact:true}).click()
  await page.locator('.layers .cable').click()
  await expect.poll(rendered).not.toContain('缺毫米标')
  await page.locator('.layers .labels').click()
  await button.click()
  await expect(page.locator('.views [aria-pressed=true]')).toContainText('三维')
  await expect.poll(rendered).toContain('缺毫米标')
  await page.locator('.batch-toggle').click()
  await expect(page.locator('.batch-summary')).toContainText('同轴网 9 / 9')
  await button.click()
  await expect.poll(rendered).toContain('缺毫米标')
  await expect(page.locator('.metrics b').first()).toHaveText(expected + ' m')
  await shot(page,'missing-riser')
  await page.locator('.entry').nth(7).click()
  await expect(button).toHaveCount(0)
  await expect.poll(rendered).not.toContain('缺毫米标')
})

test('nine distinct routes share a surveyed start, keep context when selected, and return to CAD', async ({ page }) => {
  host.send('nine')
  const toggle = page.locator('.batch-toggle'), summary = page.locator('.batch-summary')
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 14')
  await toggle.click()
  await expect(summary).toContainText('同轴网 9 / 9')
  await expect(page.locator('.message')).toHaveCount(0)
  await expect.poll(() => page.evaluate(() => window.rendered.join(' '))).toContain('7190mm')
  await shot(page,'all-nine')
  await page.locator('.entry').nth(7).click()
  await expect.poll(() => page.evaluate(() => window.rendered.join(' '))).toContain('12110mm')
  await expect(summary).toContainText('9 / 9')
  await page.getByText('俯视',{exact:true}).click()
  await shot(page,'all-top')
  await page.locator('.follow').click()
  await expect(summary).toHaveCount(0)
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 14')
})

test('a failed frame can rejoin the batch without reloading the other routes', async ({ page }) => {
  await page.route('**/scene/*/7',route => route.abort('failed'),{times:1})
  host.send('nine')
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 14')
  await page.locator('.batch-toggle').click()
  const summary = page.locator('.batch-summary')
  await expect(summary).toContainText('同轴网 8 / 9')
  await expect(summary).toContainText('未重建 1')
  const failed = page.locator('.entry').filter({hasText:'载入失败'})
  await failed.click()
  await expect(summary).toContainText('同轴网 9 / 9')
  await expect(failed).toHaveCount(0)
  await expect.poll(() => page.evaluate(() => window.rendered.join(' '))).toContain('12110mm')
})

test('batch shares one canvas across filters, isolated routes, highlight, cancel and stale sessions', async ({ page }) => {
  host.send('batch')
  const toggle = page.locator('.batch-toggle'), summary = page.locator('.batch-summary')
  await expect(page.locator('.segment')).toHaveCount(5)
  await page.getByText('同机台',{ exact:true }).click()
  await expect(page.locator('.list .entry')).toHaveCount(2)
  await toggle.click()
  await expect(summary).toContainText('同轴网 460 / 464',{ timeout:35000 })
  await expect(summary).toContainText('未定位 3')
  await expect(summary).toContainText('未重建 1')
  await expect(page.locator('canvas.drawing')).toHaveCount(1)
  await expect(page.locator('.message')).toHaveCount(0)
  await shot(page,'all-routes')
  await page.locator('.entry').nth(1).click()
  await expect(page.locator('.inspector .key')).toHaveText('DEMO-DECK-PP-02')
  await expect(summary).toContainText('460 / 464')
  await summary.getByText('聚焦当前').click()
  await shot(page,'all-focused')
  await summary.getByText('未定位 3').click()
  await expect(summary).toContainText('未定位并排 3')
  await expect(page.locator('.inspector h2')).toHaveText('轴位测试 8')
  await shot(page,'all-loose')
  await summary.getByText('返回轴网 460').click()
  await toggle.click()
  await expect(summary).toHaveCount(0)
  await toggle.click()
  await toggle.click()
  await expect(toggle).toHaveText('全部回路')
  await toggle.click()
  host.send('stale')
  await expect(page.locator('.message')).toContainText('原路线已隐藏')
  await expect(summary).toHaveCount(0)
  host.send('single')
  await expect(page.locator('.segment')).toHaveCount(5)
  await expect(toggle).toHaveCount(0)
})

test('single route tools, three views, fit, labels, layers and compact layout',async ({ page }) => {
  host.send('single')
  await expect(page.locator('.segment')).toHaveCount(5)
  await expect(page.locator('.list .entry')).toHaveCount(1)
  const canvas = page.locator('.drawing')
  const initial = await canvas.screenshot()
  expect(initial.length).toBeGreaterThan(10000)
  for (const label of ['俯视','立面','三维']) {
    await page.getByText(label,{exact:true}).click()
    await expect(page.locator('.views [aria-pressed="true"]').first()).toContainText(label)
    if (label === '俯视') expect(await canvas.screenshot()).not.toEqual(initial)
  }
  for (const toggle of await page.locator('.layers button').all()) {
    await toggle.click()
    await expect(toggle).toHaveAttribute('aria-pressed','false')
    await toggle.click()
    await expect(toggle).toHaveAttribute('aria-pressed','true')
  }
  const segment = page.locator('.segment').nth(2)
  await segment.click()
  await expect(segment).toHaveAttribute('aria-pressed','true')
  await page.getByTitle('放大',{exact:true}).click()
  await page.getByTitle('缩小',{exact:true}).click()
  await page.getByText('全貌',{exact:true}).click()
  await page.getByTitle('恢复三维视角').click()
  await page.getByTitle('收起详情').click()
  await page.getByTitle('收起列表').click()
  await page.setViewportSize({width:980,height:600})
  await page.keyboard.press('f')
  await shot(page,'compact')
  const matchesStage = () => page.locator('.stage').evaluate(stage => {
    const { width, height } = stage.getBoundingClientRect()
    const ratio = Math.min(2,devicePixelRatio)
    return width > 0 && height > 0 && ['.drawing','.overlay'].every(name => {
      const layer = stage.querySelector(name)
      const bounds = layer.getBoundingClientRect()
      return bounds.width === width && bounds.height === height &&
        Math.abs(layer.width - width*ratio) < 2 && Math.abs(layer.height - height*ratio) < 2
    })
  })
  await expect.poll(matchesStage).toBe(true)
  await page.setViewportSize({width:1500,height:910})
  await expect.poll(matchesStage).toBe(true)
  await page.keyboard.press('/')
  await expect(page.locator('.search input')).toBeFocused()
  await page.keyboard.press('Escape')
})

test('one catalog per review, latest selection, independent survey layers, narrow show and return', async ({ page }) => {
  let release
  const ready = new Promise(resolve => { release = resolve })
  let catalogs = 0
  await page.route('**/review/*',async route => {
    catalogs++
    await ready
    await route.continue()
  })
  const updates = page.waitForEvent('websocket',{timeout:8000})
  await page.reload()
  const ws = await updates
  await expect(page.locator('.status')).toHaveText('CAD 已连接')
  await expect(page.locator('.inspector h2')).toBeVisible()
  const sent = page.waitForRequest('**/review/*')
  host.send('batch')
  await sent
  const changed = ws.waitForEvent('framereceived',{predicate:e => JSON.parse(e.payload).selected === 433})
  for (let n=0;n<=433;n++) host.send(String(n))
  await changed
  release()
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 217')
  expect(catalogs).toBe(1)
  await page.getByText('定位环境',{exact:true}).click()
  await page.getByText('查看定位库',{exact:true}).click()
  await expect(page.locator('.inspector h2')).toHaveText('DEMO-DECK-PP-02')
  await expect(page.locator('.message')).toHaveCount(0)
  await expect.poll(async () => (await page.locator('.drawing').screenshot()).length).toBeGreaterThan(18000)
  await page.getByText('回到当前回路').click()
  await expect(page.locator('.inspector h2')).toHaveText('DIW Heater 217')
  await expect(page.getByText('定位环境',{exact:true})).toHaveAttribute('aria-pressed','false')
  await page.setViewportSize({width:680,height:635})
  await page.getByTitle('收起详情').click()
  await page.getByRole('textbox',{name:'搜索'}).fill('LAB001')
  await page.locator('.entry').first().click()
  await expect(page.locator('.explorer')).not.toBeVisible()
  await expect(page.locator('.top .follow')).toHaveText('恢复跟随')
  await shot(page,'narrow')
})

test('read-only auth and clean disconnection', async ({ page, context }) => {
  const link = new URL(host.url)
  const request = context.request
  expect((await request.get(link.origin+'/reference')).status()).toBe(403)
  expect((await request.get(link.origin+'/reference',{headers:{ Origin:'https://example.invalid', Authorization:'Bearer ' + link.hash.slice(1) }})).status()).toBe(403)
  const denied = await page.evaluate(() => new Promise(resolve => {
    const ws = new WebSocket('ws://'+location.host+'/live',['uncad.v1','key.invalid'])
    ws.onopen = () => { ws.close(); resolve(false) }
    ws.onerror = () => resolve(true)
  }))
  expect(denied).toBe(true)
  const another = await context.newPage()
  await another.goto(host.url)
  host.send('single')
  await expect(another.locator('.segment')).toHaveCount(5)
  await expect(page.locator('.segment')).toHaveCount(5)
  await another.close()
  await host.close()
  host = null
  await expect(page.locator('.status')).toHaveText('未连接')
  await expect(page.locator('.entry')).toHaveCount(0)
  await expect(page.locator('.inspector')).not.toContainText('LAB001')
  await expect(page.locator('.message')).toContainText('已断开连接')
})

test('tab limit counts live connections, not lifetime opens or reloads',async ({ page }) => {
  const check = await page.evaluate(async () => {
    const key = sessionStorage.getItem('uncad-route-key')
    function connect() {
      return new Promise((resolve,reject) => {
        const socket = new WebSocket('ws://'+location.host+'/live',['uncad.v1','key.'+key])
        const timer = setTimeout(() => { socket.close(); reject(Error('WebSocket timed out')) },4000)
        socket.onmessage = () => { clearTimeout(timer); resolve(socket) }
        socket.onclose = () => { clearTimeout(timer); resolve(null) }
      })
    }
    const close = socket => new Promise(done => { socket.onclose = done; socket.close() })
    let cycles = 0
    for (let n=0;n<25;n++) {
      const s = await connect()
      if (!s) break
      cycles++
      await close(s)
    }
    // The page itself holds one of the eight seats.
    const tabs = []
    for (let n=0;n<8;n++) {
      const s = await connect()
      if (s) tabs.push(s)
    }
    await Promise.all(tabs.map(close))
    // The server can finish closing a socket after the browser's close event.
    window.reopen = async () => {
      const s = await connect()
      if (s) await close(s)
      return !!s
    }
    return { cycles,active:tabs.length+1 }
  })
  expect(check.cycles).toBe(25)
  expect(check.active).toBe(8)
  await expect.poll(() => page.evaluate(() => window.reopen())).toBe(true)
  host.send('single')
  await expect(page.locator('.segment')).toHaveCount(5)
})
