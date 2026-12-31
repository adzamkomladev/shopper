import type { RefundsPage } from '../../../types/inertia'
import { Field } from '@shopper/v2-webui/components/controls'

type Props = Pick<RefundsPage, 'managers'> & {
  selected: string
  choose: (value: string) => void
  error: string | undefined
}

export function ManagerPin({ managers, selected, choose, error }: Props) {
  return (
    <fieldset className="grid gap-3 rounded-lg bg-sunk p-4">
      <legend className="sr-only">Manager’s approval</legend>
      <p>This sale is over 30 days old, so a manager has to allow it.</p>
      <label className="grid gap-1.5 text-sm font-medium">
        Manager
        <select
          value={selected}
          onChange={(event) => choose(event.target.value)}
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
        problem={error}
        name="pin"
      />
    </fieldset>
  )
}
