import fs from 'node:fs'
import path from 'node:path'
import inertia from '@inertiajs/vite'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig, type Plugin } from 'vite'

const origin = 'http://localhost:5190'
const wwwroot = path.resolve(import.meta.dirname, 'wwwroot')

/** Tells the API where the dev server is: Inertia.Net reads the address from wwwroot/hot. */
function hotFile(): Plugin {
  const file = path.join(wwwroot, 'hot')
  const remove = () => fs.rmSync(file, { force: true })
  return {
    name: 'hot-file',
    apply: 'serve',
    configureServer(server) {
      server.httpServer?.once('listening', () => {
        fs.mkdirSync(wwwroot, { recursive: true })
        fs.writeFileSync(file, server.resolvedUrls?.local[0] ?? origin)
      })
      server.httpServer?.once('close', remove)
      for (const signal of ['SIGINT', 'SIGTERM'] as const) process.once(signal, () => (remove(), process.exit()))
      process.once('exit', remove)
    },
  }
}

export default defineConfig(({ command, isSsrBuild }) => ({
  base: command === 'build' ? '/build/' : '/',
  publicDir: false,
  ssr: command === 'build' ? { noExternal: true } : {},
  plugins: [
    react(),
    tailwindcss(),
    inertia({ ssr: { entry: 'ClientApp/ssr.ts', host: '127.0.0.1', port: 13714, sourcemap: false } }),
    hotFile(),
  ],
  server: { port: 5190, strictPort: true, origin },
  build: isSsrBuild
    ? { outDir: 'ssr', emptyOutDir: true }
    : {
        outDir: path.join(wwwroot, 'build'),
        emptyOutDir: true,
        manifest: true,
        rolldownOptions: { input: 'ClientApp/app.tsx' },
      },
}))
