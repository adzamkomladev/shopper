import { useForm } from '@inertiajs/react'
import { useRef, type FormEvent } from 'react'
import { routes } from '../../types/routes'
import type { BasketLine, BasketView, CheckoutRights } from '../../types/inertia'
import { amount } from '@shopper/v2-webui/lib/format'
import { Button, Field } from '@shopper/v2-webui/components/controls'

type Props = {
  basket: BasketView
  line: BasketLine
  may: CheckoutRights
  discount: boolean
  onClose: () => void
}

function show(dialog: HTMLDialogElement | null) {
  dialog?.showModal()
}

/** Capture the revision the manager saw. A price must never follow a later scan onto another basket. */
export function LinePrice({ basket, line, may, discount, onClose }: Props) {
  const managers = discount ? null : may.priceManagers
  const form = useForm({
    basketId: basket.id,
    revision: basket.revision,
    lineId: line.id,
    amount: '',
    discount,
    reason: '',
    managerId: managers?.length === 1 ? managers[0].id : null,
    pin: '',
  })
  const undo =
    line.listPrice === null ? undefined : `The list price is ${amount(line.listPrice)}. Enter it to undo the change.`
  const note = discount ? 'Taken off this line once. Enter 0 to remove it.' : undo
  const pin = useRef<HTMLInputElement>(null)
  const close = () => {
    document.getElementById('price-title')?.closest('dialog')?.close()
    onClose()
  }
  const problem = (form.errors as Record<string, string>)['form']
  const save = (event: FormEvent) => {
    event.preventDefault()
    if (form.processing) return
    form.post(routes.checkout.price.url(), {
      only: ['basket'],
      preserveScroll: true,
      onSuccess: close,
      onError: () => {
        form.reset('pin')
        pin.current?.focus()
      },
    })
  }
  return (
    <dialog
      ref={show}
      onCancel={(event) => {
        event.preventDefault()
        if (!form.processing) close()
      }}
      aria-labelledby="price-title"
      className="m-auto max-h-[90dvh] w-[min(28rem,92vw)] overflow-y-auto rounded-xl border border-line bg-surface p-6 text-ink"
    >
      <form className="grid gap-4" onSubmit={save}>
        <div>
          <h2 id="price-title" className="text-xl font-semibold">
            {discount ? 'Line discount' : 'Override unit price'}
          </h2>
          <p className="mt-1 break-words text-quiet">
            {line.name} · GH₵ {amount(line.unitPrice)} {line.unit === 'each' ? 'each' : `per ${line.unit}`}
          </p>
        </div>
        <Field
          autoFocus
          required
          inputMode="decimal"
          autoComplete="off"
          placeholder="0.00"
          label={discount ? 'Discount, GH₵' : 'New unit price, GH₵'}
          note={note}
          value={form.data.amount}
          onChange={(event) => form.setData('amount', event.target.value)}
        />
        {!discount && (
          <Field
            label="Reason"
            autoComplete="off"
            required
            maxLength={500}
            value={form.data.reason}
            onChange={(event) => form.setData('reason', event.target.value)}
          />
        )}
        {managers &&
          (managers.length ? (
            <>
              <label className="grid gap-1.5 text-sm font-medium">
                Manager
                <select
                  className="h-11 rounded-lg border border-field bg-surface px-3 text-base"
                  required
                  value={form.data.managerId ?? ''}
                  onChange={(event) => form.setData({ ...form.data, managerId: event.target.value || null, pin: '' })}
                >
                  <option value="">Choose a manager</option>
                  {managers.map((m) => (
                    <option key={m.id} value={m.id}>
                      {m.name}
                    </option>
                  ))}
                </select>
              </label>
              <Field
                label="Manager’s PIN"
                ref={pin}
                required
                type="password"
                autoComplete="off"
                inputMode="numeric"
                value={form.data.pin}
                onChange={(event) => form.setData('pin', event.target.value)}
              />
            </>
          ) : (
            <p role="alert">No manager can approve prices at this branch.</p>
          ))}
        {problem && (
          <p role="alert" className="text-danger">
            {problem}
          </p>
        )}
        <div className="flex flex-wrap justify-between gap-2">
          <Button onClick={close} disabled={form.processing}>
            Cancel
          </Button>
          <Button type="submit" look="primary" busy={form.processing} disabled={managers?.length === 0}>
            {discount ? 'Apply discount' : 'Apply price'}
          </Button>
        </div>
      </form>
    </dialog>
  )
}
