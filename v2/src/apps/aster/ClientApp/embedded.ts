import './globals'
import { createInertiaApp } from '@inertiajs/react'
import type { ComponentType } from 'react'
import { renderToString } from 'react-dom/server'

const pages = import.meta.glob<{ default: ComponentType }>('./pages/**/*.tsx', { eager: true })
const renderer = createInertiaApp({ serverHead: true, resolve: (name) => pages[`./pages/${name}.tsx`] })

// Inertia.Net calls this entry point for each initial document request.
Object.assign(globalThis, {
  async renderInertiaPage(json: string) {
    const render = await renderer
    if (!render) throw new Error('Inertia did not initialise the server renderer')
    return render(JSON.parse(json), renderToString)
  },
})
