import { useState } from 'react'
import { time } from '@shopper/v2-webui/lib/format'
import type { OrderSlot } from '../../../types/inertia'
import { Choice } from '@shopper/v2-webui/components/controls'

const day = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Africa/Accra',
  weekday: 'short',
  day: 'numeric',
  month: 'short',
})
export const dayOf = (at: string) => day.format(new Date(at))
export const slotOf = (slot: { start: string; end: string }) => `${time(slot.start)} – ${time(slot.end)}`

type Props = { slots: OrderSlot[]; value: string; onChange: (start: string) => void }

/** A day, then a time on it. A full time stays in the list, so nobody wonders where it went. */
export function SlotPicker({ slots, value, onChange }: Props) {
  const days = [...new Set(slots.map((slot) => dayOf(slot.start)))]
  const [picked, setPicked] = useState(value ? dayOf(value) : (days[0] ?? ''))
  const shown = days.includes(picked) ? picked : (days[0] ?? '')
  return (
    <div className="grid gap-3">
      {days.length > 1 && (
        <Choice
          label="Day"
          value={shown}
          options={days.map((name) => ({ value: name, label: name }))}
          onChange={setPicked}
        />
      )}
      <fieldset>
        <legend className="sr-only">Time</legend>
        <div className="grid grid-cols-2 gap-2 sm:grid-cols-3">
          {slots
            .filter((slot) => dayOf(slot.start) === shown)
            .map((slot) => (
              <label
                key={slot.start}
                className="num grid min-h-11 cursor-pointer place-items-center rounded-lg border border-line bg-surface px-2 text-center has-checked:border-brand has-checked:bg-tint has-checked:font-semibold has-checked:inset-ring-1 has-checked:inset-ring-brand has-disabled:cursor-not-allowed has-disabled:bg-sunk has-disabled:text-quiet has-focus-visible:outline-2 has-focus-visible:outline-brand"
              >
                <input
                  type="radio"
                  name="slot"
                  required
                  className="sr-only"
                  disabled={!slot.open}
                  checked={slot.start === value}
                  onChange={() => onChange(slot.start)}
                />
                <span>
                  {slotOf(slot)}
                  {!slot.open && <span className="block text-xs">Full</span>}
                </span>
              </label>
            ))}
        </div>
      </fieldset>
    </div>
  )
}
