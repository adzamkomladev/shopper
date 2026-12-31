import { router, usePoll } from '@inertiajs/react'
import { Review } from '../../components/shop/review'
import { Payment } from '../../components/shop/payment'
import { useState, useRef } from 'react'
import { Button } from '@shopper/v2-webui/components/controls'
import { Onward, Refusal, ShopFrame } from '../../components/shop/frame'
import { dayOf, slotOf } from '../../components/shop/slots'
import { cedis, quantity, time, when } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { OrderView, ShopOrderPage } from '../../../types/inertia'

const STEPS: Record<string, string> = {
  placed: 'Order placed',
  paid: 'Paid',
  accepted: 'Accepted by the shop',
  picking: 'Being packed',
  ready: 'Ready',
  out_for_delivery: 'On its way',
  completed: 'Completed',
  cancelled: 'Cancelled',
  expired: 'Not paid in time',
  // The shop reversed its books. That says nothing about money reaching the buyer, so it is never "Refunded".
  refunded: 'Order closed',
}
const ENDED = new Set(['completed', 'cancelled', 'expired', 'refunded'])

function help(order: OrderView) {
  if (order.status === 'placed') return `It is not paid yet. The shop keeps your items until ${time(order.heldUntil)}.`
  if (order.status === 'expired') return 'The time to pay ran out, so the items went back on sale.'
  if (order.status === 'cancelled') return 'The items went back on sale.'
  if (order.status === 'refunded') return 'The shop closed this order.'
  return ''
}

export default function ShopOrder(props: ShopOrderPage) {
  const { shop, id, secret, order } = props
  const waitingForPhone = props.payment?.method === 'momo' && props.payment.status === 'pending'
  // Only the provider confirming the refund lets the page say the money was sent.
  const sent = order.status === 'refunded' && props.payment?.refund === 'processed'
  const refunding = props.payment?.refund === 'pending' || props.payment?.refund === 'requested'
  const closed = order.status === 'cancelled' || order.status === 'expired'
  const open = !!props.payment && !props.payment.refund && ['pending', 'otp', 'expired'].includes(props.payment.status)
  const delivered = order.fulfilment === 'delivery'
  const where = order.address
  return (
    <ShopFrame shop={shop} title={`Order ${order.number}`}>
      {closed && open && <LastChecks />}
      {(!ENDED.has(order.status) || refunding) && (
        <Watch key={waitingForPhone ? 'prompt' : 'order'} delay={waitingForPhone ? 2000 : 10000} />
      )}
      <div className="grid items-start gap-6 lg:grid-cols-[minmax(0,1fr)_22rem]">
        <div className="grid gap-6">
          <div role="status" className="grid gap-1">
            <p className="num text-quiet">Order {order.number}</p>
            <h1 className="text-3xl font-semibold tracking-tight">
              {sent ? 'Refunded' : (STEPS[order.status] ?? order.status)}
            </h1>
            <p className="text-quiet">{help(order)}</p>
          </div>
          <Refusal />
          <section className="grid gap-3 rounded-xl border border-line bg-surface p-5">
            <h2 className="text-lg font-semibold">{delivered ? 'Delivery' : 'Pickup'}</h2>
            <p>
              {dayOf(order.slotStart)}, {slotOf({ start: order.slotStart, end: order.slotEnd })}
            </p>
            <p className="text-quiet">
              {where
                ? [where.line1, where.area, where.city, where.landmark].filter(Boolean).join(', ')
                : `${shop.name}, ${order.branch}`}
            </p>
            <p className="text-quiet">For {order.name}</p>
          </section>
          <section className="grid gap-3 rounded-xl border border-line bg-surface p-5">
            <h2 className="text-lg font-semibold">What happened</h2>
            <ol className="grid gap-2">
              {order.timeline.map((step) => (
                <li key={step.status} className="flex justify-between gap-4">
                  <span>{STEPS[step.status] ?? step.status}</span>
                  <time dateTime={step.at} className="num text-quiet">
                    {when(step.at)}
                  </time>
                </li>
              ))}
            </ol>
          </section>
        </div>
        <section aria-label="Items" className="grid gap-4 rounded-xl border border-line bg-surface p-5">
          <h2 className="text-lg font-semibold">Items</h2>
          <ul className="grid gap-2">
            {order.lines.map((line, index) => (
              <li key={index} className="flex justify-between gap-4">
                <span className="min-w-0">
                  {line.name !== 'Delivery' &&
                    `${quantity(line.quantity)}${line.unit === 'each' ? '' : ` ${line.unit}`} × `}
                  {line.name}
                </span>
                <span className="num shrink-0">{cedis(line.gross)}</span>
              </li>
            ))}
          </ul>
          <div className="grid gap-1 border-t border-line pt-4">
            <p className="flex items-baseline justify-between gap-4 text-lg font-semibold">
              Total <span className="num text-2xl">{cedis(order.total)}</span>
            </p>
            <p className="flex justify-between gap-4 text-sm text-quiet">
              VAT and levies in it <span className="num">{cedis(order.tax)}</span>
            </p>
            {order.receiptNumber && <p className="num text-sm text-quiet">Receipt {order.receiptNumber}</p>}
          </div>
          {secret && <Payment key={props.payment?.id} {...props} secret={secret} />}
          <Review {...props} />
          {secret && order.status === 'placed' && <Cancel open={open} shop={shop.slug} id={id} secret={secret} />}
          {ENDED.has(order.status) && <Onward href={routes.shop.url({ shop: shop.slug })}>Shop again</Onward>}
          <p className="text-sm text-quiet">
            Keep this link private. Anyone who has it can see your order
            {order.status === 'placed' ? ' and cancel it' : ''}.
          </p>
        </section>
      </div>
    </ShopFrame>
  )
}

/** Nobody is signed in, so there is no live channel to listen on: ask now and then until the order ends. */
function Watch({ delay }: { delay: number }) {
  usePoll(delay, { only: ['order', 'payment'] })
  return null
}

/** An already-sent wallet prompt may still succeed after cancellation. Check for a refund for five minutes. */
function LastChecks() {
  const checks = useRef(0)
  const { stop } = usePoll(10000, {
    only: ['order', 'payment'],
    onFinish: () => {
      if (++checks.current >= 30) stop()
    },
  })
  return null
}

function Cancel({ shop, id, secret, open }: { shop: string; id: string; secret: string; open: boolean }) {
  const [sure, setSure] = useState(false)
  const [busy, setBusy] = useState(false)
  return (
    <>
      <Button
        look="danger"
        busy={busy}
        onBlur={() => setSure(false)}
        onClick={() => {
          if (!sure) {
            setSure(true)
            return
          }
          setBusy(true)
          router.post(routes.shop.orders.cancel.url({ shop, id }), { key: secret }, { onFinish: () => setBusy(false) })
        }}
      >
        {sure ? 'Press again to cancel it' : 'Cancel order'}
      </Button>
      {sure && open && (
        <p role="alert">Do not approve the payment. If you have already paid, check the payment before cancelling.</p>
      )}
    </>
  )
}
