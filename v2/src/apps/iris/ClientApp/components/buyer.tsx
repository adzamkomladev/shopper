import { UserPlus, X } from 'lucide-react'
import { routes } from '../../types/routes'
import type { BasketCustomer as Person, CheckoutRights, CustomerRow } from '../../types/inertia'
import { amount } from '@shopper/v2-webui/lib/format'
import { shortReference } from '../lib/twins'
import { Button, Key } from '@shopper/v2-webui/components/controls'
import { CustomerForm } from './customer-form'
import { Find } from './basket-customer'

export type Finding = 'find' | 'add' | 'invoice' | 'newInvoice' | 'edit' | 'tax' | CustomerRow | null

export type BuyerProps = {
  customer: Person | null
  people: CustomerRow[]
  who: string
  may: CheckoutRights
  finding: Finding
  onFinding: (next: Finding) => void
  onAttach: (id: string | null) => void
}

export function BasketCustomer({ customer, people, who, may, finding, onFinding, onAttach }: BuyerProps) {
  const close = () => onFinding(null)
  const missing = finding && typeof finding === 'object' ? finding : null
  const editing = missing ? { ...missing, tin: null } : customer?.editable
  if (editing && (missing || finding === 'edit' || finding === 'tax'))
    return (
      <CustomerForm
        customer={editing}
        invoice={finding !== 'edit'}
        at={routes.checkout.customer.edit(editing.id)}
        onDone={() => {
          if (missing) onAttach(missing.id)
          close()
        }}
        onCancel={close}
      />
    )
  if (customer) return <Attached customer={customer} onEdit={() => onFinding('edit')} onRemove={() => onAttach(null)} />
  if (!may.findCustomers) return null
  if (finding) return <Find {...{ people, who, may, finding, onFinding, onAttach }} />
  return (
    <div className="flex flex-wrap gap-1 p-2 pb-0 lg:mx-2">
      <Button look="quiet" className="px-2 text-ink" onClick={() => onFinding('find')}>
        <UserPlus size={18} aria-hidden /> Add the customer <Key>Alt+U</Key>
      </Button>
      <Button look="quiet" className="px-2 text-ink" onClick={() => onFinding('invoice')}>
        Invoice <Key>Alt+I</Key>
      </Button>
    </div>
  )
}

function Attached({ customer, onEdit, onRemove }: { customer: Person; onEdit: () => void; onRemove: () => void }) {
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
      {customer.editable && (
        <Button look="quiet" className="px-2" onClick={onEdit} aria-label={`Edit ${customer.name}`}>
          Edit
        </Button>
      )}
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
