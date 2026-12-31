import { useForm } from '@inertiajs/react'
import { useState, type FormEvent } from 'react'
import { routes } from '../../types/routes'
import type { Customer } from '../../types/inertia'
import { Button, Choice, Field } from '@shopper/v2-webui/components/controls'

const KINDS = [
  { value: 'individual', label: 'Person' },
  { value: 'business', label: 'Business' },
] as const

type Props = {
  customer?: Pick<Customer, 'id' | 'name' | 'phone' | 'kind' | 'businessName' | 'tin'>
  invoice?: boolean
  name?: string
  /** Where a new customer is sent, when not to the customer list. */
  at?: { url: string; method: 'post' | 'put' }
  onDone: () => void
  onCancel: () => void
}

/** Adds a customer, or edits one. The id is made here, so a form sent twice adds one customer. */
export function CustomerForm({ customer, name = '', at, invoice = false, onDone, onCancel }: Props) {
  const [id] = useState(() => customer?.id ?? uuidv7())
  const phoneTyped = /^[\d\s+-]{3,}$/.test(name)
  const form = useForm({
    id,
    name: customer?.name ?? (phoneTyped ? '' : name),
    phone: customer?.phone ?? (phoneTyped ? name : ''),
    kind: (customer?.kind ?? (invoice ? 'business' : 'individual')) as 'individual' | 'business',
    businessName: customer?.businessName ?? '',
    tin: customer?.tin ?? '',
  })
  const problem = (form.errors as Record<string, string>)['form']
  const business = form.data.kind === 'business'
  const about = (word: RegExp) => (problem && word.test(problem) ? problem : undefined)
  const placed = about(/phone|TIN|business name|customer.s name/)

  const save = (event: FormEvent) => {
    event.preventDefault()
    form.transform((data) => ({ ...data, businessName: business ? data.businessName : null }))
    form.submit(at ?? (customer ? routes.customers.edit(id) : routes.customers.add()), {
      preserveScroll: true,
      preserveState: true,
      onSuccess: onDone,
    })
  }
  return (
    <form onSubmit={save} className="grid gap-4 p-4 lg:p-6">
      <Choice
        label="Kind of customer"
        value={form.data.kind}
        options={KINDS}
        onChange={(k) => form.setData('kind', k)}
      />
      {business && (
        <Field
          id="business"
          label="Business name"
          autoFocus
          autoComplete="off"
          required
          maxLength={200}
          needs="Enter the business name."
          problem={about(/business name/)}
          value={form.data.businessName}
          onChange={(event) => form.setData('businessName', event.target.value)}
        />
      )}
      <Field
        id="name"
        label={business ? 'Contact person' : 'Name'}
        autoFocus={!business && !form.data.name}
        autoComplete="off"
        required
        maxLength={200}
        needs="Enter their name."
        problem={about(/customer.s name/)}
        value={form.data.name}
        onChange={(event) => form.setData('name', event.target.value)}
      />
      <Field
        id="phone"
        label="Phone"
        type="tel"
        autoFocus={!business && !!form.data.name && !form.data.phone}
        autoComplete="off"
        required
        needs="Enter a Ghana phone number, for example 024 123 4567."
        problem={about(/phone/)}
        value={form.data.phone}
        onChange={(event) => form.setData('phone', event.target.value)}
      />
      <Field
        id="tin"
        label={invoice ? 'TIN or Ghana Card number' : 'TIN or Ghana Card number (optional)'}
        required={invoice}
        needs="Enter a TIN for the invoice."
        autoFocus={invoice && !!customer && !customer.tin}
        autoComplete="off"
        note="Needed for a VAT invoice in their name."
        problem={about(/TIN/)}
        value={form.data.tin}
        onChange={(event) => form.setData('tin', event.target.value)}
      />
      {problem && !placed && (
        <p role="alert" className="text-sm text-danger">
          {problem}
        </p>
      )}
      <div className="mt-1 grid grid-cols-[1fr_auto] gap-2">
        <Button type="submit" look="primary" busy={form.processing}>
          {customer ? 'Save changes' : 'Add customer'}
        </Button>
        <Button look="quiet" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  )
}

/** Ids are ordered by the moment they are made, as everywhere in Shopper. */
export function uuidv7() {
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  const now = Date.now()
  for (let i = 0; i < 6; i++) bytes[i] = Math.floor(now / 2 ** (40 - i * 8)) % 256
  bytes[6] = (bytes[6] & 0x0f) | 0x70
  bytes[8] = (bytes[8] & 0x3f) | 0x80
  const hex = [...bytes].map((byte) => byte.toString(16).padStart(2, '0')).join('')
  return hex.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5')
}
