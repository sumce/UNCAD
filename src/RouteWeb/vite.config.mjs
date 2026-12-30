import { readFileSync } from 'node:fs'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// Use UNCAD's audited, local three.js distribution. Never clear the vendor directory.
const paths = {
  three: './vendor/three/three.module.min.js',
  'three/addons/controls/OrbitControls.js': './vendor/three/OrbitControls.js'
}
// The bundle carries a compact, machine-readable inventory of rendered packages.
// Keep third-party notices together and do not include the build toolchain.
function notice(entry) {
  const names = new Set(['vue'])
  for (const [path, module] of Object.entries(entry.modules)) {
    const id = path.replaceAll('\\','/').split('/node_modules/').at(-1)
    if (id === path.replaceAll('\\','/') || !module.renderedLength) continue
    names.add(id.split('/').slice(0,id.startsWith('@') ? 2 : 1).join('/'))
  }
  const packages = [], texts = new Set()
  for (const name of [...names].sort()) {
    const base = 'node_modules/' + name + '/'
    const {version,license} = JSON.parse(readFileSync(base + 'package.json','utf8'))
    packages.push({ name,version,license })
    texts.add(readFileSync(base + 'LICENSE','utf8').replaceAll('\r\n','\n').trim())
  }
  const body = ['UNCAD_WEB_COMPONENTS ' + JSON.stringify(packages),...texts].join('\n\n')
  return '/*!\n' + body.replaceAll('*/', '* /').replace(/[ \t]+$/gm,'') + '\n*/\n'
}
export default defineConfig({
  plugins: [vue(), {
    name: 'uncad-runtime-licenses',
    enforce: 'post',
    generateBundle(_, bundle) {
      const entry = bundle['app.js']
      entry.code = notice(entry) + entry.code
    }
  }],
  base: './',
  build: {
    target: 'es2022',
    modulePreload: false,
    outDir: '../UNCAD/Web/QuickLineOrbit',
    emptyOutDir: false,
    cssCodeSplit: false,
    rollupOptions: {
      external: Object.keys(paths),
      output: {
        paths,
        entryFileNames: 'app.js',
        assetFileNames: 'styles.css'
      }
    }
  }
})
