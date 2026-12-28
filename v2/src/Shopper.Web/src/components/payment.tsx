import { useForm } from '@inertiajs/react'
import type { FormEvent } from 'react'
import { amount, PAID_BY, typed } from '../lib/format'
import { routes } from '../../types/routes'
import type { BasketView } from '../../types/inertia'
import { BasketTenders } from './basket-tenders'
import { Button, Choice } from './controls'
import { dueBy, givenBy, PaymentFields, type Method, type PaymentData } from './payment-fields'
import { Total } from './total'

type Props = {
  id: string
  basket: BasketView
  waiting: boolean
  method: Method
  methods: Method[]
  onMethod: (method: Method) => void
  onUndo: (tender: string) => void
}

const SHORT: Record<Method, string> = { cash: 'Cash', momo: 'MoMo', card: 'Card', credit: 'Account', loyalty: 'Points' }

/** What is left to pay, how, and one button. The sale is done only when the server's page for it opens. */
export function Payment({ id, basket, waiting, method, methods, onMethod, onUndo }: Props) {
  const form = useForm<PaymentData>({
    received: '',
    approvalCode: '',
    last4: '',
    phone: basket.customer?.phone ?? '',
    network: 'mtn',
    points: '',
  })
  const problem = (form.errors as Record<string, string>)['form']
  const paid = basket.tenders.some((tender) => tender.status !== 'failed' && tender.status !== 'expired')
  const settled = paid && basket.left === 0
  const cash = method === 'cash'
  const [due, given] = [dueBy(method, basket), givenBy(method, form.data, basket)]
  // Cash settles what it rounds to; anything else settles the exact figure.
  const target = cash ? basket.cashDue : basket.left
  const change = given === null || typed(given) === typed(target) ? 0 : given - target
  const part = change < 0

  const send = (data: object, url = routes.checkout.charge.url()) => {
    form.transform(() => ({ ...data, basketId: basket.id, revision: basket.revision }))
    form.post(url, { preserveState: true, preserveScroll: true, only: ['basket', 'held'] })
  }
  const charge = (event: FormEvent) => {
    event.preventDefault()
    if (form.processing || waiting || !basket.sellable) return
    if (settled) {
      if (!basket.waiting) send({})
      return
    }
    const points = form.data.points || String(basket.customer?.usablePoints ?? 0)
    send({ ...form.data, method, points, received: form.data.received || typed(due) })
  }
  return (
    <div className="flex flex-1 flex-col gap-5 p-4 lg:p-6">
      <div>
        <p className="text-quiet">
          {settled
            ? basket.waiting
              ? 'Being paid'
              : 'Paid in full'
            : paid
              ? `Left to pay of ${amount(basket.total)}`
              : 'To pay'}
          {!settled && cash && basket.cashDue !== basket.left && ' in cash, rounded'}
        </p>
        <p aria-live="polite">
          <Total value={settled ? basket.total : target} />
        </p>
        <p className="num text-sm text-quiet">
          {basket.tax > 0 ? `Includes ${amount(basket.tax)} VAT and levies` : basket.total > 0 && 'No VAT or levies'}
        </p>
      </div>
      <BasketTenders id={id} tenders={basket.tenders} onRemove={onUndo} />
      {!settled &&
        basket.unused.map((late) => (
          <div key={late.reference} className="grid gap-2 rounded-lg bg-tint p-3">
            <p>
              MoMo of <strong className="num">{amount(late.amount)}</strong> from •••• {late.phone.slice(-4)} came in
              and is on no sale yet.
            </p>
            {basket.sellable && late.amount <= basket.left + 50 && (
              <Button busy={form.processing} onClick={() => send({ method: 'momo', reference: late.reference })}>
                Use it for this sale
              </Button>
            )}
          </div>
        ))}
      {/* The payer's code has its own form above, so this one starts only here. */}
      <form id={id} onSubmit={charge} className="flex flex-1 flex-col gap-5">
        {!settled && (
          <>
            <Choice
              label="Payment method"
              value={method}
              options={methods.map((value) => ({ value, label: SHORT[value] }))}
              onChange={onMethod}
            />
            <PaymentFields
              key={method}
              {...{ id, method, basket, problem }}
              data={form.data}
              autoFocus={paid}
              set={(key, value) => form.setData((all) => ({ ...all, [key]: value }))}
            />
          </>
        )}
        {settled && problem && (
          <p role="alert" className="text-danger">
            {problem}
          </p>
        )}
        <div className="mt-auto grid gap-4">
          {!settled && given !== null && basket.sellable && (part || cash) && (
            <p className="flex items-baseline justify-between">
              <span className="text-quiet">{part ? 'Still to pay after this' : 'Change'}</span>
              <span className="num text-2xl font-semibold">{amount(Math.abs(change))}</span>
            </p>
          )}
          <Button
            type="submit"
            look="primary"
            keys="F5"
            autoFocus={settled}
            key={settled ? 'finish' : 'charge'}
            busy={form.processing}
            disabled={!basket.sellable || waiting || (settled ? basket.waiting : !given && basket.total > 0)}
            className="h-16 text-lg"
          >
            {form.processing
              ? 'Saving…'
              : settled
                ? basket.waiting
                  ? 'Waiting for approval'
                  : 'Finish the sale'
                : doing()}
          </Button>
        </div>
      </form>
    </div>
  )

  function doing() {
    const sum = amount(given === null ? due : cash && !part ? target : given)
    if (method === 'momo') return `Ask for ${sum}`
    return part ? `Take ${sum} ${PAID_BY[method]?.toLowerCase()}` : `Charge ${sum}`
  }
}
