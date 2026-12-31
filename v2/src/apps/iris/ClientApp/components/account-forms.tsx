import { useForm } from '@inertiajs/react'
import { useState, type FormEvent, type ReactNode } from 'react'
import { amount, parse, typed } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { CustomerFile } from '../../types/inertia'
import { Button, Choice, Field } from '@shopper/v2-webui/components/controls'
import { uuidv7 } from './customer-form'

const METHODS = [
  { value: 'cash', label: 'Cash' },
  { value: 'momo', label: 'MoMo' },
  { value: 'card', label: 'Card' },
] as const

type Props = { file: CustomerFile; onDone: () => void }

/** Money received onto the account. The id is made once, so pressing twice records one payment. */
export function AccountPayment({ file: { customer, account }, onDone }: Props) {
  const [id] = useState(uuidv7)
  const [method, setMethod] = useState<'cash' | 'card' | 'momo'>('cash')
  const form = useForm({ amount: '', reference: '' })
  const paid = parse(form.data.amount)
  const left = account.balance - (paid ?? 0)
  const save = (event: FormEvent) => {
    event.preventDefault()
    form.transform((data) => ({
      amount: data.amount,
      id,
      method,
      reference: method === 'momo' ? data.reference : null,
    }))
    form.post(routes.customers.pay.url(customer.id), { preserveScroll: true, onSuccess: onDone })
  }
  return (
    <AccountForm
      title="Take a payment"
      button={paid ? `Record ${amount(paid)}` : 'Record payment'}
      {...{ save, onDone, form }}
    >
      <Choice label="How they paid" value={method} options={METHODS} onChange={setMethod} />
      <Field
        big
        autoFocus
        id="amount"
        label="Amount, GH₵"
        inputMode="decimal"
        autoComplete="off"
        required
        needs="Type the amount, for example 200."
        problem={(form.errors as Record<string, string>)['form']}
        value={form.data.amount}
        onChange={(event) => form.setData('amount', event.target.value)}
      />
      {method === 'momo' && (
        <Field
          id="transaction"
          label="Transaction ID"
          autoComplete="off"
          required
          maxLength={100}
          needs="Enter the ID from the MoMo confirmation."
          value={form.data.reference}
          onChange={(event) => form.setData('reference', event.target.value)}
        />
      )}
      {account.balance > 0 && (
        <Button className="num justify-self-start" onClick={() => form.setData('amount', typed(account.balance))}>
          All of it, {amount(account.balance)}
        </Button>
      )}
      {!!paid && (
        <p className="flex items-baseline justify-between">
          <span>{left >= 0 ? 'Still owed after this' : 'Deposit after this'}</span>
          <span className="num text-2xl font-semibold">{amount(Math.abs(left))}</span>
        </p>
      )}
    </AccountForm>
  )
}

/** The first limit needs someone to have seen the customer's Ghana Card. Their name goes on record. */
export function CreditLimit({ file: { customer, account, verified }, onDone }: Props) {
  const form = useForm({ limit: account.limit > 0 ? typed(account.limit) : '', sawIdentity: false })
  const limit = parse(form.data.limit)
  const [unseen, setUnseen] = useState(false)
  const save = (event: FormEvent) => {
    event.preventDefault()
    form.post(routes.customers.limit.url(customer.id), { preserveScroll: true, onSuccess: onDone })
  }
  return (
    <AccountForm title="Credit limit" button="Save limit" {...{ save, onDone, form }}>
      <Field
        big
        autoFocus
        id="limit"
        label="The most they may owe, GH₵"
        inputMode="decimal"
        autoComplete="off"
        required
        needs="Type an amount. 0 stops them buying on account."
        note={
          limit !== null && limit < account.balance
            ? 'They already owe more than this.'
            : '0 stops them buying on account.'
        }
        problem={(form.errors as Record<string, string>)['form']}
        value={form.data.limit}
        onChange={(event) => form.setData('limit', event.target.value)}
      />
      {!verified && limit !== null && limit > 0 && (
        <div>
          <label className="flex min-h-11 cursor-pointer items-center gap-3">
            <input
              type="checkbox"
              required
              aria-invalid={unseen || undefined}
              aria-describedby={unseen ? 'unseen' : undefined}
              className={`size-5 shrink-0 ${unseen ? 'outline-2 outline-offset-2 outline-danger' : ''}`}
              checked={form.data.sawIdentity}
              onInvalid={(event) => {
                event.preventDefault()
                setUnseen(true)
                if (limit !== null) event.currentTarget.focus()
              }}
              onChange={(event) => {
                setUnseen(false)
                form.setData('sawIdentity', event.target.checked)
              }}
            />
            <span>I have seen {customer.name}’s Ghana Card</span>
          </label>
          {unseen && (
            <p id="unseen" role="alert" className="text-sm text-danger">
              Look at their Ghana Card first, then tick this. Your name goes on record.
            </p>
          )}
        </div>
      )}
    </AccountForm>
  )
}

type AccountFormProps = {
  title: string
  button: string
  save: (event: FormEvent) => void
  form: { processing: boolean }
  onDone: () => void
  children: ReactNode
}

function AccountForm({ title, button, save, form, onDone, children }: AccountFormProps) {
  return (
    <form onSubmit={save} aria-label={title} className="mt-4 grid gap-4 border-t border-line p-4 lg:p-6">
      <h2 className="font-semibold">{title}</h2>
      {children}
      <div className="grid grid-cols-[1fr_auto] gap-2">
        <Button type="submit" look="primary" busy={form.processing}>
          {form.processing ? 'Saving…' : button}
        </Button>
        <Button look="quiet" onClick={onDone}>
          Cancel
        </Button>
      </div>
    </form>
  )
}
