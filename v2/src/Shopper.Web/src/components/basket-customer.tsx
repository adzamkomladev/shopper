import { router } from '@inertiajs/react'
import { UserPlus, X } from 'lucide-react'
import { useId, useRef, useState, type KeyboardEvent } from 'react'
import { amount } from '../lib/format'
import type { BasketCustomer as Person, CheckoutRights, CustomerRow } from '../../types/inertia'
import { routes } from '../../types/routes'
import { reference, shortReference } from '../lib/twins'
import { Button, Key } from './controls'
import { CustomerForm } from './customer-form'

/** Looking for the customer, or typing in a new one. */
export type Finding = 'find' | 'add' | null

type Props = {
  customer: Person | null
  people: CustomerRow[]
  who: string
  may: CheckoutRights
  finding: Finding
  onFinding: (next: Finding) => void
  onAttach: (id: string | null) => void
}

/** Whose sale it is. Found by phone or name, or added on the spot, without leaving the sale. */
export function BasketCustomer({ customer, people, who, may, finding, onFinding, onAttach }: Props) {
  if (customer) return <Attached customer={customer} onRemove={() => onAttach(null)} />
  if (!may.findCustomers) return null
  if (finding) return <Find {...{ people, who, may, finding, onFinding, onAttach }} />
  return (
    <Button
      look="quiet"
      className="m-2 mb-0 justify-start text-ink lg:mx-4 lg:mt-4 lg:px-2"
      onClick={() => onFinding('find')}
    >
      <UserPlus size={18} aria-hidden /> Add the customer <Key>Alt+U</Key>
    </Button>
  )
}

function Attached({ customer, onRemove }: { customer: Person; onRemove: () => void }) {
  const spend = [
    customer.available !== null && `${amount(customer.available)} on account`,
    customer.usablePoints > 0 && `${customer.points.toLocaleString('en-GH')} points`,
  ].filter(Boolean)
  return (
    <div className="flex items-start gap-3 border-b border-line py-3 pr-2 pl-4 lg:pl-6">
      <div className="min-w-0 flex-1">
        <p className="truncate font-semibold">{customer.name}</p>
        <p className="num text-sm text-quiet">
          {customer.phone}
          {customer.twin && ` · ${shortReference(customer.id)}`}
        </p>
        {spend.length > 0 && <p className="num text-sm text-quiet">Can spend {spend.join(' and ')}</p>}
      </div>
      <button
        type="button"
        aria-label={`Take ${customer.name} off this sale`}
        onClick={onRemove}
        className="grid size-11 shrink-0 place-items-center rounded-lg text-quiet hover:bg-sunk hover:text-danger"
      >
        <X size={18} aria-hidden />
      </button>
    </div>
  )
}

type FindProps = Omit<Props, 'customer'>

function Find({ people, who, may, finding, onFinding, onAttach }: FindProps) {
  const [text, setText] = useState('')
  const box = useId()
  const onClose = () => onFinding(null)
  const typing = useRef<ReturnType<typeof setTimeout>>(undefined)
  const wanted = text.trim()
  const found = wanted !== '' && who === wanted ? people : []
  const pick = (id: string) => {
    onAttach(id)
    onClose()
  }
  const search = (next: string) => {
    setText(next)
    clearTimeout(typing.current)
    if (next.trim())
      typing.current = setTimeout(
        () =>
          router.reload({ only: ['who', 'people'], data: { who: next.trim() }, replace: true, showProgress: false }),
        180,
      )
  }
  const press = (event: KeyboardEvent<HTMLElement>) => {
    const step = { ArrowDown: 1, ArrowUp: -1 }[event.key]
    if (event.key === 'Escape') onClose()
    else if (step) {
      const stops = [...event.currentTarget.querySelectorAll<HTMLElement>('input, [data-row]')]
      stops[stops.indexOf(document.activeElement as HTMLElement) + step]?.focus()
    } else if (event.key === 'Enter' && event.target instanceof HTMLInputElement && found[0]) {
      // One match is attached. Of several, Enter only goes to the first: the next Enter is a choice they can see.
      if (found.length === 1) pick(found[0].id)
      else event.currentTarget.querySelector<HTMLElement>('[data-row]')?.focus()
    } else return
    event.preventDefault()
  }
  if (finding === 'add')
    return (
      <div className="border-b border-line">
        <CustomerForm
          name={wanted}
          at={routes.checkout.customer.add()}
          onDone={onClose}
          onCancel={() => onFinding('find')}
        />
      </div>
    )
  return (
    <section aria-label="Find the customer" onKeyDown={press} className="border-b border-line p-4 lg:px-6">
      <label htmlFor={box} className="mb-1.5 block text-sm font-medium">
        Customer’s phone or name
      </label>
      <div className="flex gap-2">
        <input
          id={box}
          autoFocus
          autoComplete="off"
          value={text}
          onChange={(event) => search(event.target.value)}
          className="h-11 min-w-0 flex-1 rounded-lg border border-field bg-surface px-3"
        />
        <Button look="quiet" onClick={onClose}>
          Cancel
        </Button>
      </div>
      <ul className="-mx-2 mt-2 grid gap-0.5">
        {found.map((person) => (
          <li key={person.id}>
            <button
              type="button"
              data-row
              onClick={() => pick(person.id)}
              className={`grid min-h-13 w-full grid-cols-[minmax(0,1fr)_auto] items-center gap-3 rounded-lg px-2 py-1 text-left hover:bg-sunk focus-visible:bg-tint ${found.length === 1 ? 'bg-tint' : ''}`}
            >
              <span className="min-w-0">
                <span className="block truncate font-medium">{person.businessName ?? person.name}</span>
                <span className="num block truncate text-sm text-quiet">
                  {[person.phone, person.businessName && person.name, reference(person, found)]
                    .filter(Boolean)
                    .join(' · ')}
                </span>
              </span>
              {found.length === 1 && <Key>Enter</Key>}
            </button>
          </li>
        ))}
      </ul>
      {wanted !== '' && who === wanted && (
        <div className="mt-1 grid gap-2">
          {found.length > 1 && (
            <p className="hidden text-sm text-quiet lg:block">
              <Key>↓</Key> then <Key>Enter</Key> to choose one
            </p>
          )}
          {found.length === 0 && <p className="text-quiet">Nobody matches “{wanted}”.</p>}
          {may.addCustomers && (
            <Button data-row onClick={() => onFinding('add')}>
              <UserPlus size={18} aria-hidden /> Add a new customer
            </Button>
          )}
        </div>
      )}
    </section>
  )
}
