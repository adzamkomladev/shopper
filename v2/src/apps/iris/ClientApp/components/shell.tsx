import { Keyboard } from './keyboard'
import { Link, router, usePage } from '@inertiajs/react'
import {
  Ellipsis,
  X,
  ClipboardCheck,
  Banknote,
  BarChart3,
  LogOut,
  Monitor,
  ScanBarcode,
  Store,
  Tags,
  Undo2,
  Users,
  WalletCards,
} from 'lucide-react'
import { useRef, type ReactNode, type Ref } from 'react'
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
  const menu = useRef<HTMLDialogElement>(null)
  const links = [
    { href: '/products', label: 'Products', icon: Tags, show: true },
    { href: '/checkout', label: 'Checkout', icon: ScanBarcode, show: viewer.maySell },
    { href: '/shifts', label: 'Shift', icon: Banknote, show: viewer.mayRunShifts },
    { href: '/manage', label: 'Management', icon: Store, show: viewer.mayManage },
    { href: '/sales', label: 'Sales', icon: BarChart3, show: viewer.maySeeSales },
    { href: '/refunds', label: 'Returns', icon: Undo2, show: viewer.mayRefund },
    { href: '/manage/approvals', label: 'Approvals', icon: ClipboardCheck, show: viewer.mayApprove },
    { href: '/manage/payments', label: 'Payments', icon: WalletCards, show: viewer.mayReconcile },
    { href: '/customers', label: 'Customers', icon: Users, show: viewer.maySeeCustomers },
    { href: '/tills', label: 'Tills', icon: Monitor, show: viewer.mayEnroll },
  ].filter((link) => link.show)
  const extra = links.slice(4)
  // Approvals and payments live under /manage but have their own entries.
  const current = (href: string) => (href === '/manage' ? here.split('?')[0] === href : here.startsWith(href))
  return (
    <div ref={ref} className="flex h-dvh flex-col">
      <header className="flex h-14 shrink-0 items-center gap-3 border-b border-line bg-surface px-4 lg:px-6">
        <img src="/icon.svg" alt="Shopper" className="size-7" />
        <nav aria-label="Main" className="hidden h-full min-w-0 gap-1 overflow-x-auto lg:flex">
          {links.map((link) => (
            <Link
              key={link.href}
              href={link.href}
              aria-current={current(link.href) ? 'page' : undefined}
              className="flex items-center whitespace-nowrap border-b-2 border-transparent px-2 pt-0.5 font-medium text-quiet -outline-offset-2 hover:text-ink aria-[current=page]:border-brand aria-[current=page]:text-ink xl:px-3"
            >
              {link.label}
            </Link>
          ))}
        </nav>
        <div className="ml-auto flex min-w-0 items-center gap-3">
          {aside}
          <span className="truncate text-sm">{viewer.name}</span>
          <Keyboard />
          <button
            type="button"
            onClick={() => router.post(routes.signOut.url())}
            className="-mr-2 flex h-11 min-w-11 shrink-0 items-center justify-center gap-2 rounded-lg px-2 text-sm text-quiet hover:bg-sunk hover:text-ink"
          >
            <LogOut size={18} aria-hidden />
            <span className="max-md:sr-only lg:max-xl:sr-only">Sign out</span>
          </button>
        </div>
      </header>
      <main className="min-h-0 flex-1">{children}</main>
      <nav
        aria-label="Main"
        className="flex shrink-0 justify-around overflow-x-auto border-t border-line bg-surface lg:hidden"
      >
        {links.map((link, index) => (
          <Link
            key={link.href}
            href={link.href}
            aria-current={current(link.href) ? 'page' : undefined}
            className={`${index < 4 ? 'flex' : 'hidden sm:flex'} h-14 min-w-11 shrink-0 flex-col items-center justify-center gap-0.5 px-1 text-xs text-quiet aria-[current=page]:font-semibold aria-[current=page]:text-brand`}
          >
            <link.icon size={20} aria-hidden />
            {link.label}
          </Link>
        ))}
        {extra.length > 0 && (
          <>
            <button
              type="button"
              aria-haspopup="dialog"
              className={`flex h-14 min-w-11 flex-col items-center justify-center gap-0.5 px-1 text-xs sm:hidden ${extra.some((link) => current(link.href)) ? 'font-semibold text-brand' : 'text-quiet'}`}
              onClick={() => menu.current?.showModal()}
            >
              <Ellipsis size={20} aria-hidden />
              More
            </button>
            <dialog
              ref={menu}
              aria-labelledby="more-actions"
              className="m-auto mb-4 w-[min(22rem,92vw)] rounded-xl border border-line bg-surface p-3 text-ink backdrop:bg-ink/35"
            >
              <div className="flex items-center justify-between pl-3">
                <h2 id="more-actions" className="font-semibold">
                  More actions
                </h2>
                <button
                  type="button"
                  className="grid size-11 place-items-center rounded-lg hover:bg-sunk"
                  aria-label="Close menu"
                  onClick={() => menu.current?.close()}
                >
                  <X size={20} aria-hidden />
                </button>
              </div>
              {extra.map((link) => (
                <Link
                  key={link.href}
                  href={link.href}
                  aria-current={current(link.href) ? 'page' : undefined}
                  onClick={() => menu.current?.close()}
                  className="flex min-h-12 items-center gap-3 rounded-lg px-3 font-medium hover:bg-sunk aria-[current=page]:bg-sunk aria-[current=page]:text-brand"
                >
                  <link.icon size={20} aria-hidden />
                  {link.label}
                </Link>
              ))}
            </dialog>
          </>
        )}
      </nav>
    </div>
  )
}
