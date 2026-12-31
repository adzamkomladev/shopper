import { Head, Link } from '@inertiajs/react'
import { ArrowDown, ArrowRight, Store } from 'lucide-react'
import { Nothing } from '@shopper/v2-webui/components/search-list'
import type { LandingPage } from '../../types/inertia'
import { routes } from '../../types/routes'

export default function Landing({ shops }: LandingPage) {
  return (
    <>
      <Head title="Shop online" />
      <header className="border-b border-line bg-surface">
        <div className="mx-auto flex h-16 max-w-6xl items-center px-4 sm:px-6">
          <Link className="flex min-h-11 items-center gap-2 font-semibold" href={routes.home.url()}>
            <img src="/icon.svg" alt="" className="size-8 rounded-lg" />
            Shopper
          </Link>
        </div>
      </header>
      <main>
        <section className="border-b border-line bg-tint">
          <div className="mx-auto grid max-w-6xl justify-items-start gap-5 px-4 py-12 sm:px-6 sm:py-18 lg:py-24">
            <h1 className="max-w-3xl text-4xl font-semibold tracking-tight text-balance sm:text-6xl">
              Shop online with Shopper
            </h1>
            <p className="max-w-md text-base text-quiet sm:text-lg">
              Choose a shop to see what’s in stock and order your groceries.
            </p>
            <a
              className="inline-flex min-h-12 items-center gap-2 rounded-lg bg-brand px-5 font-medium text-on-brand hover:opacity-90"
              href="#shops"
            >
              Explore shops <ArrowDown size={18} aria-hidden />
            </a>
          </div>
        </section>
        <section aria-labelledby="shops" className="mx-auto grid max-w-6xl gap-5 px-4 py-8 sm:px-6 sm:py-10">
          <h2 id="shops" tabIndex={-1} className="text-2xl font-semibold tracking-tight">
            Shops
          </h2>
          {shops.length === 0 ? (
            <div className="rounded-xl border border-line bg-surface">
              <Nothing title="No shops are open for online orders">Check again later.</Nothing>
            </div>
          ) : (
            <ul className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
              {shops.map((shop) => (
                <li key={shop.slug}>
                  <Link
                    href={routes.shop.url({ shop: shop.slug })}
                    className="flex min-h-20 items-center gap-3 rounded-xl border border-line bg-surface p-4 font-medium hover:border-brand hover:text-brand"
                  >
                    <span className="grid size-10 shrink-0 place-items-center rounded-lg bg-tint text-brand">
                      <Store size={20} aria-hidden />
                    </span>
                    <span className="flex-1 wrap-anywhere">{shop.name}</span>
                    <ArrowRight size={18} aria-hidden className="shrink-0" />
                  </Link>
                </li>
              ))}
            </ul>
          )}
        </section>
      </main>
    </>
  )
}
