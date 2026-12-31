import { useArrivals } from '../lib/arrivals'
import { amount, when } from '@shopper/v2-webui/lib/format'
import type { ProductRow } from '../../types/inertia'

/** What a product costs now, and under it what it will cost and from when. The number is marked when it changes. */
export function PriceTag({ product }: { product: ProductRow }) {
  const mark = useArrivals([String(product.price)])
  return (
    <span className="shrink-0 text-right">
      <span key={product.price} className={`num block rounded font-semibold ${mark(String(product.price))}`}>
        {product.price === null ? <span className="text-danger">No price</span> : amount(product.price)}
        <span className="inline-block w-8 pl-1 text-left font-normal text-quiet">
          {product.unit !== 'each' && `/${product.unit}`}
        </span>
      </span>
      {product.nextPrice !== null && product.nextFrom && (
        <span className="num block pr-8 text-sm text-brand">
          {amount(product.nextPrice)} from {when(product.nextFrom)}
        </span>
      )}
    </span>
  )
}
