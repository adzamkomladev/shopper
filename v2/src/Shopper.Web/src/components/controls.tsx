import { useId, useState, type ComponentProps, type ReactNode } from 'react'

import { MONEY_PATTERN } from '../lib/format'

const looks = {
  primary: 'bg-brand text-on-brand hover:opacity-90 active:opacity-80',
  plain: 'border border-line bg-surface text-ink hover:bg-sunk active:bg-sunk',
  quiet: 'text-quiet hover:bg-sunk hover:text-ink',
  danger: 'text-danger hover:bg-sunk',
}

type ButtonProps = ComponentProps<'button'> & { look?: keyof typeof looks; busy?: boolean; keys?: string }

/** Every button is at least 44 px tall. `busy` keeps its width and stops a second press. */
export function Button({ look = 'plain', busy, keys, className = '', children, disabled, ...rest }: ButtonProps) {
  return (
    <button
      type="button"
      {...rest}
      disabled={disabled || busy}
      aria-busy={busy || undefined}
      className={`inline-flex min-h-11 items-center justify-center gap-2 rounded-lg px-4 font-medium whitespace-nowrap transition-[background-color,opacity] duration-100 disabled:cursor-not-allowed disabled:bg-sunk disabled:text-quiet disabled:opacity-100 ${looks[look]} ${className}`}
    >
      {children}
      {keys && <Key>{keys}</Key>}
    </button>
  )
}

export function Key({ children }: { children: ReactNode }) {
  return (
    <kbd className="hidden rounded border border-current/35 px-1.5 font-sans text-xs leading-5 font-normal lg:inline">
      {children}
    </kbd>
  )
}

type FieldProps = ComponentProps<'input'> & {
  label: string
  note?: ReactNode
  problem?: string | undefined
  /** What to say when the browser finds the box empty or malformed, in place of its own bubble. */
  needs?: string
  big?: boolean
}

export function Field({ label, note, needs, big, className = '', id: suppliedId, onChange, ...rest }: FieldProps) {
  const fallback = useId()
  const id = suppliedId ?? fallback
  const [wrong, setWrong] = useState(false)
  // A decimal field is a price unless it brings its own pattern.
  const decimal = rest.inputMode === 'decimal' && !rest.pattern
  const problem = wrong ? (decimal ? 'Enter 12.50 or 1,250.00.' : needs) : rest.problem
  delete rest.problem
  // What a big field shows before anyone types is what it will send, so it looks like a value.
  const size = big
    ? 'h-14 text-2xl font-semibold num placeholder:text-ink'
    : 'h-11 placeholder:font-normal placeholder:text-quiet'
  return (
    <div className={className}>
      <label htmlFor={id} className="mb-1.5 block text-sm font-medium">
        {label}
      </label>
      <input
        {...(decimal && { pattern: MONEY_PATTERN.source, onFocus: (event) => event.currentTarget.select() })}
        {...rest}
        id={id}
        onChange={(event) => {
          setWrong(false)
          onChange?.(event)
        }}
        onInvalid={(event) => {
          if (!needs && !decimal) return
          event.preventDefault()
          setWrong(true)
          if (event.currentTarget.form?.querySelector('input:invalid') === event.currentTarget)
            event.currentTarget.focus()
        }}
        aria-invalid={problem ? true : undefined}
        aria-describedby={problem || note ? `${id}-note` : undefined}
        className={`w-full rounded-lg border bg-surface px-3 ${problem ? 'border-danger' : 'border-field'} ${size}`}
      />
      <Note id={`${id}-note`} problem={problem}>
        {note}
      </Note>
    </div>
  )
}

function Note({ id, problem, children }: { id: string; problem?: string | undefined; children: ReactNode }) {
  if (!problem && !children) return null
  return (
    <p
      id={id}
      className={`mt-1.5 text-sm ${problem ? 'text-danger' : 'text-quiet'}`}
      role={problem ? 'alert' : undefined}
    >
      {problem ?? children}
    </p>
  )
}

type ChoiceProps<T extends string> = {
  label: string
  value: T
  options: readonly { value: T; label: string }[]
  onChange: (value: T) => void
}

/** Two or three exclusive options, as radio buttons: arrow keys work and a screen reader says how many there are. */
export function Choice<T extends string>({ label, value, options, onChange }: ChoiceProps<T>) {
  const name = useId()
  return (
    <fieldset>
      <legend className="sr-only">{label}</legend>
      <div className="grid auto-cols-fr grid-flow-col gap-1 rounded-lg bg-sunk p-1">
        {options.map((option) => (
          <label
            key={option.value}
            className="grid min-h-11 cursor-pointer place-items-center rounded-md font-medium text-quiet has-checked:bg-surface has-checked:text-ink has-checked:inset-ring-2 has-checked:inset-ring-brand dark:has-checked:bg-tint has-focus-visible:outline-2 has-focus-visible:outline-brand"
          >
            <input
              type="radio"
              name={name}
              className="sr-only"
              checked={option.value === value}
              onChange={() => onChange(option.value)}
            />
            {option.label}
          </label>
        ))}
      </div>
    </fieldset>
  )
}
