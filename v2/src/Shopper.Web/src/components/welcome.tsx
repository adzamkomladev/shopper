import { Head } from '@inertiajs/react'
import type { ReactNode } from 'react'

export function Welcome({ title, children }: { title: string; children: ReactNode }) {
  return (
    <main className="grid min-h-dvh place-items-center bg-sunk p-4 sm:p-8">
      <Head title={title} />
      <div className="grid w-full max-w-lg gap-5 rounded-xl border border-line bg-surface p-5 sm:p-8">
        <div className="flex items-center gap-2 font-semibold">
          <img alt="" src="/icon.svg" className="size-8 rounded-lg" /> Shopper
        </div>
        <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
        {children}
      </div>
    </main>
  )
}
