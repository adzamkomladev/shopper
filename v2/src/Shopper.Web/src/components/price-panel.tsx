import { useForm } from '@inertiajs/react'
import { X } from 'lucide-react'
import { useState, type FormEvent, type ReactNode } from 'react'
import { amount, localInput, parse, when } from '../lib/format'
import { routes } from '../../types/routes'
import type { PriceChange, ProductRow } from '../../types/inertia'
import { Button, Choice, Field } from './controls'
import { Total } from './total'

const REASONS = ['New delivery cost', 'Supplier change', 'Promotion', 'Correction']
const TIMES = [
  { value: 'now', label: 'Now' },
  { value: 'later', label: 'Later' },
] as const

type Props = { product: ProductRow; history: PriceChange[]; mayPrice: boolean; onClose: () => void }

/** Beside the list on a wide screen, over it on a small one. */
export function PricePanel({ product, history, mayPrice, onClose }: Props) {
  return (
    <aside
      aria-label={product.name}
      className="flex min-h-0 flex-col overflow-y-auto border-l border-line bg-surface max-lg:fixed max-lg:inset-0 max-lg:z-10"
    >
      <header className="flex items-start gap-3 p-4 pb-0 lg:p-6 lg:pb-0">
        <div className="min-w-0 flex-1">
          <h1 className="text-lg leading-snug font-semibold text-balance">{product.name}</h1>
          <p className="num text-sm text-quiet">
            {product.sku} · {product.taxClass === 'standard' ? 'VAT applies' : `VAT ${product.taxClass}`}
          </p>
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
      <p className="px-4 pt-3 text-4xl font-semibold tracking-tight lg:px-6">
        {product.price === null ? 'No price' : <Total value={product.price} className="" />}
        {product.unit !== 'each' && <span className="text-lg font-normal text-quiet"> per {product.unit}</span>}
      </p>
      {mayPrice ? (
        <Editor product={product} />
      ) : (
        <p className="p-4 text-quiet lg:p-6">Only a manager can change this price.</p>
      )}
      <History changes={history} />
    </aside>
  )
}

function Editor({ product }: { product: ProductRow }) {
  const [start, setStart] = useState<'now' | 'later'>('now')
  const [earliest] = useState(() => localInput(new Date()))
  const [saved, setSaved] = useState('')
  const form = useForm({ amount: '', reason: '', startsAt: '' })
  const problems = form.errors as Record<string, string>
  const onAmount = problems['code'] === 'PRICE_INVALID' && !/why|reason/i.test(problems['form'] ?? '')
  const later = start === 'later'
  const typed = parse(form.data.amount)
  const next = typed !== null && typed <= HIGHEST ? typed : null

  const save = (event: FormEvent) => {
    event.preventDefault()
    form.transform((data) => ({ ...data, startsAt: later && data.startsAt ? `${data.startsAt}:00Z` : null }))
    setSaved('')
    form.post(routes.products.price.url(product.id), {
      preserveScroll: true,
      onSuccess: () => {
        form.reset()
        setSaved(later ? 'Scheduled. Every till switches to it on time.' : 'Saved. Connected tills have it now.')
      },
    })
  }
  return (
    <form onSubmit={save} className="grid gap-5 border-b border-line p-4 lg:p-6">
      <Field
        big
        autoFocus
        id="amount"
        label="New price, GH₵"
        inputMode="decimal"
        autoComplete="off"
        required
        placeholder={product.price === null ? '0.00' : amount(product.price)}
        problem={onAmount ? problems['form'] : undefined}
        needs="Type a price, for example 12.50."
        note={
          typed !== null && !next ? (
            <Unlikely>That is not a price. Was it a barcode?</Unlikely>
          ) : (
            difference(product.price, next)
          )
        }
        value={form.data.amount}
        onChange={(event) => form.setData('amount', event.target.value)}
      />
      <div>
        <Field
          id="reason"
          label="Reason"
          autoComplete="off"
          required
          maxLength={500}
          needs="Say why, in a few words."
          placeholder="Shown in the price history"
          problem={onAmount ? undefined : problems['form']}
          value={form.data.reason}
          onChange={(event) => form.setData('reason', event.target.value)}
        />
        <div className="mt-2 flex flex-wrap gap-2">
          {REASONS.map((reason) => (
            <button
              key={reason}
              type="button"
              aria-pressed={form.data.reason === reason}
              onClick={() => form.setData('reason', reason)}
              className="min-h-9 rounded-full border border-line px-3 text-sm hover:bg-sunk aria-pressed:border-brand aria-pressed:bg-tint"
            >
              {reason}
            </button>
          ))}
        </div>
      </div>
      <div className="grid gap-3">
        <Choice label="When it starts" value={start} options={TIMES} onChange={setStart} />
        {later && (
          <Field
            id="startsAt"
            label="Starts (Ghana time)"
            type="datetime-local"
            required
            min={earliest}
            needs="Choose a day and time from now on."
            note="Every till switches at this moment, even with no connection."
            value={form.data.startsAt}
            onChange={(event) => form.setData('startsAt', event.target.value)}
          />
        )}
      </div>
      <div>
        <Button type="submit" look="primary" busy={form.processing} className="h-12 w-full">
          {form.processing ? 'Saving…' : `${later ? 'Schedule' : 'Change to'} ${next ? amount(next) : 'the new price'}`}
        </Button>
        <p role="status" className="mt-2 text-center text-sm text-good empty:hidden">
          {saved}
        </p>
      </div>
    </form>
  )
}

/** The server refuses more than a million cedis. */
const HIGHEST = 10_000_000_000

/** Catches the slipped digit: 68.90 typed as 689 reads "10 times higher" before anyone saves it. */
function difference(from: number | null, to: number | null) {
  if (!from || !to || from === to) return undefined
  const ratio = to / from
  if (ratio >= 3) return <Unlikely>About {Math.round(ratio)} times today’s price. Check the amount.</Unlikely>
  if (ratio <= 1 / 3) return <Unlikely>Less than a third of today’s price. Check the amount.</Unlikely>
  return `${amount(Math.abs(to - from))} ${to > from ? 'more' : 'less'} (${Math.abs((ratio - 1) * 100).toFixed(1)}%)`
}

const Unlikely = ({ children }: { children: ReactNode }) => (
  <strong className="font-medium text-warn">{children}</strong>
)

function History({ changes }: { changes: PriceChange[] }) {
  return (
    <section aria-label="Price history" className="p-4 lg:p-6">
      <h2 className="mb-2 font-semibold">Price history</h2>
      <ol className="divide-y divide-line">
        {changes.map((change) => (
          <li key={change.from + String(change.amount)} className="flex gap-4 py-2.5">
            <div className="min-w-0 flex-1">
              <p className="truncate">{change.reason ?? 'Set with the catalogue'}</p>
              <p className="text-sm text-quiet first-letter:uppercase">
                {when(change.from)}
                {change.by && `, ${change.by}`}
              </p>
            </div>
            <span className="num font-medium">{amount(change.amount)}</span>
          </li>
        ))}
      </ol>
    </section>
  )
}
