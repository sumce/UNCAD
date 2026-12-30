import { defineConfig } from '@playwright/test'
import { chrome } from './test/fixture.mjs'

export default defineConfig({
  testDir:'test', testMatch:'**/*.spec.mjs', retries:0, workers:1, timeout:45000,
  use: { headless:true, viewport:{ width:1536, height:900 }, locale:'zh-CN',
    launchOptions:{ executablePath:chrome, args:['--enable-unsafe-swiftshader'] },
    screenshot:'only-on-failure', trace:'off' },
  reporter:'line'
})
