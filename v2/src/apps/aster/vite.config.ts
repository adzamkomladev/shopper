import { fileURLToPath } from 'node:url'
import { hotFile } from '@inertia-dotnet/client/vite'
import inertia from '@inertiajs/vite'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const origin = 'http://localhost:5190'

export default defineConfig(({ command, mode }) => {
  if (command === 'build' && mode === 'embedded') {
    // React's string renderer runs without Node streams or a browser DOM.
    const reactDom = import.meta.resolve('react-dom/package.json')
    return {
      publicDir: false,
      plugins: [react()],
      resolve: {
        alias: {
          'react-dom/server': fileURLToPath(new URL('./cjs/react-dom-server-legacy.browser.production.js', reactDom)),
        },
      },
      define: { 'process.env.NODE_ENV': JSON.stringify('production') },
      build: {
        lib: { entry: 'ClientApp/embedded.ts', formats: ['iife'], name: 'InertiaSsr', fileName: () => 'embedded.js' },
        outDir: 'ssr',
        emptyOutDir: true,
      },
    }
  }

  return {
    base: command === 'build' ? '/build/' : '/',
    publicDir: false,
    plugins: [react(), tailwindcss(), inertia({ ssr: { entry: 'ClientApp/ssr.ts' } }), hotFile()],
    server: { port: 5190, strictPort: true, origin },
    build: {
      outDir: 'wwwroot/build',
      emptyOutDir: true,
      manifest: true,
      rolldownOptions: { input: 'ClientApp/app.tsx' },
    },
  }
})
