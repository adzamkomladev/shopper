import { amount, quantity } from '@shopper/v2-webui/lib/format'
import type { RefundableLine } from '../../types/inertia'
import type { Taking } from '../pages/refunds'
import { Button } from '@shopper/v2-webui/components/controls'
import { Stepper } from '@shopper/v2-webui/components/stepper'

type Props = {
  lines: RefundableLine[]
  taking: Taking
  onTake: (next: Taking) => void
  error: string
  onInvalid: (problem: string) => void
}

const free = (line: RefundableLine) => line.left > 0 && !line.finalSale

/** What the receipt sold, with how much of each line is coming back. */
export function ReturnedLines({ lines, taking, onTake, error, onInvalid }: Props) {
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
                onChange={(text) => {
                  const value = thousandths(text)
                  if (value === null) return onInvalid('Enter a quantity of zero or more.')
                  if (value > line.left) return onInvalid(`Only ${quantity(line.left)} of ${line.name} can come back.`)
                  if (line.unit === 'each' && value % 1000 && value !== line.left)
                    return onInvalid(`${line.name} is sold whole. Return 1, 2, 3…`)
                  return onTake({ ...taking, [line.id]: value })
                }}
              />
            )}
          </li>
        ))}
      </ul>
      {Object.keys(all).length > 0 && (
        <div className="p-3 lg:px-6">
          {error && (
            <div role="alert" className="mb-2">
              <p className="mb-2 text-danger">{error}</p>
              <Button onClick={() => onTake(taking)}>Keep previous quantities</Button>
            </div>
          )}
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

function thousandths(text: string) {
  const match = /^(\d{1,9})(?:[.,](\d{0,3}))?$/.exec(text)
  return match ? Number(match[1]) * 1000 + Number((match[2] ?? '').padEnd(3, '0')) : null
}
