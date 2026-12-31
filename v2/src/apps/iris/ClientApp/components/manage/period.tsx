import { useId } from 'react'
import { Field } from '@shopper/v2-webui/components/controls'

const PERIODS = [30, 60, 90]

type Props = {
  /** What the date means in this area, or empty when the area has no date. */
  dated: string | undefined
  day: string
  /** Dead stock only: how many days without a sale make an item dead stock. */
  days: number | null
  onDay: (day: string) => void
  onDays: (days: string) => void
}

/** The date and period an area is read for. Changing either asks the server again. */
export function Period({ dated, day, days, onDay, onDays }: Props) {
  const id = useId()
  return (
    <div className="mr-auto flex flex-wrap items-end gap-2 empty:hidden">
      {dated && (
        <Field
          label={dated}
          type="date"
          className="w-44"
          defaultValue={day}
          // While a year is being typed the browser reports years such as 0002.
          onChange={({ target }) => target.value >= '2000' && onDay(target.value)}
        />
      )}
      {days !== null && (
        <div className="w-44">
          <label htmlFor={id} className="mb-1.5 block text-sm font-medium">
            Days without sales
          </label>
          <select
            id={id}
            value={days}
            onChange={(event) => onDays(event.target.value)}
            className="h-11 w-full rounded-lg border border-field bg-surface px-3 text-base"
          >
            {PERIODS.map((period) => (
              <option key={period} value={period}>
                {period} days
              </option>
            ))}
          </select>
        </div>
      )}
    </div>
  )
}
