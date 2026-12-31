import './app.css'
import { createInertiaApp } from '@inertiajs/react'
import { signalr } from './lib/inertia-signalr'

// @inertiajs/vite finds the pages in ClientApp/pages. Live props arrive over the same-origin SignalR endpoint.
void createInertiaApp({
  serverHead: true,
  live: signalr(),
  progress: { color: 'var(--brand)', delay: 200 },
})
