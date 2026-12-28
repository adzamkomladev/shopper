import { useForm } from '@inertiajs/react'
import { useState, type FormEvent } from 'react'
import { amount } from '../lib/format'
import { asked, type Taking } from '../pages/refunds'
import { routes } from '../../types/routes'
import type { RefundableSale, RefundsPage } from '../../types/inertia'
import { Button, Choice, Field } from './controls'
import { uuidv7 } from './customer-form'
import { Total } from './total'

const REASONS = ['Damaged', 'Expired', 'Wrong item', 'Changed their mind']
const NAMES: Record<string, string> = { cash: 'Cash', card: 'Card', momo: 'MoMo' }

type Props = Pick<RefundsPage, 'managers'> & {
  quote: RefundsPage['quote']
  sale: RefundableSale
  taking: Taking
  method: string
  invalid: boolean
  retry: (() => void) | undefined
  onMethod: (method: string) => void
}

/** What goes back to the customer, why, and who allowed it. The id is made once, so pressing twice refunds once. */
export function RefundForm({ sale, quote, managers, taking, method, onMethod, retry, invalid }: Props) {
  const [id] = useState(uuidv7)
  const form = useForm({ reason: '', managerId: managers[0]?.id ?? '' })
  const { data, setData } = form
  const { form: problem, code } = form.errors as Record<string, string>
  const chosen = asked(taking)
  const fresh = chosen ? quote : undefined
  // Someone who may approve refunds is sent no managers: they are the manager.
  const ask = sale.needsManager && managers.length > 0
  const onPin = ask && code === 'APPROVAL_REFUSED'
  const methods = ['cash', ...(sale.paidBy.includes('momo') ? ['momo'] : []), 'card']

  const save = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault()
    if (!fresh || fresh.problem || form.processing) return
    const fields = new FormData(event.currentTarget)
    form.transform((typed) => ({
      ...typed,
      id,
      saleId: sale.id,
      take: chosen,
      method,
      managerId: ask ? typed.managerId : null,
      pin: fields.get('pin'),
      cardReference: fields.get('reference'),
    }))
    form.post(routes.refunds.make.url(), {
      preserveState: 'errors',
      preserveScroll: true,
      onError: (errors) => {
        if ((errors as Record<string, string>)['code'] !== 'APPROVAL_REFUSED') return
        const pin = document.querySelector<HTMLInputElement>('#pin')
        if (pin) {
          pin.value = ''
          pin.focus()
        }
      },
    })
  }
  return (
    <form
      onSubmit={save}
      aria-label="Refund"
      className="flex flex-col gap-5 border-line bg-surface p-4 max-lg:border-t lg:overflow-y-auto lg:border-l lg:p-6"
    >
      <div>
        <p className="text-quiet">
          To give back
          {!!fresh?.rounding && ', rounded for cash'}
        </p>
        {invalid ? (
          <p className="text-danger">Check the return quantities.</p>
        ) : retry ? (
          <div role="alert">
            <p>Couldn’t calculate the refund. Check the connection.</p>
            <Button onClick={retry}>Retry calculation</Button>
          </div>
        ) : (
          <p aria-live="polite">{chosen && !fresh ? 'Calculating refund…' : <Total value={fresh?.total ?? 0} />}</p>
        )}
        {!!fresh?.account && <p className="num text-sm">{amount(fresh.account)} comes off what they owe</p>}
        {!!fresh?.points && (
          <p className="num text-sm">
            {fresh.points.toLocaleString('en-GH')} points go back to them ({amount(fresh.pointsValue)})
          </p>
        )}
        {fresh?.problem && (
          <p role="alert" className="text-sm text-danger">
            {fresh.problem}
          </p>
        )}
      </div>
      <Choice
        label="How it goes back"
        value={method}
        options={methods.map((value) => ({ value, label: NAMES[value] ?? value }))}
        onChange={onMethod}
      />
      {method === 'card' && (
        <Field
          id="card-reference"
          label="Reference on the refund slip"
          autoComplete="off"
          required
          maxLength={100}
          needs="Enter the card machine reference for this exact refund."
          note="If the machine already refunded this amount, reuse its slip."
          key={invalid ? 'invalid' : chosen}
          name="reference"
        />
      )}
      <div>
        <Field
          id="reason"
          label="Why it is coming back"
          autoComplete="off"
          required
          maxLength={500}
          needs="Say why, or tap a reason."
          value={data.reason}
          onChange={(event) => setData('reason', event.target.value)}
        />
        <div className="mt-2 grid grid-cols-2 gap-2">
          {REASONS.map((reason) => (
            <Button key={reason} aria-pressed={data.reason === reason} onClick={() => setData('reason', reason)}>
              {reason}
            </Button>
          ))}
        </div>
      </div>
      {ask && (
        <fieldset className="grid gap-3 rounded-lg bg-sunk p-4">
          <legend className="sr-only">Manager’s approval</legend>
          <p>This sale is over 30 days old, so a manager has to allow it.</p>
          <label className="grid gap-1.5 text-sm font-medium">
            Manager
            <select
              value={data.managerId}
              onChange={(event) => setData('managerId', event.target.value)}
              className="h-11 rounded-lg border border-field bg-surface px-3 text-base font-normal"
            >
              {managers.map((manager) => (
                <option key={manager.id} value={manager.id}>
                  {manager.name}
                </option>
              ))}
            </select>
          </label>
          <Field
            id="pin"
            label="Their PIN"
            type="password"
            inputMode="numeric"
            autoComplete="off"
            required
            needs="The manager types their own PIN."
            problem={onPin ? problem : undefined}
            key={`${chosen}-${method}-${data.managerId}-${invalid}`}
            name="pin"
          />
        </fieldset>
      )}
      <div className="mt-auto grid gap-3">
        {problem && !onPin && (
          <p role="alert" className="text-danger">
            {problem}
          </p>
        )}
        <Button
          type="submit"
          look="primary"
          busy={form.processing}
          disabled={!chosen || !fresh || !!fresh.problem}
          className="h-16 text-lg"
        >
          {form.processing
            ? 'Saving…'
            : invalid
              ? 'Check quantities'
              : !chosen
                ? 'Choose what is coming back'
                : !fresh
                  ? retry
                    ? 'Calculation failed'
                    : 'Calculating refund…'
                  : fresh.problem
                    ? 'Check the refund'
                    : `Refund ${amount(fresh.total)} · ${NAMES[method]}`}
        </Button>
      </div>
    </form>
  )
}
