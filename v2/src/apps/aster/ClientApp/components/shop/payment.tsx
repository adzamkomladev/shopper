import { Link, useForm } from '@inertiajs/react'
import type { ShopOrderPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { Button, Choice, Field } from '@shopper/v2-webui/components/controls'

const action = 'grid min-h-12 place-items-center rounded-lg bg-brand px-4 font-medium text-on-brand hover:opacity-90'
const kinds = [
  { value: 'card', label: 'Card' },
  { value: 'momo', label: 'Mobile money' },
]
const networks = [
  { value: 'mtn', label: 'MTN' },
  { value: 'telecel', label: 'Telecel' },
  { value: 'at', label: 'AT' },
]

/** What the buyer is told about a refund. "Sent" is only ever said once the provider has confirmed it. */
const REFUNDS: Record<string, string> = {
  processed: 'Refund sent.',
  pending: 'A refund is due. We’ll update this page when it’s confirmed.',
  requested: 'A refund is due. We’ve requested it and are waiting for your payment provider to confirm.',
  failed: 'A refund is due. The transfer failed. Contact the shop for help.',
}

export function Payment({
  shop,
  id,
  secret,
  order,
  canPayByCard,
  canPayByWallet,
  payment,
}: ShopOrderPage & { secret: string }) {
  const methods = kinds.filter((kind) => (kind.value === 'card' ? canPayByCard : canPayByWallet))
  const form = useForm({
    key: secret,
    method: canPayByCard ? 'card' : 'momo',
    network: 'mtn',
    phone: '',
    replace: null as string | null,
  })
  const replace = payment?.status === 'pending' || payment?.status === 'otp' ? form.data.replace : null
  const args = { shop: shop.slug, id }
  const code = useForm({ key: secret, code: '' })
  if (order.receiptNumber || payment?.refund)
    return (
      <>
        {payment?.refund && (
          <p role="status">
            {REFUNDS[payment.refund] ??
              (order.status === 'paid'
                ? 'An extra payment arrived. A refund is due.'
                : 'A refund is due for this order.')}
          </p>
        )}
        {order.receiptNumber && (
          <a className={action} href={routes.shop.orders.receipt.url(args, { query: { t: secret } })}>
            Download receipt
          </a>
        )}
      </>
    )
  if (order.status !== 'placed') return null
  const check = payment && (payment.status === 'pending' || payment.status === 'otp') && (
    <Link
      className="grid min-h-11 place-items-center font-medium text-brand"
      href={routes.shop.order.url(args, { query: { t: secret, reference: payment.id } })}
    >
      Check payment
    </Link>
  )
  if (payment?.status === 'otp' && replace !== payment.id)
    return (
      <form
        className="grid gap-3"
        onSubmit={(event) => {
          event.preventDefault()
          code.transform((data) => ({ ...data, payment: payment.id }))
          code.post(routes.shop.orders.code.url(args), { onFinish: () => code.reset('code') })
        }}
      >
        <Field
          label="Code from your mobile network"
          autoComplete="one-time-code"
          inputMode="numeric"
          value={code.data.code}
          onChange={(event) => code.setData('code', event.target.value)}
          required
          minLength={4}
          maxLength={10}
          pattern="[0-9]{4,10}"
        />
        <p className="text-sm text-quiet">Never enter your wallet PIN here.</p>
        <Button type="submit" look="primary" busy={code.processing}>
          Confirm code
        </Button>
        {check}
        {methods.length > 0 && (
          <Button type="button" onClick={() => form.setData('replace', payment.id)}>
            Change payment
          </Button>
        )}
      </form>
    )
  if (payment?.status === 'pending' && replace !== payment.id)
    return (
      <>
        {payment.method === 'momo' && <p role="status">Approve the request on your phone.</p>}
        {payment.link && (
          <a className={action} href={payment.link}>
            Pay with Paystack
          </a>
        )}
        <p className="text-sm text-quiet">Already paid? Check the payment before trying again.</p>
        {check}
        {methods.length > 0 && <Button onClick={() => form.setData('replace', payment.id)}>Change payment</Button>}
      </>
    )
  if (!methods.length)
    return <p role="status">Online payments are unavailable. Contact the shop before the hold ends.</p>
  return (
    <form
      className="grid gap-3"
      onSubmit={(event) => {
        event.preventDefault()
        form.transform((data) => ({ ...data, replace }))
        form.post(routes.shop.orders.pay.url(args), { onSuccess: () => form.reset() })
      }}
    >
      {payment?.status === 'failed' && <p role="alert">The payment failed. Choose how to try again.</p>}
      {replace && (
        <p role="status" className="text-sm text-quiet">
          Only change payment if you haven’t paid yet. Leave the first request unapproved.
        </p>
      )}
      <Choice
        label="Pay by"
        value={form.data.method}
        options={methods}
        onChange={(value) => form.setData('method', value)}
      />
      {form.data.method === 'momo' && (
        <>
          <Choice
            label="Network"
            value={form.data.network}
            options={networks}
            onChange={(value) => form.setData('network', value)}
          />
          <Field
            label="Mobile money number"
            id="wallet-phone"
            autoComplete="tel-national"
            type="tel"
            note="Leave blank to use the number on this order."
            value={form.data.phone}
            onChange={(event) => form.setData('phone', event.target.value)}
          />
        </>
      )}
      <Button look="primary" type="submit" busy={form.processing}>
        {form.processing ? 'Starting payment…' : 'Continue to payment'}
      </Button>
      {check}
      {replace && (
        <Button disabled={form.processing} onClick={() => form.reset()}>
          Keep current payment
        </Button>
      )}
    </form>
  )
}
