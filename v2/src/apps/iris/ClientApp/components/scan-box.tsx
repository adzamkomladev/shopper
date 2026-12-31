import { router } from '@inertiajs/react'
import { LoaderCircle, ScanBarcode } from 'lucide-react'
import { useId, useRef, useState, type KeyboardEvent, type Ref } from 'react'
import type { ProductRow } from '../../types/inertia'
import { PriceTag } from './price-tag'

type Props = {
  ref: Ref<HTMLInputElement>
  matches: ProductRow[]
  find: string
  busy: boolean
  problem: string
  onAdd: (code: string) => void
  onEdit: () => void
}

/** A barcode, SKU or scale label goes straight in on Enter. Anything else searches by name. */
const isCode = (text: string) => /^\d{4,}$/.test(text)

/** One word with a digit may be a label nobody registered, so Enter takes a suggestion only once one is chosen. */
const looksScanned = (text: string) => /^\S*\d\S*$/.test(text.trim())

// A barcode can mean a whole pack. Sending only its product id would sell a single unit.
const selection = (item: ProductRow | undefined, text: string) => (item && item.barcode !== text ? item.id : text)

export function ScanBox({ ref, matches, find, busy, problem, onAdd, onEdit }: Props) {
  const list = useId()
  const [text, setText] = useState('')
  const [at, setAt] = useState(0)
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined)
  const fresh = text.trim() !== '' && find === text.trim()
  const open = fresh && !isCode(text) && matches.length > 0

  const search = (wanted: string) =>
    router.reload({
      only: ['matches', 'find'],
      data: { find: wanted },
      replace: true,
      showProgress: false,
    })
  const type = (next: string) => {
    setText(next)
    setAt(looksScanned(next) ? -1 : 0)
    onEdit()
    clearTimeout(timer.current)
    if (next.trim() && !isCode(next)) timer.current = setTimeout(() => search(next.trim()), 160)
  }
  const add = (code: string) => {
    clearTimeout(timer.current)
    setText('')
    onAdd(code)
  }
  const enter = () => {
    const wanted = text.trim()
    if (!wanted) return
    // Clear the field and queue the whole scan before another label reaches the input.
    // If the suggestions have not arrived, the box resolves the text with the basket edit.
    add(open && at >= 0 ? selection(matches[at], wanted) : wanted)
  }
  const press = (event: KeyboardEvent) => {
    if (event.ctrlKey || event.metaKey) return
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
    if (event.key === 'Enter') enter()
    else if (event.key === 'Escape') setText('')
    else if (step && open)
      setAt(at < 0 && step < 0 ? matches.length - 1 : (at + step + matches.length) % matches.length)
    else return
    event.preventDefault()
  }

  return (
    <div className="relative border-b border-line bg-surface">
      <ScanBarcode size={20} aria-hidden className="absolute top-5 left-4 text-quiet lg:left-6" />
      <input
        ref={ref}
        autoFocus
        role="combobox"
        aria-label="Scan, or type a product name"
        aria-expanded={open}
        aria-controls={list}
        aria-activedescendant={open && at >= 0 ? `${list}-${at}` : undefined}
        aria-invalid={problem ? true : undefined}
        aria-describedby={problem ? `${list}-problem` : undefined}
        autoComplete="off"
        spellCheck={false}
        placeholder="Scan, or type a product name"
        value={text}
        onChange={(event) => type(event.target.value)}
        onKeyDown={press}
        className="h-15 w-full truncate bg-transparent pr-12 pl-12 text-lg outline-none placeholder:text-quiet focus-visible:shadow-[inset_0_-2px_var(--brand)] lg:pl-14"
      />
      {busy && (
        <LoaderCircle size={18} aria-label="Adding" className="absolute top-5.5 right-4 animate-spin text-quiet" />
      )}
      {problem && (
        <p id={`${list}-problem`} role="alert" className="px-4 pt-2 pb-3 text-danger lg:pl-14">
          {problem}
        </p>
      )}
      <ul
        id={list}
        role="listbox"
        aria-label="Products found"
        hidden={!open}
        className="absolute inset-x-2 top-full z-10 mt-1 overflow-hidden rounded-xl border border-line bg-surface shadow-xl"
      >
        {matches.map((product, index) => (
          <li
            key={product.id}
            id={`${list}-${index}`}
            role="option"
            aria-selected={index === at}
            onPointerMove={() => setAt(index)}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => add(selection(product, text.trim()))}
            className="flex min-h-14 cursor-pointer items-center gap-4 px-4 py-2 aria-selected:bg-tint"
          >
            <span className="min-w-0 flex-1 truncate font-medium">{product.name}</span>
            <PriceTag product={product} />
          </li>
        ))}
      </ul>
    </div>
  )
}
