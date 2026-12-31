import { Head, Link } from '@inertiajs/react'
import { ScanBarcode } from 'lucide-react'
import { useRef, useState, type FormEvent } from 'react'
import { RefundForm } from '../components/refund-form'
import { ReturnedLines } from '../components/returned-lines'
import { Nothing } from '@shopper/v2-webui/components/search-list'
import { Shell } from '../components/shell'
import { when } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { show } from '../lib/visit'
import type { RefundableSale, RefundsPage } from '../../types/inertia'

/** How much of each sold line is coming back, in thousandths. */
export type Taking = Record<string, number>

/** As the server reads it, from the address and from the form. */
export const asked = (taking: Taking) =>
  Object.entries(taking)
    .filter(([, quantity]) => quantity > 0)
    .map(([line, quantity]) => `${line}:${quantity}`)
    .join(',')

export default function Refunds({ register, receipt, sale, quote, managers }: RefundsPage) {
  const box = useRef<HTMLInputElement>(null)
  const find = (event: FormEvent) => {
    event.preventDefault()
    const typed = box.current?.value.trim()
    if (typed) show('/refunds', { receipt: typed }, [])
  }
  return (
    <Shell ref={shortcuts({ F2: () => box.current?.select() }, () => box.current?.focus())}>
      <Head title="Returns" />
      {register ? (
        <div className="flex h-full flex-col">
          <form onSubmit={find} className="relative border-b border-line bg-surface">
            <ScanBarcode size={20} aria-hidden className="absolute top-5 left-4 text-quiet lg:left-6" />
            <input
              ref={box}
              key={receipt}
              autoFocus={!sale}
              defaultValue={receipt}
              autoComplete="off"
              autoCapitalize="characters"
              spellCheck={false}
              aria-label="Receipt number"
              placeholder="Receipt number, for example BR01-T01-000123"
              className="num h-15 w-full bg-transparent pr-4 pl-12 text-lg uppercase outline-none placeholder:normal-case placeholder:text-quiet focus-visible:shadow-[inset_0_-2px_var(--brand)] lg:pl-14"
            />
          </form>
          {sale ? (
            <Return key={sale.id} {...{ sale, quote, managers }} />
          ) : receipt ? (
            <Nothing title={`No sale has the number ${receipt}`}>
              Check it against the receipt. A sale made while a till was offline appears once that till connects.
            </Nothing>
          ) : (
            <Nothing title="Find the sale first">
              Type the number from the customer’s receipt. Every register’s sales are here.
            </Nothing>
          )}
        </div>
      ) : (
        <Nothing title="This browser is not a register yet">
          Goods come back at a register.{' '}
          <Link href="/checkout" className="font-medium text-brand underline underline-offset-4">
            Set this browser up as one
          </Link>
        </Nothing>
      )}
    </Shell>
  )
}

type ReturnProps = Pick<RefundsPage, 'quote' | 'managers'> & { sale: RefundableSale }

function Return({ sale, quote, managers }: ReturnProps) {
  const [taking, setTaking] = useState<Taking>({})
  const [method, setMethod] = useState(sale.paidBy.includes('momo') ? 'momo' : 'cash')
  const [error, setError] = useState('')
  const [status, setStatus] = useState<'ready' | 'pending' | 'failed'>('ready')
  const price = (next: Taking, by: string) => {
    setStatus('pending')
    show(
      '/refunds',
      { receipt: sale.receipt, take: asked(next), method: by },
      ['quote'],
      () => setStatus('ready'),
      () => {
        setStatus('failed')
        return false
      },
    )
  }
  const take = (next: Taking) => {
    setError('')
    setTaking(next)
    price(next, method)
  }
  const back = sale.lines.some((line) => line.left > 0 && !line.finalSale)
  return (
    <div className="grid min-h-0 flex-1 max-lg:overflow-y-auto lg:grid-cols-[minmax(0,1fr)_25rem]">
      <section aria-label="What was sold" className="flex flex-col lg:min-h-0 lg:overflow-y-auto">
        <header className="flex flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-4 lg:px-6">
          <div>
            <h1 className="num text-lg font-semibold">{sale.receipt}</h1>
            <p className="text-quiet">
              Sold {when(sale.at)}
              {sale.customer && ` to ${sale.customer}`}
            </p>
          </div>
        </header>
        <ReturnedLines lines={sale.lines} taking={taking} onTake={take} error={error} onInvalid={setError} />
      </section>
      {back ? (
        <RefundForm
          {...{ sale, managers, method, taking }}
          invalid={!!error}
          quote={status === 'ready' && !error ? quote : undefined}
          retry={!error && status === 'failed' && asked(taking) ? () => price(taking, method) : undefined}
          onMethod={(next) => {
            setMethod(next)
            if (asked(taking)) price(taking, next)
          }}
        />
      ) : (
        <aside className="border-line p-4 max-lg:border-t lg:border-l lg:p-6">
          <p className="font-medium">Nothing here can come back</p>
          <p className="text-quiet">Everything on this receipt was already returned, or was a final sale.</p>
        </aside>
      )}
    </div>
  )
}
