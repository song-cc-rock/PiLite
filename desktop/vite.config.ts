import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { fileURLToPath } from 'node:url'
export default defineConfig({
  plugins: [react()],
  server: {
    fs: { allow: ['.', fileURLToPath(new URL('../assets', import.meta.url))] },
    watch: { ignored: ['**/src-tauri/**', '**/.tools/**'] },
  },
})
