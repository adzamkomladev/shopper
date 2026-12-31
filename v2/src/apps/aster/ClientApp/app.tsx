import './app.css'
import { createInertiaApp } from '@inertiajs/react'

void createInertiaApp({
  serverHead: true,
  progress: { color: 'var(--brand)', delay: 200 },
})
