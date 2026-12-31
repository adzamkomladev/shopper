import './app.css'
import { createInertiaApp } from '@inertiajs/react'
import { signalr } from './lib/inertia-signalr'

// @inertiajs/vite finds the pages in src/pages. Live props arrive over the SignalR hub of the same process.
void createInertiaApp({
  serverHead: true,
  live: signalr(),
  progress: { color: 'var(--brand)', delay: 200 },
})
