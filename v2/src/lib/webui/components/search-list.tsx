import { Search } from 'lucide-react'
import { useRef, type KeyboardEvent, type ReactNode, type Ref } from 'react'

type Props = {
  label: string
  /** What the box asks for; also its accessible name. */
  find: string
  search: string
  autoFocus: boolean
  onFind: (text: string) => void
  box: Ref<HTMLInputElement>
  /** Buttons at the end of the search bar. */
  actions?: ReactNode
  children: ReactNode
}

/** A search box over a list. Mark each row `data-row`: up and down then move between the box and the rows. */
export function SearchList({ label, find, search, autoFocus, onFind, box, actions, children }: Props) {
  const typing = useRef<ReturnType<typeof setTimeout>>(undefined)
  return (
    <section aria-label={label} className="flex min-h-0 flex-col" onKeyDown={moveFocus}>
      <div className="flex items-center gap-2 border-b border-line bg-surface pr-2 lg:pr-4">
        <div className="relative min-w-0 flex-1">
          <Search size={18} aria-hidden className="absolute top-1/2 left-4 -translate-y-1/2 text-quiet lg:left-6" />
          <input
            ref={box}
            type="search"
            data-row
            autoFocus={autoFocus}
            defaultValue={search}
            onChange={(event) => {
              const text = event.target.value
              clearTimeout(typing.current)
              typing.current = setTimeout(() => onFind(text), 180)
            }}
            aria-label={find}
            placeholder={find}
            className="h-14 w-full bg-transparent pr-4 pl-11 text-base outline-none placeholder:text-quiet focus-visible:shadow-[inset_0_-2px_var(--brand)] lg:pl-13"
          />
        </div>
        {actions}
      </div>
      <div className="@container min-h-0 flex-1 overflow-y-auto">{children}</div>
    </section>
  )
}

function moveFocus(event: KeyboardEvent<HTMLElement>) {
  const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
  if (!step) return
  const stops = [...event.currentTarget.querySelectorAll<HTMLElement>('[data-row]')]
  const next = stops[stops.indexOf(document.activeElement as HTMLElement) + step]
  if (!next) return
  event.preventDefault()
  next.focus()
}

export function Nothing({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="grid h-full content-center justify-items-center gap-1 p-6 text-center">
      <p className="font-medium">{title}</p>
      <p className="max-w-[40ch] text-quiet">{children}</p>
    </div>
  )
}
