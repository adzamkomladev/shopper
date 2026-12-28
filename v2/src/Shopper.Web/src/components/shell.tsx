import { Link, router, usePage } from '@inertiajs/react'
import { BarChart3, LogOut, Monitor, ScanBarcode, Tags, Undo2, Users } from 'lucide-react'
import type { ReactNode, Ref } from 'react'
import { routes } from '../../types/routes'

type ShellProps = {
  children: ReactNode
  aside?: ReactNode
  /** The menu entry this page belongs to, when its address says otherwise. */
  at?: string
  ref?: Ref<HTMLDivElement>
}

/** The frame around every signed-in page: one thin bar, with the work below it. On a phone the links sit under the thumb. */
export function Shell({ children, aside, at, ref }: ShellProps) {
  const { url, props } = usePage()
  const here = at ?? url
  const viewer = props.viewer
  const links = [
    { href: '/products', label: 'Products', icon: Tags, show: true },
    { href: '/checkout', label: 'Checkout', icon: ScanBarcode, show: viewer.maySell },
    { href: '/sales', label: 'Sales', icon: BarChart3, show: viewer.maySeeSales },
    { href: '/refunds', label: 'Returns', icon: Undo2, show: viewer.mayRefund },
    { href: '/customers', label: 'Customers', icon: Users, show: viewer.maySeeCustomers },
    { href: '/tills', label: 'Tills', icon: Monitor, show: viewer.mayEnroll },
  ].filter((link) => link.show)
  return (
    <div ref={ref} className="flex h-dvh flex-col">
      <header className="flex h-14 shrink-0 items-center gap-6 border-b border-line bg-surface px-4 lg:px-6">
        <img src="/icon.svg" alt="Shopper" className="size-7" />
        <nav aria-label="Main" className="hidden h-full gap-1 sm:flex">
          {links.map((link) => (
            <Link
              key={link.href}
              href={link.href}
              aria-current={here.startsWith(link.href) ? 'page' : undefined}
              className="flex items-center whitespace-nowrap border-b-2 border-transparent px-3 pt-0.5 font-medium text-quiet hover:text-ink aria-[current=page]:border-brand aria-[current=page]:text-ink"
            >
              {link.label}
            </Link>
          ))}
        </nav>
        <div className="ml-auto flex min-w-0 items-center gap-3">
          {aside}
          <span className="truncate text-sm">{viewer.name}</span>
          <button
            type="button"
            onClick={() => router.post(routes.signOut.url())}
            className="-mr-2 flex h-11 min-w-11 shrink-0 items-center justify-center gap-2 rounded-lg px-2 text-sm text-quiet hover:bg-sunk hover:text-ink"
          >
            <LogOut size={18} aria-hidden />
            <span className="max-md:sr-only">Sign out</span>
          </button>
        </div>
      </header>
      <main className="min-h-0 flex-1">{children}</main>
      <nav
        aria-label="Main"
        className="grid shrink-0 auto-cols-fr grid-flow-col border-t border-line bg-surface sm:hidden"
      >
        {links.map((link) => (
          <Link
            key={link.href}
            href={link.href}
            aria-current={here.startsWith(link.href) ? 'page' : undefined}
            className="flex h-14 flex-col items-center justify-center gap-0.5 text-xs text-quiet aria-[current=page]:font-semibold aria-[current=page]:text-brand"
          >
            <link.icon size={20} aria-hidden />
            {link.label}
          </Link>
        ))}
      </nav>
    </div>
  )
}
