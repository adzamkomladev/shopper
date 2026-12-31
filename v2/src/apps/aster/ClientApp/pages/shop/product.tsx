import { Link, useForm } from '@inertiajs/react'
import { Photo } from '../../components/shop/photo'
import { ArrowLeft } from 'lucide-react'
import { Button } from '@shopper/v2-webui/components/controls'
import { Refusal, ShopFrame } from '../../components/shop/frame'
import { per } from '../../components/shop/tile'
import { Stepper } from '@shopper/v2-webui/components/stepper'
import { cedis } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { ShopProductPage } from '../../../types/inertia'

export default function ShopProduct({ shop, product }: ShopProductPage) {
  const form = useForm({ product: product.id, quantity: '1' })
  const back = product.categoryId
    ? routes.shop.category.url({ shop: shop.slug, id: product.categoryId })
    : routes.shop.url({ shop: shop.slug })
  // What someone types is checked by the server; until it reads as a number the box keeps the last one that did.
  const amount = Math.round(Number(form.data.quantity) * 1000) || 1000
  return (
    <ShopFrame shop={shop} title={product.name} mayMove>
      <Link href={back} className="mb-4 inline-flex min-h-11 items-center gap-2 font-medium text-quiet hover:text-ink">
        <ArrowLeft size={18} aria-hidden />
        {product.category ?? 'All products'}
      </Link>
      <div className="grid gap-6 md:grid-cols-2 lg:gap-10">
        <div className="grid aspect-square place-items-center rounded-2xl bg-tint max-md:aspect-video">
          <Photo shop={shop.slug} id={product.image} large />
        </div>
        <form
          className="grid content-start gap-5"
          onSubmit={(event) => {
            event.preventDefault()
            form.post(routes.shop.cart.add.url({ shop: shop.slug }), { preserveScroll: true })
          }}
        >
          <div className="grid gap-1">
            <h1 className="text-3xl font-semibold tracking-tight text-balance">{product.name}</h1>
            <p className="text-sm text-quiet">Code {product.sku}</p>
          </div>
          {product.price !== null && (
            <p className="num text-2xl font-semibold">
              {cedis(product.price)}
              <span className="text-base font-normal text-quiet">{per(product.unit)}</span>
            </p>
          )}
          <p className={product.available ? 'text-good' : 'text-danger'}>
            {product.available ? `In stock at ${shop.branch.name}` : `Not available at ${shop.branch.name} now`}
          </p>
          <Refusal />
          {product.available && (
            <div className="flex flex-wrap items-center gap-4">
              <Stepper
                id="quantity"
                item={{ name: product.name, unit: product.unit, quantity: amount }}
                onChange={(quantity) => form.setData('quantity', quantity)}
              />
              <Button type="submit" look="primary" busy={form.processing} className="h-12 flex-1">
                Add to basket
              </Button>
            </div>
          )}
          <p role="status" className="min-h-[1lh] text-good">
            {form.wasSuccessful && 'It is in your basket.'}
          </p>
        </form>
      </div>
    </ShopFrame>
  )
}
