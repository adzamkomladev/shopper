import { useRef, useState, type FormEvent, type Ref } from 'react'
import { Button } from './controls'

const HINTS = [
  ['F2', 'scan'],
  ['↑ ↓', 'choose line'],
  ['F4', 'quantity'],
  ['Del', 'remove'],
  ['F5', 'payment'],
] as const

type Props = {
  /** The hold button: F6 presses it, and F6 again in the name box holds without one. */
  hold: Ref<HTMLButtonElement>
  onHold: (name: string) => void
  onClear: () => void
}

export function BasketFooter({ hold, onHold, onClear }: Props) {
  const [naming, setNaming] = useState(false)
  const name = useRef<HTMLInputElement>(null)
  const save = (event: FormEvent) => {
    event.preventDefault()
    setNaming(false)
    onHold(name.current?.value ?? '')
  }
  return (
    <footer className="flex min-h-15 items-center justify-between gap-4 border-t border-line px-4 py-2 lg:px-6">
      {naming ? (
        <form
          onSubmit={save}
          onKeyDown={(event) => {
            if (event.key === 'F6') event.currentTarget.requestSubmit()
            else if (event.key === 'Escape') setNaming(false)
            else return
            event.preventDefault()
          }}
          className="flex w-full items-center gap-2"
        >
          <input
            ref={name}
            autoFocus
            autoComplete="off"
            maxLength={60}
            aria-label="A name to find this sale by, if you like"
            placeholder="A name to find it by, if you like"
            className="h-11 min-w-0 flex-1 rounded-lg border border-field bg-surface px-3 placeholder:text-quiet"
          />
          <Button type="submit" look="primary" keys="F6">
            Hold
          </Button>
          <Button look="quiet" onClick={() => setNaming(false)}>
            Cancel
          </Button>
        </form>
      ) : (
        <>
          <p className="hidden gap-4 text-sm whitespace-nowrap text-quiet xl:flex">
            {HINTS.map(([key, does]) => (
              <span key={key}>
                <kbd className="font-sans font-medium text-ink">{key}</kbd> {does}
              </span>
            ))}
          </p>
          <div className="ml-auto flex gap-1">
            <ClearBasket onClear={onClear} />
            <Button ref={hold} keys="F6" onClick={() => setNaming(true)}>
              Hold
            </Button>
          </div>
        </>
      )}
    </footer>
  )
}

/** Asks once in place: a second press on the same button empties the basket. */
function ClearBasket({ onClear }: { onClear: () => void }) {
  const [asked, setAsked] = useState(false)
  return (
    <Button
      look={asked ? 'danger' : 'quiet'}
      onBlur={() => setAsked(false)}
      onClick={() => {
        if (asked) onClear()
        setAsked(!asked)
      }}
    >
      {asked ? 'Press again to empty it' : 'Empty basket'}
    </Button>
  )
}
