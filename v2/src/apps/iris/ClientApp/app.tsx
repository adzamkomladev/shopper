import './app.css'
import { setupInertiaProps } from '@inertia-dotnet/client/props'
import { createInertiaApp } from '@inertiajs/react'
import { signalr } from '@inertia-dotnet/client/signalr'

// @inertiajs/vite finds the pages in ClientApp/pages. Live props arrive over the same-origin SignalR endpoint.
setupInertiaProps()
void createInertiaApp({
  serverHead: true,
  live: signalr(),
  progress: { color: 'var(--brand)', delay: 200 },
})
