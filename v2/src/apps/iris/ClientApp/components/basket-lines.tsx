import { X } from 'lucide-react'
import { useArrivals } from '../lib/arrivals'
import { amount } from '@shopper/v2-webui/lib/format'
import type { BasketLine } from '../../types/inertia'
import { Stepper } from '@shopper/v2-webui/components/stepper'

type Props = {
  lines: BasketLine[]
  current: string | undefined
  onPick: (id: string) => void
  onChange: (id: string, quantity: string) => void
  onRemove: (id: string) => void
}

export function BasketLines({ lines, current, onPick, onChange, onRemove }: Props) {
  const mark = useArrivals(lines.map((line) => line.id))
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
      className={`grid grid-cols-[minmax(0,1fr)_auto_auto] items-center gap-x-3 gap-y-1.5 border-b border-line py-2 pr-1 pl-4 aria-[current=true]:bg-tint aria-[current=true]:shadow-[inset_4px_0_var(--brand)] sm:grid-cols-[minmax(0,1fr)_auto_7rem_auto] lg:min-h-17 lg:pr-3 lg:pl-6 ${mark}`}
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
      <Stepper id={`quantity-${line.id}`} item={line} onChange={onChange} />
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
