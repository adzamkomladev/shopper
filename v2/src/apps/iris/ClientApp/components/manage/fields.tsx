import { useId } from 'react'
import type { DeskField } from '../../../types/inertia'
import { Field } from '@shopper/v2-webui/components/controls'
import { Evidence } from './evidence'
import { Spreadsheet } from './spreadsheet'

/** Costs and quantities keep more places than a price does, so the server judges the amount and this only the shape. */
const NUMBER = '-?[0-9,]+([.][0-9]{1,4})?'

const TYPES: Record<string, string> = { date: 'date', time: 'time', password: 'password', email: 'email' }

type Props = {
  field: DeskField
  value: string
  /** What is saved now, when it differs from what was typed. */
  saved?: string | undefined
  onChange: (value: string) => void
  /** A file is being read, is on its way, or was refused, so the task must not be submitted yet. */
  onHold: (held: boolean) => void
}

type ListProps = {
  fields: DeskField[]
  values: Record<string, string>
  /** Show what is saved now beside anything that differs, after the latest details were loaded. */
  reviewing: boolean
  onChange: (key: string, value: string) => void
  onHold: (key: string, held: boolean) => void
}

/** Every field of a task, in the order the server gave them. */
export function TaskFields({ fields, values, reviewing, onChange, onHold }: ListProps) {
  return (
    <>
      {fields.map((field) => {
        const value = values[field.key] ?? ''
        const differs = reviewing && field.kind !== 'password' && value !== field.value
        return (
          <TaskField
            key={field.key}
            field={field}
            value={value}
            saved={differs ? field.value : undefined}
            onChange={(typed) => onChange(field.key, typed)}
            onHold={(held) => onHold(field.key, held)}
          />
        )
      })}
    </>
  )
}

/** One field of a task, drawn from what the server says it holds. */
function TaskField({ field, value, saved, onChange, onHold }: Props) {
  const label = field.required ? field.label : `${field.label} (optional)`
  if (field.kind === 'choice') return <Pick {...{ field, value, saved, onChange, onHold }} label={label} />
  if (field.kind === 'spreadsheet')
    return <Spreadsheet {...{ label, value, onChange, onHold }} required={field.required} />
  if (field.kind === 'pdf') return <Evidence {...{ label, value, onChange, onHold }} required={field.required} />
  const number = field.kind === 'money' || field.kind === 'quantity'
  return (
    <Field
      label={label}
      type={TYPES[field.kind] ?? 'text'}
      autoComplete={field.kind === 'password' ? 'new-password' : 'off'}
      {...(number && { inputMode: 'decimal' as const, pattern: NUMBER })}
      required={field.required}
      maxLength={500}
      needs={number ? 'Enter a number, for example 12.50.' : `Check ${field.label.toLowerCase()}.`}
      note={savedNow(saved)}
      value={value}
      onChange={(event) => onChange(event.target.value)}
    />
  )
}

function Pick({ field, label, value, saved, onChange }: Props & { label: string }) {
  const id = useId()
  const options = field.options ?? []
  const name = (key: string) => options.find((option) => option.value === key)?.label
  return (
    <div>
      <label htmlFor={id} className="mb-1.5 block text-sm font-medium">
        {label}
      </label>
      <select
        id={id}
        required={field.required}
        value={value}
        aria-describedby={saved === undefined ? undefined : `${id}-note`}
        onChange={(event) => onChange(event.target.value)}
        className="h-11 w-full rounded-lg border border-field bg-surface px-3 text-base"
      >
        {name(value) === undefined && <option value={value}>Choose…</option>}
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.label}
          </option>
        ))}
      </select>
      {saved !== undefined && (
        <p id={`${id}-note`} className="mt-1.5 text-sm text-quiet">
          {savedNow(name(saved) ?? saved)}
        </p>
      )}
    </div>
  )
}

const savedNow = (saved: string | undefined) => (saved === undefined ? undefined : `Saved now: ${saved || 'nothing'}`)
