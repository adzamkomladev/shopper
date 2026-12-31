import { useForm } from '@inertiajs/react'
import { useState } from 'react'
import type { AddressForm, ShopProfile } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { Button, Field } from '@shopper/v2-webui/components/controls'

type Props = { shop: string; profile: ShopProfile }

export function Addresses({ shop, profile }: Props) {
  const [editing, edit] = useState<AddressForm | 'new' | null>(null)
  const [deleting, remove] = useState<string | null>(null)
  const deletion = useForm({})
  return (
    <>
      <h2 className="text-lg font-semibold">Delivery addresses</h2>
      {!editing && profile.addresses.length === 0 && (
        <p className="text-quiet">Save an address to fill in your next order.</p>
      )}
      {editing ? (
        <Editor shop={shop} profile={profile} address={editing === 'new' ? null : editing} close={() => edit(null)} />
      ) : (
        <>
          {profile.addresses.map((address) => (
            <div className="grid gap-1 border-t border-line pt-4 wrap-anywhere" key={address.id}>
              <strong className="font-medium">
                {address.label}
                {address.isDefault ? ' · Default' : ''}
              </strong>
              <p>{[address.line1, address.area, address.city, address.landmark].filter(Boolean).join(', ')}</p>
              <p className="num text-sm text-quiet">{address.phone}</p>
              <div className="mt-1 flex flex-wrap gap-2">
                <Button onClick={() => edit(address)} aria-label={`Edit ${address.label}`}>
                  Edit
                </Button>
                <Button
                  aria-label={`${deleting === address.id ? 'Confirm removal of' : 'Remove'} ${address.label}`}
                  look="danger"
                  busy={deletion.processing}
                  onBlur={() => remove(null)}
                  onClick={() => {
                    if (deleting !== address.id) {
                      remove(address.id)
                      return
                    }
                    deletion.post(routes.shop.account.remove.url({ shop, id: address.id! }), {
                      preserveScroll: true,
                      onFinish: () => remove(null),
                    })
                  }}
                >
                  {deleting === address.id ? 'Confirm removal' : 'Remove'}
                </Button>
              </div>
            </div>
          ))}
          <Button look="primary" onClick={() => edit('new')}>
            Add address
          </Button>
        </>
      )}
    </>
  )
}

function Editor({ shop, profile, address, close }: Props & { address: AddressForm | null; close: () => void }) {
  const form = useForm({
    id: address?.id ?? null,
    label: address?.label ?? '',
    line1: address?.line1 ?? '',
    area: address?.area ?? '',
    city: address?.city ?? '',
    landmark: address?.landmark ?? '',
    phone: address?.phone ?? profile.phone,
    isDefault: address?.isDefault ?? profile.addresses.length === 0,
  })
  const problem = (form.errors as Record<string, string>)['form']
  const field = (name: 'label' | 'line1' | 'area' | 'city' | 'landmark' | 'phone') => ({
    value: form.data[name],
    onChange: (event: { target: { value: string } }) => form.setData(name, event.target.value),
  })
  return (
    <form
      className="grid gap-3"
      onSubmit={(event) => {
        event.preventDefault()
        form.post(routes.shop.account.address.url({ shop }), { preserveScroll: true, onSuccess: close })
      }}
    >
      <Field label="Address name" maxLength={40} autoFocus required {...field('label')} />
      <Field label="Street or house" maxLength={120} required {...field('line1')} />
      <Field label="Area" maxLength={80} required {...field('area')} />
      <Field label="Town or city" maxLength={80} required {...field('city')} />
      <Field label="Landmark (optional)" maxLength={120} {...field('landmark')} />
      <Field label="Delivery phone" type="tel" required {...field('phone')} />
      {!address?.isDefault && profile.addresses.length > 0 && (
        <label className="flex min-h-11 items-center gap-3">
          <input
            className="size-5 accent-brand"
            type="checkbox"
            checked={form.data.isDefault}
            onChange={(event) => form.setData('isDefault', event.target.checked)}
          />
          Use as default
        </label>
      )}
      {problem && <p className="text-danger">{problem}</p>}
      <Button type="submit" look="primary" busy={form.processing}>
        Save address
      </Button>
      <Button onClick={close}>Cancel</Button>
    </form>
  )
}
