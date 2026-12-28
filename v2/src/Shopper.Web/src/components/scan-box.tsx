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

export function ScanBox({ ref, matches, find, busy, problem, onAdd, onEdit }: Props) {
  const list = useId()
  const [text, setText] = useState('')
  const [at, setAt] = useState(0)
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined)
  const fresh = text.trim() !== '' && find === text.trim()
  const open = fresh && !isCode(text) && matches.length > 0

  const search = (wanted: string, then?: (found: ProductRow[]) => void) =>
    router.reload({
      only: ['matches', 'find'],
      data: { find: wanted },
      replace: true,
      showProgress: false,
      onSuccess: (page) => then?.((page.props as unknown as { matches: ProductRow[] }).matches),
    })
  const type = (next: string) => {
    setText(next)
    setAt(0)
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
    if (isCode(wanted)) add(wanted)
    else if (fresh) add(matches[at]?.id ?? wanted)
    else {
      // Enter came before the results: look now, and take the first.
      clearTimeout(timer.current)
      search(wanted, (found) => add(found[0]?.id ?? wanted))
    }
  }
  const press = (event: KeyboardEvent) => {
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
    if (event.key === 'Enter') enter()
    else if (event.key === 'Escape') setText('')
    else if (step && open) setAt((at + step + matches.length) % matches.length)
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
        aria-label="Scan a barcode, or type a product name"
        aria-expanded={open}
        aria-controls={list}
        aria-activedescendant={open ? `${list}-${at}` : undefined}
        aria-invalid={problem ? true : undefined}
        aria-describedby={problem ? `${list}-problem` : undefined}
        autoComplete="off"
        spellCheck={false}
        placeholder="Scan, or type a product name"
        value={text}
        onChange={(event) => type(event.target.value)}
        onKeyDown={press}
        className="h-15 w-full bg-transparent pr-12 pl-12 text-lg outline-none placeholder:text-quiet focus-visible:shadow-[inset_0_-2px_var(--brand)] lg:pl-14"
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
            onClick={() => add(product.id)}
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
