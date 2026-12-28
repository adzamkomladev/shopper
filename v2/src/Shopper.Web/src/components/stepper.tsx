import { Minus, Plus } from 'lucide-react'
import { quantity } from '../lib/format'

const step = 'grid size-11 place-items-center rounded-lg text-quiet hover:bg-sunk hover:text-ink disabled:opacity-30'

type Props = {
  id: string
  item: { name: string; unit: string; quantity: number }
  /** The fewest there may be, in thousandths. */
  least?: number
  most?: number
  onChange: (quantity: string) => void
}

/** A quantity to type, with one less and one more beside it for things sold by the piece. */
export function Stepper({ id, item: line, least = 1000, most = Infinity, onChange }: Props) {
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
          disabled={line.quantity <= least}
          onClick={() => set(line.quantity - 1000)}
        >
          <Minus size={16} aria-hidden />
        </button>
      )}
      <input
        key={line.quantity}
        id={id}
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
          disabled={line.quantity >= most}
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
