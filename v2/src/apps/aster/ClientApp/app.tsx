import './app.css'
import { setupInertiaProps } from '@inertia-dotnet/client/props'
import { createInertiaApp } from '@inertiajs/react'

setupInertiaProps()
void createInertiaApp({
  serverHead: true,
  progress: { color: 'var(--brand)', delay: 200 },
})
