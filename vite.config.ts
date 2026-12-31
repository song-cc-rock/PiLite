import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
export default defineConfig({
  plugins: [react()],
  // Do not empty dist/: it also contains local candidate installers.
  build: { outDir: 'dist/web' },
  server: {
    fs: { deny: ['.env', '.env.*', '*.{crt,pem}', '**/.git/**', '**/.tools/**', '**/client/{src,target}/**', '**/dist/**'] },
    watch: { ignored: ['**/client/**', '**/agent/node_modules/**', '**/.tools/**', '**/dist/**'] },
  },
})
