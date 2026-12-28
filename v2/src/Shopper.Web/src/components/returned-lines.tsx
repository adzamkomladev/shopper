import { amount, quantity } from '../lib/format'
import type { RefundableLine } from '../../types/inertia'
import type { Taking } from '../pages/refunds'
import { Button } from './controls'
import { Stepper } from './stepper'

type Props = { lines: RefundableLine[]; taking: Taking; onTake: (next: Taking) => void }

const free = (line: RefundableLine) => line.left > 0 && !line.finalSale

/** What the receipt sold, with how much of each line is coming back. */
export function ReturnedLines({ lines, taking, onTake }: Props) {
  const all = Object.fromEntries(lines.filter(free).map((line) => [line.id, line.left]))
  const whole = Object.entries(all).every(([id, left]) => taking[id] === left)
  return (
    <>
      <p
        aria-hidden
        className="flex h-9 items-center justify-between border-t border-line px-4 text-sm text-quiet lg:px-6"
      >
        <span>Product</span>
        <span className="w-38 text-center">Returning</span>
      </p>
      <ul className="border-t border-line">
        {lines.map((line) => (
          <li
            key={line.id}
            className={`grid min-h-17 grid-cols-[minmax(0,1fr)_auto] items-center gap-x-4 gap-y-1 border-b border-line px-4 py-2 lg:px-6 ${taking[line.id] ? 'bg-tint' : ''}`}
          >
            <div className="min-w-0">
              <p className="truncate text-lg leading-snug font-medium">{line.name}</p>
              <p className="num text-sm text-quiet">{describe(line)}</p>
            </div>
            {free(line) && (
              <Stepper
                id={`take-${line.id}`}
                item={{ name: `${line.name} coming back`, unit: line.unit, quantity: taking[line.id] ?? 0 }}
                least={0}
                most={line.left}
                onChange={(text) => onTake({ ...taking, [line.id]: thousandths(text, line.left) })}
              />
            )}
          </li>
        ))}
      </ul>
      {Object.keys(all).length > 0 && (
        <div className="p-3 lg:px-6">
          <Button onClick={() => onTake(whole ? {} : all)}>{whole ? 'Clear selection' : 'Select all items'}</Button>
        </div>
      )}
    </>
  )
}

function describe(line: RefundableLine) {
  const unit = line.unit === 'each' ? '' : ` ${line.unit}`
  const sold = `Sold ${quantity(line.sold)}${unit} for ${amount(line.gross)}`
  if (line.finalSale) return `${sold}, final sale`
  if (line.left === 0) return `${sold}, all returned`
  return line.left < line.sold ? `${sold}, ${quantity(line.left)}${unit} not yet returned` : sold
}

/** Never more than there is to give back: the box then shows the most, and nothing has to be refused. */
function thousandths(text: string, most: number) {
  const typed = Math.round(Number(text.replace(',', '.')) * 1000)
  return Number.isFinite(typed) ? Math.min(Math.max(typed, 0), most) : 0
}
