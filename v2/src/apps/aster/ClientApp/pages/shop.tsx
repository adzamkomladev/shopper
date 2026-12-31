import { Link, router } from '@inertiajs/react'
import { Search } from 'lucide-react'
import { useRef } from 'react'
import { Button } from '@shopper/v2-webui/components/controls'
import { Nothing } from '@shopper/v2-webui/components/search-list'
import { Refusal, ShopFrame } from '../components/shop/frame'
import { ProductTile } from '../components/shop/tile'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { routes } from '../../types/routes'
import type { ShopPage } from '../../types/inertia'

const chip =
  'inline-flex min-h-11 items-center rounded-full border border-line bg-surface px-4 font-medium whitespace-nowrap text-quiet hover:text-ink aria-[current=page]:border-brand aria-[current=page]:bg-tint aria-[current=page]:text-ink'

export default function Shop({ shop, categories, category, search, list, reviews }: ShopPage) {
  const box = useRef<HTMLInputElement>(null)
  const keys = shortcuts({ '/': () => box.current?.focus() })
  const at = { shop: shop.slug }
  const here = category ? routes.shop.category.url({ ...at, id: category }) : routes.shop.url(at)
  const name = categories.find((entry) => entry.id === category)?.name ?? 'All products'
  const page = (number: number) => `${here}?${new URLSearchParams({ ...(search && { q: search }), page: `${number}` })}`
  return (
    <ShopFrame ref={keys} shop={shop} title={search ? `“${search}”` : name} mayMove>
      <div className="grid gap-5">
        <form
          role="search"
          className="flex gap-2"
          onSubmit={(event) => {
            event.preventDefault()
            const text = box.current?.value.trim() ?? ''
            router.get(here, text ? { q: text } : {}, { preserveState: true })
          }}
        >
          <div className="relative min-w-0 flex-1">
            <Search size={18} aria-hidden className="absolute top-1/2 left-4 -translate-y-1/2 text-quiet" />
            <input
              ref={box}
              key={search}
              type="search"
              name="q"
              defaultValue={search}
              maxLength={100}
              aria-label="Search products"
              placeholder="Search products"
              className="h-12 w-full rounded-lg border border-field bg-surface pr-3 pl-11 text-base placeholder:text-quiet"
            />
          </div>
          <Button type="submit" className="h-12">
            Search
          </Button>
        </form>
        {categories.length > 0 && (
          <nav
            aria-label="Categories"
            className="-mx-4 flex gap-2 overflow-x-auto px-4 py-1 lg:mx-0 lg:flex-wrap lg:px-0"
          >
            <Link href={routes.shop.url(at)} aria-current={category ? undefined : 'page'} className={chip}>
              All products
            </Link>
            {categories.map((entry) => (
              <Link
                key={entry.id}
                href={routes.shop.category.url({ ...at, id: entry.id })}
                aria-current={entry.id === category ? 'page' : undefined}
                className={chip}
              >
                {entry.name}
              </Link>
            ))}
          </nav>
        )}
        <Refusal />
        <div className="flex flex-wrap items-baseline justify-between gap-2">
          <h1 className="text-2xl font-semibold tracking-tight">{search ? `Results for “${search}”` : name}</h1>
          <p role="status" className="num text-quiet">
            {list.total === 1 ? '1 product' : `${list.total} products`}
          </p>
        </div>
        {list.products.length === 0 ? (
          <Nothing title="Nothing here at this branch now">
            {search ? 'Try a shorter word, or look in all products.' : 'Look again later, or try another category.'}
          </Nothing>
        ) : (
          <ul className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4">
            {list.products.map((product) => (
              <ProductTile key={product.id} shop={shop.slug} product={product} />
            ))}
          </ul>
        )}
        {list.pages > 1 && (
          <nav aria-label="Pages" className="flex items-center justify-center gap-4">
            {list.page > 1 && (
              <Link href={page(list.page - 1)} className={chip}>
                Previous
              </Link>
            )}
            <span className="num text-quiet">
              Page {list.page} of {list.pages}
            </span>
            {list.page < list.pages && (
              <Link href={page(list.page + 1)} className={chip}>
                Next
              </Link>
            )}
          </nav>
        )}
        {reviews.length > 0 && (
          <section className="mt-4 grid gap-4">
            <h2 className="text-xl font-semibold">Customer reviews</h2>
            <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
              {reviews.map((entry, index) => (
                <article
                  key={index}
                  className="grid content-start gap-2 rounded-xl border border-line bg-surface p-5 wrap-anywhere"
                >
                  <strong className="font-medium">
                    {entry.author} · {entry.rating} out of 5
                  </strong>
                  {entry.comment && <p>{entry.comment}</p>}
                </article>
              ))}
            </div>
          </section>
        )}
      </div>
    </ShopFrame>
  )
}
