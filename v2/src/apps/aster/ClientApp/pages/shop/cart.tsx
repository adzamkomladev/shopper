import { Link, router } from '@inertiajs/react'
import { Trash2 } from 'lucide-react'
import { Onward, Refusal, ShopFrame } from '../../components/shop/frame'
import { per } from '../../components/shop/tile'
import { Stepper } from '@shopper/v2-webui/components/stepper'
import { cedis } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { ShopCartPage, StoreLine } from '../../../types/inertia'

export default function ShopCart({ shop, quote }: ShopCartPage) {
  const at = { shop: shop.slug }
  const set = (product: string, quantity: string) =>
    router.put(routes.shop.cart.set.url({ ...at, product }), { quantity }, { preserveScroll: true })
  return (
    <ShopFrame shop={shop} title="Basket" mayMove>
      <h1 className="mb-5 text-2xl font-semibold tracking-tight">Basket</h1>
      {quote.lines.length === 0 ? (
        <div className="grid justify-items-start gap-4">
          <p className="text-quiet">Nothing in it yet.</p>
          <Onward href={routes.shop.url(at)}>See the products</Onward>
        </div>
      ) : (
        <div className="grid items-start gap-6 lg:grid-cols-[minmax(0,1fr)_22rem]">
          <div className="grid gap-4">
            <Refusal />
            <ul className="rounded-xl border border-line bg-surface">
              {quote.lines.map((line) => (
                <Line key={line.productId} line={line} shop={shop.slug} set={set} />
              ))}
            </ul>
          </div>
          <section aria-label="Total" className="grid gap-4 rounded-xl border border-line bg-surface p-5">
            <p className="flex items-baseline justify-between gap-4 text-lg font-semibold">
              Total
              <span role="status" className="num text-2xl">
                {cedis(quote.total)}
              </span>
            </p>
            {quote.ready ? (
              <Onward href={routes.shop.checkout.url(at)}>Checkout</Onward>
            ) : (
              <p className="text-danger">Change or remove the marked products to go on. They are not in the total.</p>
            )}
            <Link
              href={routes.shop.url(at)}
              className="inline-flex min-h-11 items-center justify-center rounded-lg font-medium text-quiet hover:bg-sunk hover:text-ink"
            >
              Keep shopping
            </Link>
          </section>
        </div>
      )}
    </ShopFrame>
  )
}

type LineProps = { line: StoreLine; shop: string; set: (product: string, quantity: string) => void }

function Line({ line, shop, set }: LineProps) {
  return (
    <li className="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-4 gap-y-2 border-b border-line p-4 last:border-b-0 sm:grid-cols-[minmax(0,1fr)_auto_7rem_auto]">
      <div className="min-w-0 max-sm:col-span-2">
        <Link
          href={routes.shop.product.url({ shop, id: line.productId })}
          className="inline-flex min-h-11 items-center font-medium hover:underline"
        >
          {line.name}
        </Link>
        {line.price > 0 && (
          <p className="num text-sm text-quiet">
            {cedis(line.price)}
            {per(line.unit)}
          </p>
        )}
        {line.problem && <p className="text-sm text-danger">{line.problem}</p>}
      </div>
      <Stepper id={`quantity-${line.productId}`} item={line} onChange={(quantity) => set(line.productId, quantity)} />
      <span className="num text-right font-semibold max-sm:col-start-2 max-sm:row-start-2">
        {line.problem ? '–' : cedis(line.gross)}
      </span>
      <button
        type="button"
        aria-label={`Remove ${line.name}`}
        onClick={() => set(line.productId, '0')}
        className="inline-flex size-11 items-center justify-center justify-self-end rounded-lg text-quiet hover:bg-sunk hover:text-danger max-sm:col-start-2"
      >
        <Trash2 size={18} aria-hidden />
      </button>
    </li>
  )
}
