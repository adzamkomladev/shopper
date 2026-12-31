import { X } from 'lucide-react'
import type { ReactNode } from 'react'
import { useWide } from '../lib/layout'

type Props = { title: string; under?: ReactNode; onClose: () => void; children: ReactNode }

/** What is open from a list: beside it on a wide screen, over it on a small one. */
export function SidePanel({ title, under, onClose, children }: Props) {
  const content = (
    <>
      <header className="flex items-start gap-3 p-4 pb-0 lg:p-6 lg:pb-0">
        <div className="min-w-0 flex-1">
          <h1 className="text-lg leading-snug font-semibold text-balance">{title}</h1>
          <p className="num text-sm text-quiet">{under}</p>
        </div>
        <button
          type="button"
          aria-label="Close"
          onClick={onClose}
          className="-mt-2 -mr-2 grid size-11 shrink-0 place-items-center rounded-lg text-quiet hover:bg-sunk"
        >
          <X size={20} aria-hidden />
        </button>
      </header>
      {children}
    </>
  )
  if (useWide())
    return (
      <aside aria-label={title} className="flex min-h-0 flex-col overflow-y-auto border-l border-line bg-surface">
        {content}
      </aside>
    )
  return (
    <dialog
      aria-label={title}
      ref={open}
      onCancel={(event) => {
        event.preventDefault()
        onClose()
      }}
      className="m-0 h-dvh max-h-none w-full max-w-none overflow-y-auto bg-surface text-ink"
    >
      {content}
    </dialog>
  )
}

function open(panel: HTMLDialogElement) {
  panel.showModal()
  return () => panel.close()
}
