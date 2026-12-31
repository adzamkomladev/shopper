import { Link, router } from '@inertiajs/react'
import { Photo } from './photo'
import { Check, Plus } from 'lucide-react'
import { useState } from 'react'
import { cedis } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { StoreProduct } from '../../../types/inertia'

/** A single item's price reads alone; a measured one says what it is for. */
export const per = (unit: string) => (unit === 'each' ? '' : ` per ${unit}`)

export function ProductTile({ shop, product }: { shop: string; product: StoreProduct }) {
  const [state, setState] = useState<'idle' | 'busy' | 'added'>('idle')
  const add = () => {
    setState('busy')
    router.post(
      routes.shop.cart.add.url({ shop }),
      { product: product.id, quantity: '1' },
      {
        preserveScroll: true,
        preserveState: true,
        onSuccess: () => setState('added'),
        onError: () => setState('idle'),
        onFinish: () => setState((now) => (now === 'busy' ? 'idle' : now)),
      },
    )
  }
  const Icon = state === 'added' ? Check : Plus
  return (
    <li className="grid grid-rows-[1fr_auto] rounded-xl border border-line bg-surface">
      <Link
        href={routes.shop.product.url({ shop, id: product.id })}
        className="grid content-start gap-3 rounded-t-xl p-4 pb-2 hover:bg-sunk"
      >
        <Photo shop={shop} id={product.image} />
        <span className="line-clamp-2 min-h-[2lh] font-medium text-pretty">{product.name}</span>
      </Link>
      <div className="flex items-center justify-between gap-2 p-4 pt-0">
        <span className="num font-semibold">
          {cedis(product.price)}
          <span className="block text-sm font-normal text-quiet">{per(product.unit)}</span>
        </span>
        <button
          type="button"
          onClick={add}
          disabled={state === 'busy'}
          aria-label={`Add ${product.name} to the basket`}
          className="grid size-11 shrink-0 place-items-center rounded-lg bg-brand text-on-brand hover:opacity-90 disabled:bg-sunk disabled:text-quiet"
        >
          <Icon size={20} aria-hidden />
        </button>
        <span role="status" className="sr-only">
          {state === 'added' && `${product.name} is in the basket`}
        </span>
      </div>
    </li>
  )
}
