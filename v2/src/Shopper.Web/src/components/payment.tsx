import { useForm } from '@inertiajs/react'
import { useState, type FormEvent } from 'react'
import { amount, parse, typed } from '../lib/format'
import { routes } from '../../types/routes'
import type { BasketView } from '../../types/inertia'
import { Button, Choice, Field } from './controls'
import { Total } from './total'

const METHODS = [
  { value: 'cash', label: 'Cash' },
  { value: 'card', label: 'Card' },
] as const

type Props = { id: string; basket: BasketView; waiting: boolean }

/** The total, how it is paid, and one button. The sale is done only when the server's page for it opens. */
export function Payment({ id, basket, waiting }: Props) {
  const [method, setMethod] = useState<'cash' | 'card'>('cash')
  const form = useForm({ received: '', approvalCode: '', last4: '' })
  const problem = (form.errors as Record<string, string>)['form']
  const cash = method === 'cash'
  const due = cash ? basket.cashDue : basket.total
  const received = parse(form.data.received)
  const change = received === null || typed(received) === typed(due) ? 0 : received - due

  const charge = (event: FormEvent) => {
    event.preventDefault()
    if (form.processing || waiting || !basket.sellable) return
    form.transform((data) => ({
      ...data,
      basketId: basket.id,
      revision: basket.revision,
      method,
      // An empty box means the exact amount: the customer gave exactly what was asked.
      received: cash && data.received ? data.received : typed(due),
    }))
    form.post(routes.checkout.charge.url(), { preserveState: 'errors' })
  }
  return (
    <form id={id} onSubmit={charge} className="flex min-h-full flex-col gap-5 p-4 lg:p-6">
      <div>
        <p className="text-quiet">{cash && basket.cashDue !== basket.total ? 'To pay in cash, rounded' : 'To pay'}</p>
        <p aria-live="polite">
          <Total value={due} />
        </p>
        <p className="num text-sm text-quiet">
          {basket.tax > 0 ? `Includes ${amount(basket.tax)} VAT and levies` : due > 0 && 'No VAT or levies'}
        </p>
      </div>
      <Choice label="Payment method" value={method} options={METHODS} onChange={setMethod} />
      {cash ? (
        <div>
          <Field
            big
            id={`${id}-received`}
            label="Cash received, GH₵"
            inputMode="decimal"
            autoComplete="off"
            placeholder={typed(due)}
            problem={problem}
            value={form.data.received}
            onChange={(event) => form.setData('received', event.target.value)}
          />
          <div className="mt-2 grid grid-cols-2 gap-2">
            {basket.cashChoices.map((choice) => (
              <Button key={choice} className="num" onClick={() => form.setData('received', typed(choice))}>
                {choice === due ? 'Exact' : amount(choice)}
              </Button>
            ))}
          </div>
        </div>
      ) : (
        <div className="grid grid-cols-[1fr_7rem] gap-3">
          <Field
            id={`${id}-approval`}
            label="Approval code"
            autoFocus
            autoComplete="off"
            required
            minLength={4}
            maxLength={12}
            pattern="[A-Za-z0-9]+"
            needs="Type the code on the terminal’s slip."
            note="From the terminal’s slip"
            value={form.data.approvalCode}
            onChange={(event) => form.setData('approvalCode', event.target.value)}
          />
          <Field
            id={`${id}-last4`}
            label="Last four"
            inputMode="numeric"
            autoComplete="off"
            maxLength={4}
            pattern="[0-9]{4}"
            needs="All four, or none."
            value={form.data.last4}
            onChange={(event) => form.setData('last4', event.target.value)}
          />
          {problem && (
            <p role="alert" className="col-span-2 text-sm text-danger">
              {problem}
            </p>
          )}
        </div>
      )}
      <div className="mt-auto grid gap-4">
        {cash && received !== null && basket.sellable && (
          <p className="flex items-baseline justify-between">
            <span className="text-quiet">{change < 0 ? 'Still to pay' : 'Change'}</span>
            <span className={`num text-2xl font-semibold ${change < 0 ? 'text-danger' : ''}`}>
              {amount(Math.abs(change))}
            </span>
          </p>
        )}
        <Button
          type="submit"
          look="primary"
          keys="F5"
          busy={form.processing}
          disabled={!basket.sellable || waiting || (cash && change < 0)}
          className="h-16 text-lg"
        >
          {form.processing ? 'Saving the sale…' : `Charge ${amount(due)}`}
        </Button>
      </div>
    </form>
  )
}
