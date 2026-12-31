import { useForm } from '@inertiajs/react'
import { useState, type FormEvent } from 'react'
import { routes } from '../../../types/routes'
import { Button, Field, Key } from '@shopper/v2-webui/components/controls'
import { uuidv7 } from '../customer-form'

export function OpenShift() {
  const form = useForm({ float: '' })
  const save = (event: FormEvent) => {
    event.preventDefault()
    form.post(routes.shifts.open.url())
  }
  return (
    <form onSubmit={save} aria-label="Open a shift" className="grid gap-5">
      <div>
        <h2 className="text-lg font-semibold">Open a shift</h2>
        <p className="text-sm text-quiet">Count the change you start with. Everything you take is added to it.</p>
      </div>
      <Field
        label="Cash in the drawer"
        id="float"
        big
        autoFocus
        required
        inputMode="decimal"
        autoComplete="off"
        placeholder="0.00"
        problem={(form.errors as Record<string, string>)['form']}
        value={form.data.float}
        onChange={(event) => form.setData('float', event.target.value)}
      />
      <Button type="submit" look="primary" busy={form.processing} className="h-14 text-lg">
        {form.processing ? 'Opening…' : 'Open and start selling'}
      </Button>
    </form>
  )
}

/** Cash to the safe and opening the drawer without a sale. Each form's id is new after it is saved. */
export function DrawerForms({ shiftId }: { shiftId: string }) {
  return (
    <div className="grid gap-6 md:grid-cols-2">
      <MoveForm shiftId={shiftId} kind="drop" title="Take cash to the safe" action="Record the drop" keys="Alt+1" />
      <MoveForm shiftId={shiftId} kind="no_sale" title="Open without a sale" action="Record it" keys="Alt+2" />
    </div>
  )
}

type MoveProps = { shiftId: string; kind: 'drop' | 'no_sale'; title: string; action: string; keys: string }

function MoveForm({ shiftId, kind, title, action, keys }: MoveProps) {
  const [id, setId] = useState(uuidv7)
  const form = useForm({ amount: '', reason: '' })
  const drop = kind === 'drop'
  const save = (event: FormEvent) => {
    event.preventDefault()
    form.transform((data) => ({ ...data, id, shiftId, kind }))
    form.post(routes.shifts.move.url(), {
      preserveState: true,
      preserveScroll: true,
      onSuccess: () => {
        setId(uuidv7())
        form.reset()
      },
    })
  }
  return (
    <form onSubmit={save} aria-label={title} className="grid content-start gap-3">
      <h2 className="flex items-center gap-2 font-semibold">
        {title} <Key>{keys}</Key>
      </h2>
      {drop && (
        <Field
          label="Amount, GH₵"
          id="drop"
          inputMode="decimal"
          autoComplete="off"
          required
          value={form.data.amount}
          onChange={(event) => form.setData('amount', event.target.value)}
        />
      )}
      <Field
        label={drop ? 'Note, if you like' : 'Why'}
        id={`${kind}-reason`}
        autoComplete="off"
        maxLength={200}
        required={!drop}
        needs="Say why the drawer is opened."
        value={form.data.reason}
        onChange={(event) => form.setData('reason', event.target.value)}
      />
      {(form.errors as Record<string, string>)['form'] && (
        <p role="alert" className="text-sm text-danger">
          {(form.errors as Record<string, string>)['form']}
        </p>
      )}
      <Button type="submit" busy={form.processing}>
        {form.processing ? 'Saving…' : action}
      </Button>
      <p role="status" className="text-sm text-good">
        {form.recentlySuccessful && 'Saved.'}
      </p>
    </form>
  )
}
