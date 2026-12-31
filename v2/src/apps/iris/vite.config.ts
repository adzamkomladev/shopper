import { hotFile } from '@inertia-dotnet/client/vite'
import inertia from '@inertiajs/vite'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const origin = 'http://localhost:5191'

export default defineConfig(({ command }) => ({
  base: command === 'build' ? '/build/' : '/',
  publicDir: false,
  plugins: [react(), tailwindcss(), inertia(), hotFile()],
  server: { port: 5191, strictPort: true, origin },
  build: {
    outDir: 'wwwroot/build',
    emptyOutDir: true,
    manifest: true,
    rolldownOptions: { input: 'ClientApp/app.tsx' },
  },
}))
