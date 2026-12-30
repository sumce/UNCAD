import { execFileSync, spawn } from 'node:child_process'
import { copyFileSync, existsSync, mkdirSync, mkdtempSync } from 'node:fs'
import { resolve, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { createInterface } from 'node:readline'
import { once } from 'node:events'

const root = fileURLToPath(new URL('../../../',import.meta.url))
export const work = join(root,'tmp','web3d407')
export const chrome = process.env.UNCAD_BROWSER || [process.env.PROGRAMFILES + '/Google/Chrome/Application/chrome.exe',
  process.env['PROGRAMFILES(X86)'] + '/Microsoft/Edge/Application/msedge.exe'].find(p => existsSync(p))

export async function start() {
  const bundle = process.env.UNCAD_WEB_BUNDLE
  const bin = bundle ? resolve(bundle) : join(root,'src/UNCAD/bin/Debug/net48')
  const assets = join(bundle ? bin : join(root,'src/UNCAD'),'Web','QuickLineOrbit')
  mkdirSync(work,{ recursive:true })
  const tmp = mkdtempSync(join(work,'e2e-'))
  for (const name of ['UNCAD.dll','EmbedIO.dll','Swan.Lite.dll','System.ValueTuple.dll'])
    copyFileSync(join(bin,name),join(tmp,name))
  const exe = join(tmp,'UNCAD.Tests.exe')
  execFileSync(join(process.env.SystemRoot,'Microsoft.NET/Framework64/v4.0.30319/csc.exe'),
    ['/nologo','/codepage:65001','/platform:x64','/out:' + exe,'/r:' + join(tmp,'UNCAD.dll'),
      join(root,'src/RouteWeb/test/BrowserFixture.cs')],{ windowsHide:true, stdio:'inherit' })
  const host = spawn(exe,[assets,join(root,'src/RouteWeb/test/synthetic-survey.tsv')],{ windowsHide:true, stdio:['pipe','pipe','inherit'] })
  const done = once(host,'exit')
  const lines = createInterface({ input: host.stdout })
  const url = await new Promise((ok, fail) => {
    const timer = setTimeout(() => { host.stdin.end(); fail(Error('Listener did not start')) },10000)
    lines.on('line',line => {
      if (line.startsWith('http://127.0.0.1:')) { clearTimeout(timer); ok(line) }
    })
    host.on('exit',code => { clearTimeout(timer); fail(Error('Fixture exited ' + code)) })
  })
  return { url, send: cmd => host.stdin.write(cmd + '\n'), async close() {
    host.stdin.end('stop\n')
    await done
  } }
}
