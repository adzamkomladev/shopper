import { amount, when } from '../lib/format'
import type { ProductRow } from '../../types/inertia'

/** What a product costs now, and under it what it will cost and from when. The number is marked when it changes. */
export function PriceTag({ product }: { product: ProductRow }) {
  return (
    <span className="shrink-0 text-right">
      <span key={product.price} className="num block rounded font-semibold [animation:arrive_1.6s_ease-out]">
        {product.price === null ? <span className="text-danger">No price</span> : amount(product.price)}
        {product.unit !== 'each' && <span className="font-normal text-quiet"> /{product.unit}</span>}
      </span>
      {product.nextPrice !== null && product.nextFrom && (
        <span className="num block text-sm text-brand">
          {amount(product.nextPrice)} from {when(product.nextFrom)}
        </span>
      )}
    </span>
  )
}
