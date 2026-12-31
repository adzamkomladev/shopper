import { Head, Link, router, usePage } from '@inertiajs/react'
import { MapPin, ShoppingBasket, UserRound } from 'lucide-react'
import type { ReactNode, Ref } from 'react'
import { routes } from '../../../types/routes'
import type { ShopHead } from '../../../types/inertia'

type FrameProps = {
  shop: ShopHead
  title: string
  children: ReactNode
  /** Only where another branch can be looked at: an order belongs to the branch it was placed at. */
  mayMove?: boolean
  ref?: Ref<HTMLDivElement>
}

/** The frame around every public page. It shows the shop and the basket, and nothing about who works there. */
export function ShopFrame({ shop, title, children, mayMove, ref }: FrameProps) {
  return (
    <div ref={ref} className="flex min-h-dvh flex-col">
      <Head title={`${title} · ${shop.name}`} />
      <header className="sticky top-0 z-10 border-b border-line bg-surface">
        <div className="mx-auto flex h-16 max-w-6xl items-center gap-3 px-4 lg:px-6">
          <Link
            href={routes.shop.url({ shop: shop.slug })}
            className="flex min-h-11 min-w-0 items-center text-lg font-semibold tracking-tight"
          >
            <span className="truncate">{shop.name}</span>
          </Link>
          <div className="ml-auto flex shrink-0 items-center gap-2">
            {mayMove && shop.branches.length > 1 ? (
              <BranchPicker shop={shop} />
            ) : (
              <span className="flex items-center gap-1.5 text-sm text-quiet max-sm:hidden">
                <MapPin size={16} aria-hidden />
                {shop.branch.name}
              </span>
            )}
            {shop.accounts && (
              <Link
                aria-label="My account"
                className="grid size-11 place-items-center rounded-lg hover:bg-sunk"
                href={routes.shop.account.url({ shop: shop.slug })}
              >
                <UserRound size={20} aria-hidden />
              </Link>
            )}
            <Link
              href={routes.shop.cart.url({ shop: shop.slug })}
              className="flex min-h-11 items-center gap-2 rounded-lg border border-line px-3 font-medium hover:bg-sunk"
            >
              <ShoppingBasket size={18} aria-hidden />
              Basket
              <span className="num grid h-6 min-w-6 place-items-center rounded-full bg-tint px-1.5 text-sm">
                {shop.count}
                <span className="sr-only">{shop.count === 1 ? ' product' : ' products'}</span>
              </span>
            </Link>
          </div>
        </div>
      </header>
      <main className="mx-auto w-full max-w-6xl flex-1 px-4 py-6 lg:px-6 lg:py-8">{children}</main>
    </div>
  )
}

/** Prices and stock differ by branch, so the page is read again for the one chosen. */
function BranchPicker({ shop }: { shop: ShopHead }) {
  return (
    <select
      aria-label="Branch"
      value={shop.branch.id}
      onChange={(event) => router.get(window.location.pathname, { branch: event.target.value })}
      className="h-11 max-w-36 rounded-lg border border-field bg-surface px-2 text-sm sm:max-w-56"
    >
      {shop.branches.map((branch) => (
        <option key={branch.id} value={branch.id}>
          {branch.name}
        </option>
      ))}
    </select>
  )
}

/** Why the server refused the last thing asked of it. */
export function Refusal() {
  const problem = (usePage().props.errors as Record<string, string>)['form']
  if (!problem) return null
  return (
    <p role="alert" className="rounded-lg border border-danger px-4 py-3 text-danger">
      {problem}
    </p>
  )
}

/** A link that looks like the main button of its page. */
export function Onward({ href, children }: { href: string; children: ReactNode }) {
  return (
    <Link
      href={href}
      className="inline-flex min-h-12 items-center justify-center rounded-lg bg-brand px-6 font-medium text-on-brand hover:opacity-90"
    >
      {children}
    </Link>
  )
}

export function Part({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="grid gap-4 rounded-xl border border-line bg-surface p-5">
      <h2 className="text-lg font-semibold">{title}</h2>
      {children}
    </section>
  )
}
