import { test, expect } from '@playwright/test'
import { createServer } from 'node:net'
import { randomUUID } from 'node:crypto'
import { once } from 'node:events'
import { spawn } from 'node:child_process'
import { createInterface } from 'node:readline'
import { fileURLToPath } from 'node:url'
import { join, resolve } from 'node:path'
import { mkdirSync } from 'node:fs'

// Opt in with the directory of a verified, extracted bundle after building the Release fixture.
const bundle = process.env.UNCAD_CAD_BROWSER_BUNDLE
if (bundle) test('AutoCAD 2022 inspection reaches the real browser through one loopback listener',async ({ page }) => {
  test.setTimeout(65000)
  const runner = fileURLToPath(new URL('../../../tests/UNCAD.CadIntegration/run.ps1', import.meta.url))
  const id = randomUUID().replaceAll('-','')
  const server = createServer()
  const connected = once(server,'connection')
  server.listen('\\\\.\\pipe\\uncad-test-' + id)
  await once(server,'listening')
  let pipe
  const child = spawn('pwsh.exe',['-NoProfile','-File',runner,'-PackageBundle',resolve(bundle),
    '-Command','UNCAD_ROUTE_PREVIEW_SELFTEST'], {
    env:{ ...process.env, UNCAD_WEB_CAD_PIPE:id }, windowsHide:true, stdio:['ignore','pipe','pipe']
  })
  let report = ''
  child.stdout.on('data',data => { report += data })
  child.stderr.on('data',data => { report += data })
  const exit = once(child,'exit')
  try {
    const ended = exit.then(() => { throw Error('CAD exited before connection: ' + report.slice(-700)) })
    const [socket] = await Promise.race([connected,ended])
    pipe = socket
    const [url] = await once(createInterface({input:pipe}),'line')
    const activity = []
    page.on('request',request => activity.push(new URL(request.url()).origin))
    const ws = page.waitForEvent('websocket')
    await page.goto(url).catch(() => { throw Error('Unable to open CAD loopback page') })
    expect((await ws).url()).toBe(new URL(url).origin.replace('http:','ws:') + '/live')
    await expect(page.locator('.status')).toHaveText('CAD 已连接')
    await expect(page.locator('.inspector h2')).toHaveText('TEST')
    await expect(page.locator('.segment')).toHaveCount(3)
    await expect(page.locator('.metrics')).toContainText('13.8 m')
    await expect(page.locator('.metrics')).toContainText('2.5 m')
    await expect(page.locator('.run')).toContainText('2.5 m')
    await expect(page.locator('.message')).toHaveCount(0)
    await expect(page.locator('.warnings')).not.toContainText('离上游块最近')
    await page.getByText('端点判定依据').click()
    await expect(page.locator('.diagnosis').filter({ hasText: '端点判定依据' })).toContainText('离上游块最近')
    await page.getByText('端点判定依据').click()
    await page.locator('.warnings summary').click()
    await expect(page.locator('.warnings')).toContainText('跨层高度不符')
    await page.locator('.warnings summary').click()
    await expect(page.locator('canvas.drawing')).toBeVisible()
    expect((await page.locator('.drawing').screenshot()).length).toBeGreaterThan(18000)
    expect(new Set(activity)).toEqual(new Set([new URL(url).origin]))
    if (process.env.UNCAD_WEB_SHOTS) {
      mkdirSync(process.env.UNCAD_WEB_SHOTS,{ recursive:true })
      await page.screenshot({path:join(process.env.UNCAD_WEB_SHOTS,'cad-route.png')})
    }
    pipe.write('rendered\n')
    await expect(page.locator('.message')).toContainText('原路线已隐藏')
    await expect(page.locator('.segment')).toHaveCount(0)
    pipe.write('retired\n')
    expect((await exit)[0],report.slice(-700)).toBe(0)
    expect(report).toContain('integration: PASS')
  } finally {
    pipe?.destroy()
    server.close()
    await exit
  }
})
