import { Minus, Plus, X } from 'lucide-react'
import { useArrivals } from '../lib/arrivals'
import { amount, quantity } from '../lib/format'
import type { BasketLine } from '../../types/inertia'

type Props = {
  lines: BasketLine[]
  current: string | undefined
  onPick: (id: string) => void
  onChange: (id: string, quantity: string) => void
  onRemove: (id: string) => void
}

export function BasketLines({ lines, current, onPick, onChange, onRemove }: Props) {
  const mark = useArrivals(lines.map((line) => line.id))
  if (lines.length === 0)
    return (
      <div className="grid min-h-0 flex-1 content-center justify-items-center gap-1 p-6 text-center">
        <p className="text-lg font-medium">Ready for the next customer</p>
        <p className="text-quiet">Scan the first item, or type its name.</p>
      </div>
    )
  return (
    <ol className="min-h-0 flex-1 overflow-y-auto">
      {lines.map((line) => (
        <Line
          key={line.id}
          line={line}
          chosen={line.id === current}
          mark={mark(line.id)}
          onPick={() => onPick(line.id)}
          onChange={(value) => onChange(line.id, value)}
          onRemove={() => onRemove(line.id)}
        />
      ))}
    </ol>
  )
}

type LineProps = {
  line: BasketLine
  chosen: boolean
  mark: string
  onPick: () => void
  onChange: (quantity: string) => void
  onRemove: () => void
}

/** Brings the chosen line into view: a new scan is always visible, however long the basket. */
const reveal = (row: HTMLLIElement | null) => row?.scrollIntoView({ block: 'nearest' })

function Line({ line, chosen, mark, onPick, onChange, onRemove }: LineProps) {
  return (
    <li
      ref={chosen ? reveal : undefined}
      aria-current={chosen || undefined}
      onFocus={onPick}
      onPointerDown={onPick}
      className={`grid grid-cols-[minmax(0,1fr)_auto_auto] items-center gap-x-3 gap-y-1.5 border-b border-line py-2 pr-1 pl-4 aria-[current=true]:bg-tint sm:grid-cols-[minmax(0,1fr)_auto_7rem_auto] lg:min-h-17 lg:pr-3 lg:pl-6 ${mark}`}
    >
      <div className="min-w-0 max-sm:col-span-2">
        <p className="truncate text-lg leading-snug font-medium">{line.name}</p>
        {line.problem ? (
          <p className="text-sm text-danger">{line.problem} Remove it to continue.</p>
        ) : (
          <p className="num text-sm text-quiet">
            {amount(line.unitPrice)} {line.unit === 'each' ? 'each' : `per ${line.unit}`}
            {line.discount > 0 && `, ${amount(line.discount)} off`}
          </p>
        )}
      </div>
      <Stepper line={line} onChange={onChange} />
      <p className="num text-right text-lg font-semibold max-sm:col-start-2 max-sm:row-start-2 max-sm:pr-2">
        {line.problem ? '—' : amount(line.total)}
      </p>
      <button
        type="button"
        aria-label={`Remove ${line.name}`}
        onClick={onRemove}
        className="grid size-11 place-items-center rounded-lg text-quiet hover:bg-sunk hover:text-danger max-sm:col-start-3 max-sm:row-start-1"
      >
        <X size={18} aria-hidden />
      </button>
    </li>
  )
}

const step = 'grid size-11 place-items-center rounded-lg text-quiet hover:bg-sunk hover:text-ink disabled:opacity-30'

function Stepper({ line, onChange }: { line: BasketLine; onChange: (quantity: string) => void }) {
  const whole = line.unit === 'each'
  const set = (thousandths: number) => onChange(quantity(thousandths))
  return (
    <div className={`flex items-center max-sm:col-start-1 max-sm:row-start-2 ${whole ? 'max-sm:-ml-3' : ''}`}>
      {!whole && <span className="w-11 max-sm:hidden" />}
      {whole && (
        <button
          type="button"
          className={step}
          aria-label={`One less ${line.name}`}
          disabled={line.quantity <= 1000}
          onClick={() => set(line.quantity - 1000)}
        >
          <Minus size={16} aria-hidden />
        </button>
      )}
      <input
        key={line.quantity}
        id={`quantity-${line.id}`}
        aria-label={`Quantity of ${line.name}`}
        inputMode={whole ? 'numeric' : 'decimal'}
        autoComplete="off"
        defaultValue={quantity(line.quantity)}
        onFocus={(event) => event.target.select()}
        onKeyDown={(event) => event.key === 'Enter' && event.currentTarget.blur()}
        onBlur={(event) => {
          const typed = event.target.value.trim()
          if (typed && typed !== quantity(line.quantity)) onChange(typed)
          else event.target.value = quantity(line.quantity)
        }}
        className="num h-11 w-16 rounded-lg border border-field bg-surface text-center text-lg font-semibold"
      />
      {whole ? (
        <button
          type="button"
          className={step}
          aria-label={`One more ${line.name}`}
          onClick={() => set(line.quantity + 1000)}
        >
          <Plus size={16} aria-hidden />
        </button>
      ) : (
        <span className="w-11 pl-2 text-quiet">{line.unit}</span>
      )}
    </div>
  )
}
