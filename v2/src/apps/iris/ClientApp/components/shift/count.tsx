import { useForm } from '@inertiajs/react'
import { useState, type FormEvent } from 'react'
import { amount, MONEY_PATTERN } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { Manager, ShiftView } from '../../../types/inertia'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Variances } from './report'
import { Total } from '../total'

const nameOf = (face: number) => (face >= 10_000 ? `GH₵ ${face / 10_000}` : `${face / 100}p`)

/** The blind count. It says what was counted and never what was expected, and it is taken once. */
export function CountDrawer({ shiftId, faces }: { shiftId: string; faces: number[] }) {
  const [typed, setTyped] = useState<Record<string, string>>({})
  const [sure, setSure] = useState(false)
  const form = useForm({ card: '', momo: '' })
  const problem = (form.errors as Record<string, string>)['form']
  const counts = Object.fromEntries(Object.entries(typed).map(([face, count]) => [face, Number(count) || 0]))
  const cash = faces.reduce((sum, face) => sum + face * (counts[face] ?? 0), 0)

  const save = (event: FormEvent) => {
    event.preventDefault()
    if (!sure) {
      setSure(true)
      return
    }
    form.transform((data) => ({ ...data, shiftId, counts }))
    form.post(routes.shifts.count.url(), { preserveScroll: true, onFinish: () => setSure(false) })
  }
  return (
    <form onSubmit={save} onChange={() => setSure(false)} aria-label="Count and close" className="grid gap-5">
      <div>
        <h2 className="text-lg font-semibold">Count and close</h2>
        <p className="text-sm text-quiet">Count what is there. You can only do it once.</p>
      </div>
      <fieldset className="grid grid-cols-2 gap-x-4 gap-y-2">
        <legend className="mb-2 text-sm font-medium">How many of each</legend>
        {faces.map((face, index) => (
          <label key={face} className="flex items-center justify-between gap-2">
            <span className="num text-sm whitespace-nowrap">{nameOf(face)}</span>
            <input
              id={index === 0 ? 'count' : undefined}
              inputMode="numeric"
              pattern="[0-9]{0,5}"
              title="A whole number"
              autoComplete="off"
              placeholder="0"
              value={typed[face] ?? ''}
              onChange={(event) => setTyped({ ...typed, [face]: event.target.value })}
              className="num h-11 w-20 rounded-lg border border-field bg-surface px-3 text-right placeholder:text-quiet user-invalid:border-danger"
            />
          </label>
        ))}
      </fieldset>
      <p aria-live="polite">
        <span className="block text-sm text-quiet">Cash counted</span>
        <Total value={cash} className="text-3xl" />
      </p>
      <Field
        label="Card machine total"
        id="card-total"
        pattern={`-?${MONEY_PATTERN.source}`}
        needs="Use whole pesewas, like -12.50."
        autoComplete="off"
        required
        placeholder="0.00"
        note="Sales less refunds. Use a minus if refunds are higher. Leave out payments onto accounts."
        value={form.data.card}
        onChange={(event) => form.setData('card', event.target.value)}
      />
      <Field
        label="MoMo total"
        id="momo-total"
        pattern={`-?${MONEY_PATTERN.source}`}
        needs="Use whole pesewas, like -12.50."
        autoComplete="off"
        required
        placeholder="0.00"
        note="Sales less refunds. Use a minus if refunds are higher. Leave out payments onto accounts."
        value={form.data.momo}
        onChange={(event) => form.setData('momo', event.target.value)}
      />
      {problem && (
        <p role="alert" className="text-danger">
          {problem}
        </p>
      )}
      <Button type="submit" look="primary" busy={form.processing} className="h-14 text-lg">
        {form.processing ? 'Saving…' : sure ? `Press again to save ${amount(cash)}` : 'Save the count'}
      </Button>
    </form>
  )
}

type ApproveProps = { shift: ShiftView; managers: Manager[] }

/** The count is in and does not agree. A manager looks at it and types their own PIN. */
export function ApproveClose({ shift, managers }: ApproveProps) {
  const form = useForm({ managerId: managers[0]?.id ?? '', pin: '' })
  const { form: problem, code } = form.errors as Record<string, string>
  const onPin = code === 'APPROVAL_REFUSED'
  const save = (event: FormEvent) => {
    event.preventDefault()
    form.transform((data) => ({ ...data, shiftId: shift.id }))
    form.post(routes.shifts.close.url(), {
      preserveScroll: true,
      onError: () => {
        form.setData('pin', '')
        document.getElementById('shift-pin')?.focus()
      },
    })
  }
  return (
    <form onSubmit={save} aria-label="Manager’s approval" className="grid gap-5">
      <div>
        <h2 className="text-lg font-semibold">A manager has to approve this</h2>
        <p className="text-sm text-quiet">
          The count is saved and is more than the shop allows from what was expected.
        </p>
      </div>
      {shift.variances && <Variances variances={shift.variances} />}
      {managers.length === 0 ? (
        <p role="alert">Nobody at this branch may approve a shift with a PIN yet. The owner can give someone one.</p>
      ) : (
        <>
          <label className="grid gap-1.5 text-sm font-medium">
            Manager
            <select
              value={form.data.managerId}
              onChange={(event) => form.setData('managerId', event.target.value)}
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
            id="shift-pin"
            label="Their PIN"
            type="password"
            inputMode="numeric"
            autoComplete="off"
            autoFocus
            required
            needs="The manager types their own PIN."
            problem={onPin ? problem : undefined}
            value={form.data.pin}
            onChange={(event) => form.setData('pin', event.target.value)}
          />
          {problem && !onPin && (
            <p role="alert" className="text-danger">
              {problem}
            </p>
          )}
          <Button type="submit" look="primary" busy={form.processing} className="h-14 text-lg">
            {form.processing ? 'Closing…' : 'Approve and close'}
          </Button>
        </>
      )}
    </form>
  )
}
