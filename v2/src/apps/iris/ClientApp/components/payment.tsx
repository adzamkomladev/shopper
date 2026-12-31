import { useForm } from '@inertiajs/react'
import type { FormEvent } from 'react'
import { amount, PAID_BY, typed, when } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { BasketView } from '../../types/inertia'
import { guardCharge } from './interrupted'
import { BasketTenders } from './basket-tenders'
import { Button, Choice } from '@shopper/v2-webui/components/controls'
import { dueBy, givenBy, NETWORKS, PaymentFields, type Method, type PaymentData } from './payment-fields'
import { Total } from './total'

type Props = {
  id: string
  basket: BasketView
  busy: boolean
  /** Something else has the cashier's attention, so only the figure stays. */
  paused: boolean
  method: Method
  methods: Method[]
  onMethod: (method: Method) => void
  onUndo: (tender: string) => void
}

const SHORT: Record<Method, string> = { cash: 'Cash', momo: 'MoMo', card: 'Card', credit: 'Account', loyalty: 'Points' }

/** What is left to pay, how, and one button. The sale is done only when the server's page for it opens. */
export function Payment({ id, basket, busy, paused, method, methods, onMethod, onUndo }: Props) {
  const form = useForm<PaymentData>({
    received: '',
    approvalCode: '',
    last4: '',
    phone: basket.customer?.phone ?? '',
    network: 'mtn',
    points: '',
  })
  const problem = (form.errors as Record<string, string>)['form']
  const { paid, settled, awaited } = paymentState(basket)
  const cash = method === 'cash'
  const [due, given] = [dueBy(method, basket), givenBy(method, form.data, basket)]
  // Cash settles what it rounds to; anything else settles the exact figure.
  const target = cash ? basket.cashDue : basket.left
  const change = given === null || typed(given) === typed(target) ? 0 : given - target
  const part = change < 0

  const send = (data: object, url = routes.checkout.charge.url()) => {
    form.transform(() => ({ ...data, basketId: basket.id, revision: basket.revision }))
    form.post(url, { ...guardCharge(basket.id), preserveState: true, preserveScroll: true, only: ['basket', 'held'] })
  }
  const charge = (event: FormEvent) => {
    event.preventDefault()
    if (form.processing || busy || !basket.sellable || paused || basket.overpaid || (!settled && given === null)) return
    if (settled) {
      if (!awaited) send({})
      return
    }
    const points = form.data.points || String(basket.customer?.usablePoints ?? 0)
    send({ ...form.data, method, points, received: form.data.received || typed(due) })
  }
  return (
    <div className="flex flex-1 flex-col gap-5 p-4 lg:p-6">
      <div>
        <p className="text-quiet">
          {basket.overpaid
            ? 'Payments exceed the basket total'
            : awaited
              ? 'Awaiting MoMo approval'
              : settled
                ? 'Paid in full'
                : paid
                  ? 'Still to pay'
                  : 'To pay'}
          {!basket.overpaid && !settled && cash && basket.cashDue !== basket.left && ' in cash, rounded'}
        </p>
        <p aria-live="polite">
          <Total
            value={
              basket.overpaid
                ? basket.total
                : awaited
                  ? basket.awaited
                  : settled
                    ? basket.total + basket.rounding
                    : target
            }
          />
        </p>
        {!settled && basket.awaited > 0 && <p>Awaiting MoMo approval for {amount(basket.awaited)}</p>}
        {!paid && basket.total > 0 && (
          <p className="num text-sm text-quiet">
            {basket.tax > 0 ? `Includes ${amount(basket.tax)} VAT and levies` : 'No VAT or levies'}
          </p>
        )}
      </div>
      {basket.overpaid && (
        <p role="alert">Remove a payment before continuing. Removed MoMo stays available for another sale.</p>
      )}
      {!paused && (
        <>
          <BasketTenders id={id} basket={basket} onRemove={onUndo} />
          {awaited && <p className="text-quiet">After approval, choose Finish the sale.</p>}
          {!settled &&
            !basket.overpaid &&
            basket.unused.map((late) => (
              <div key={late.reference} className="grid gap-2 rounded-lg bg-tint p-3">
                <p>
                  Unused MoMo · <strong className="num">{amount(late.amount)}</strong>
                  <span className="num block text-sm text-quiet">
                    {NETWORKS.find((network) => network.value === late.network)?.label} •••• {late.phone.slice(-4)}
                    {late.updatedAt && ` · ${when(late.updatedAt)}`}
                  </span>
                </p>
                {basket.sellable && (late.amount <= basket.left || typed(late.amount) === typed(basket.left)) && (
                  <Button
                    busy={form.processing || busy}
                    onClick={() => send({ method: 'momo', reference: late.reference })}
                  >
                    Use {amount(late.amount)}
                  </Button>
                )}
              </div>
            ))}
          {!basket.overpaid && basket.lines.length > 0 && (
            // The payer's code has its own form above, so this one starts only here.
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
                  {...(!awaited && { keys: 'F5' })}
                  autoFocus={settled}
                  key={settled ? 'finish' : 'charge'}
                  busy={form.processing}
                  disabled={!basket.sellable || busy || awaited || (!settled && !given && basket.total > 0)}
                  className="h-16 text-lg"
                >
                  {form.processing
                    ? 'Saving…'
                    : awaited
                      ? 'Waiting for approval'
                      : settled
                        ? 'Finish the sale'
                        : doing()}
                </Button>
              </div>
            </form>
          )}
        </>
      )}
    </div>
  )

  function doing() {
    const sum = amount(given === null ? due : cash && !part ? target : given)
    // The last look at whose phone will ring before it does.
    const to = form.data.phone.replace(/\D/g, '')
    if (method === 'momo')
      return `Request ${sum}${to.length >= 9 ? ` · ${NETWORKS.find((n) => n.value === form.data.network)?.label} ${to.slice(-4)}` : ''}`
    if (method === 'credit') return `Put ${sum} on account`
    return part ? `Take ${sum} ${PAID_BY[method]?.toLowerCase()}` : `Charge ${sum}`
  }
}

export function paymentState(basket: BasketView) {
  const paid = basket.tenders.some((tender) => tender.status !== 'failed' && tender.status !== 'expired')
  const settled = paid && !basket.overpaid && basket.left === 0
  return { paid, settled, awaited: settled && basket.awaited > 0 }
}
