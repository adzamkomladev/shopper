import { amount, parse, typed } from '../lib/format'
import type { BasketView } from '../../types/inertia'
import { Button, Choice, Field } from './controls'

export type Method = 'cash' | 'momo' | 'card' | 'credit' | 'loyalty'
export type PaymentData = {
  received: string
  approvalCode: string
  last4: string
  phone: string
  network: 'mtn' | 'telecel' | 'airteltigo'
  points: string
}

const NETWORKS = [
  { value: 'mtn', label: 'MTN' },
  { value: 'telecel', label: 'Telecel' },
  { value: 'airteltigo', label: 'AT' },
] as const

/** The most this way of paying can take now. Typing nothing means this much. */
export function dueBy(method: Method, basket: BasketView) {
  if (method === 'cash') return basket.cashDue
  if (method === 'credit') return Math.min(basket.left, basket.customer?.available ?? 0)
  if (method === 'loyalty') return (basket.customer?.usablePoints ?? 0) * (basket.customer?.pointValue ?? 0)
  return basket.left
}

/** What the typed amount comes to, or null when it is not an amount yet. */
export function givenBy(method: Method, data: PaymentData, basket: BasketView) {
  if (method !== 'loyalty') return data.received ? parse(data.received) : dueBy(method, basket)
  if (!data.points) return dueBy(method, basket)
  return /^\d{1,9}$/.test(data.points) ? Number(data.points) * (basket.customer?.pointValue ?? 0) : null
}

type Props = {
  id: string
  method: Method
  basket: BasketView
  data: PaymentData
  problem: string | undefined
  /** Puts the cursor here, once part of the money is in and the next part is being typed. */
  autoFocus: boolean
  set: <K extends keyof PaymentData>(key: K, value: PaymentData[K]) => void
}

export function PaymentFields({ id, method, basket, data, problem, autoFocus, set }: Props) {
  const due = dueBy(method, basket)
  const customer = basket.customer
  if (method === 'loyalty')
    return (
      <Field
        big
        id={`${id}-points`}
        label="Points to use"
        autoFocus={autoFocus}
        inputMode="numeric"
        autoComplete="off"
        placeholder={String(customer?.usablePoints ?? 0)}
        note={`${customer?.points.toLocaleString('en-GH')} points, ${amount(customer?.pointValue ?? 0)} each`}
        problem={problem}
        value={data.points}
        onChange={(event) => set('points', event.target.value)}
      />
    )
  const money = (
    <Field
      big
      id={`${id}-received`}
      label={method === 'cash' ? 'Cash received, GH₵' : 'Amount, GH₵'}
      autoFocus={autoFocus}
      inputMode="decimal"
      autoComplete="off"
      placeholder={typed(due)}
      note={method === 'credit' && customer ? `${amount(customer.available ?? 0)} left to spend on account` : undefined}
      problem={problem}
      value={data.received}
      onChange={(event) => set('received', event.target.value)}
    />
  )
  if (method === 'cash')
    return (
      <div>
        {money}
        <div className="mt-2 grid grid-cols-2 gap-2">
          {basket.cashChoices.map((choice) => (
            <Button key={choice} className="num" onClick={() => set('received', typed(choice))}>
              {choice === due ? 'Exact' : amount(choice)}
            </Button>
          ))}
        </div>
      </div>
    )
  if (method === 'credit') return money
  if (method === 'momo')
    return (
      <div className="grid gap-4">
        <Choice
          label="Network"
          value={data.network}
          options={NETWORKS}
          onChange={(network) => set('network', network)}
        />
        <Field
          id={`${id}-phone`}
          label="Their MoMo number"
          type="tel"
          autoFocus={!autoFocus && !data.phone}
          autoComplete="off"
          required
          needs="Type the number that will pay, for example 024 123 4567."
          value={data.phone}
          onChange={(event) => set('phone', event.target.value)}
        />
        {money}
      </div>
    )
  return (
    <div className="grid grid-cols-[1fr_7rem] gap-x-3 gap-y-4">
      <div className="col-span-2">{money}</div>
      <Field
        id={`${id}-approval`}
        label="Approval code"
        autoFocus={!autoFocus}
        autoComplete="off"
        required
        minLength={4}
        maxLength={12}
        pattern="[A-Za-z0-9]+"
        needs="Type the code on the terminal’s slip."
        note="From the terminal’s slip"
        value={data.approvalCode}
        onChange={(event) => set('approvalCode', event.target.value)}
      />
      <Field
        id={`${id}-last4`}
        label="Last four"
        inputMode="numeric"
        autoComplete="off"
        maxLength={4}
        pattern="[0-9]{4}"
        needs="All four, or none."
        value={data.last4}
        onChange={(event) => set('last4', event.target.value)}
      />
    </div>
  )
}
