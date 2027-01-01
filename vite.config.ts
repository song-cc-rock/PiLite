import { spawnSync } from 'node:child_process'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

const commit = spawnSync('git', ['--git-dir=.git', 'rev-parse', '--verify', 'HEAD'], {
  cwd: import.meta.dirname,
  encoding: 'utf8',
  windowsHide: true,
}).stdout?.trim() || ''

export default defineConfig({
  plugins: [react()],
  define: { 'import.meta.env.VITE_BUILD_COMMIT': JSON.stringify(commit) },
  // Do not empty dist/: it also contains local candidate installers.
  build: { outDir: 'dist/web', reportCompressedSize: !process.env.CI },
  server: {
    fs: { deny: ['.env', '.env.*', '*.{crt,pem}', '**/.git/**', '**/.tools/**', '**/client/{src,target}/**', '**/dist/**'] },
    watch: { ignored: ['**/client/**', '**/agent/node_modules/**', '**/.tools/**', '**/dist/**'] },
  },
})
