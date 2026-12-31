import { router } from '@inertiajs/react'
import { UserPlus } from 'lucide-react'
import { useId, useRef, useState, type KeyboardEvent } from 'react'
import type { CustomerRow } from '../../types/inertia'
import { routes } from '../../types/routes'
import { reference } from '../lib/twins'
import { Button, Key } from '@shopper/v2-webui/components/controls'
import { CustomerForm } from './customer-form'

import type { BuyerProps } from './buyer'

type FindProps = Omit<BuyerProps, 'customer'>

export function Find({ people, who, may, finding, onFinding, onAttach }: FindProps) {
  const [text, setText] = useState('')
  const box = useId()
  const onClose = () => onFinding(null)
  const typing = useRef<ReturnType<typeof setTimeout>>(undefined)
  const wanted = text.trim()
  const found = wanted !== '' && who === wanted ? people : []
  const invoice = finding === 'invoice' || finding === 'newInvoice'
  const pick = (person: CustomerRow) => {
    if (invoice && !person.hasTin) {
      if (may.addCustomers) onFinding(person)
      return
    }
    onAttach(person.id)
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
      if (found.length === 1) pick(found[0])
      else event.currentTarget.querySelector<HTMLElement>('[data-row]')?.focus()
    } else return
    event.preventDefault()
  }
  if (finding === 'add' || finding === 'newInvoice')
    return (
      <div className="border-b border-line">
        <CustomerForm
          name={wanted}
          invoice={invoice}
          at={routes.checkout.customer.add()}
          onDone={onClose}
          onCancel={() => onFinding(invoice ? 'invoice' : 'find')}
        />
      </div>
    )
  return (
    <section aria-label="Find the customer" onKeyDown={press} className="border-b border-line p-4 lg:px-6">
      {invoice && (
        <p className="mb-2 text-sm">
          Create invoice · Choose a customer with a TIN{may.addCustomers ? ' or add it now' : ''}.
        </p>
      )}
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
              disabled={invoice && !person.hasTin && !may.addCustomers}
              onClick={() => pick(person)}
              className={`grid min-h-13 w-full grid-cols-[minmax(0,1fr)_auto] items-center gap-3 rounded-lg px-2 py-1 text-left hover:bg-sunk focus-visible:bg-tint ${found.length === 1 ? 'bg-tint' : ''}`}
            >
              <span className="min-w-0">
                <span className="block truncate font-medium">{person.businessName ?? person.name}</span>
                <span className="num block truncate text-sm text-quiet">
                  {[
                    person.phone,
                    invoice && !person.hasTin && 'Needs TIN',
                    person.businessName && person.name,
                    reference(person, found),
                  ]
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
            <Button data-row onClick={() => onFinding(invoice ? 'newInvoice' : 'add')}>
              <UserPlus size={18} aria-hidden /> Add a new customer
            </Button>
          )}
        </div>
      )}
    </section>
  )
}
