import { useChallenge } from '../../components/shop/challenge'
import { useForm } from '@inertiajs/react'
import { Button, Choice, Field } from '@shopper/v2-webui/components/controls'
import { Onward, Part, Refusal, ShopFrame } from '../../components/shop/frame'
import { SlotPicker } from '../../components/shop/slots'
import { cedis, quantity } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { ShopCheckoutPage } from '../../../types/inertia'

const WAYS = [
  { value: 'pickup', label: 'Pick it up' },
  { value: 'delivery', label: 'Have it delivered' },
] as const

export default function ShopCheckout({ shop, attempt, quote, choices, profile }: ShopCheckoutPage) {
  const at = { shop: shop.slug }
  const open = choices.slots.filter((slot) => slot.open)
  const address = profile?.addresses[0]
  const check = useChallenge(shop.challenge, 'order')
  const form = useForm({
    fulfilment: choices.pickup ? 'pickup' : 'delivery',
    slot: open[0]?.start ?? '',
    name: profile?.name ?? '',
    phone: profile?.phone ?? '',
    email: profile?.email ?? '',
    line1: address?.line1 ?? '',
    area: address?.area ?? '',
    city: address?.city ?? '',
    landmark: address?.landmark ?? '',
  })
  const { data } = form
  const text = (name: 'name' | 'phone' | 'email' | 'line1' | 'area' | 'city' | 'landmark') => ({
    value: data[name],
    onChange: (event: { target: { value: string } }) => form.setData(name, event.target.value),
  })
  const delivered = data.fulfilment === 'delivery'
  const total = delivered ? quote.deliveredTotal : quote.total
  const closed = choices.paused
    ? 'Online ordering is paused at this branch. Your basket is kept; try again in a few minutes.'
    : !(choices.pickup || choices.delivery) || open.length === 0
      ? 'This branch is not taking online orders now. Your basket is kept.'
      : ''
  if (!quote.ready || closed)
    return (
      <ShopFrame shop={shop} title="Checkout">
        <div className="grid justify-items-start gap-4">
          <h1 className="text-2xl font-semibold tracking-tight">Checkout</h1>
          <Refusal />
          <p className="text-quiet">{closed || 'Your basket needs another look before you can order.'}</p>
          <Onward href={routes.shop.cart.url(at)}>Back to the basket</Onward>
        </div>
      </ShopFrame>
    )
  return (
    <ShopFrame shop={shop} title="Checkout">
      <h1 className="mb-5 text-2xl font-semibold tracking-tight">Checkout</h1>
      <form
        className="grid items-start gap-6 lg:grid-cols-[minmax(0,1fr)_22rem]"
        onSubmit={(event) => {
          event.preventDefault()
          const { line1, area, city, landmark, ...order } = data
          form.transform(() => ({
            ...order,
            key: attempt,
            total,
            address: delivered ? { line1, area, city, landmark } : null,
          }))
          form.post(routes.shop.orders.place.url(at), { ...check.options, preserveScroll: 'errors' })
        }}
      >
        <div className="grid gap-6">
          <Part title="How you get it">
            {choices.pickup && choices.delivery && (
              <Choice
                label="Pickup or delivery"
                value={data.fulfilment}
                options={WAYS}
                onChange={(way) => form.setData('fulfilment', way)}
              />
            )}
            <p className="text-quiet">
              {delivered ? `Delivered from ${shop.branch.name}.` : `Pick it up at ${shop.branch.name}.`}
            </p>
            {delivered && (
              <div className="grid gap-4 sm:grid-cols-2">
                {profile && profile.addresses.length > 0 && (
                  <div className="flex flex-wrap gap-2 sm:col-span-2">
                    {profile.addresses.map((item) => (
                      <Button
                        key={item.id}
                        onClick={() =>
                          form.setData({
                            ...data,
                            line1: item.line1 ?? '',
                            area: item.area ?? '',
                            city: item.city ?? '',
                            landmark: item.landmark ?? '',
                            phone: item.phone ?? data.phone,
                          })
                        }
                      >
                        Use {item.label}
                      </Button>
                    ))}
                  </div>
                )}
                <Field
                  label="Street or house"
                  needs="Type the street or house."
                  autoComplete="address-line1"
                  required
                  maxLength={120}
                  {...text('line1')}
                />
                <Field label="Area" needs="Type the area." required maxLength={80} {...text('area')} />
                <Field
                  label="Town or city"
                  needs="Type the town or city."
                  autoComplete="address-level2"
                  required
                  maxLength={80}
                  {...text('city')}
                />
                <Field label="Landmark (optional)" maxLength={120} {...text('landmark')} />
              </div>
            )}
          </Part>
          <Part title="When">
            <SlotPicker slots={choices.slots} value={data.slot} onChange={(slot) => form.setData('slot', slot)} />
          </Part>
          <Part title="Who it is for">
            <Field
              label="Your name"
              needs="Type your name."
              autoComplete="name"
              required
              maxLength={80}
              {...text('name')}
            />
            <Field
              label="Phone"
              needs="Type your phone number."
              type="tel"
              autoComplete="tel"
              required
              note="So the shop can reach you about this order."
              {...text('phone')}
            />
            <Field
              label="Email (optional)"
              needs="Check the email address."
              type="email"
              autoComplete="email"
              maxLength={120}
              {...text('email')}
            />
          </Part>
        </div>
        <section
          aria-label="Your order"
          className="grid gap-4 rounded-xl border border-line bg-surface p-5 lg:sticky lg:top-22"
        >
          <h2 className="text-lg font-semibold">Your order</h2>
          <ul className="grid gap-2">
            {quote.lines.map((line) => (
              <Row key={line.productId} label={`${quantity(line.quantity)} × ${line.name}`} value={line.gross} />
            ))}
            {delivered && <Row label="Delivery" value={quote.deliveryFee ?? 0} />}
          </ul>
          <p className="flex items-baseline justify-between gap-4 border-t border-line pt-4 text-lg font-semibold">
            Total
            <span role="status" className="num text-2xl">
              {cedis(total)}
            </span>
          </p>
          <Refusal />
          {check.widget}
          <Button type="submit" look="primary" disabled={check.waiting} busy={form.processing} className="h-12">
            {form.processing ? 'Placing your order…' : 'Place order'}
          </Button>
          <p className="text-sm text-quiet">Nothing is paid yet. The shop keeps these for you for 30 minutes.</p>
        </section>
      </form>
    </ShopFrame>
  )
}

function Row({ label, value }: { label: string; value: number }) {
  return (
    <li className="flex justify-between gap-4">
      <span className="min-w-0">{label}</span>
      <span className="num shrink-0">{cedis(value)}</span>
    </li>
  )
}
