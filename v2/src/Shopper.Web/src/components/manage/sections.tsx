import { Link, usePage } from '@inertiajs/react'
import { ArrowRight } from 'lucide-react'
import type { DeskOption, DeskView } from '../../../types/inertia'
import { routes } from '../../../types/routes'

type Props = { sections: DeskOption[]; current: string; onOpen: (section: string) => void }

/** The areas this person may work in, as the server lists them: down the side, or in one list on a small screen. */
export function Sections({ sections, current, onOpen }: Props) {
  return (
    <div className="min-w-0 border-line bg-surface max-lg:border-b lg:overflow-y-auto lg:border-r lg:p-3">
      <h1 className="px-3 pt-2 pb-3 text-lg font-semibold max-lg:sr-only">Management</h1>
      <label className="flex items-center gap-3 px-4 py-2 text-sm font-medium lg:hidden">
        Area
        <select
          value={current}
          onChange={(event) => onOpen(event.target.value)}
          className="h-11 min-w-0 flex-1 rounded-lg border border-field bg-surface px-3 text-base"
        >
          {sections.map((section) => (
            <option key={section.value} value={section.value}>
              {section.label}
            </option>
          ))}
        </select>
      </label>
      <nav aria-label="Management areas" className="flex flex-col gap-1 max-lg:hidden">
        {sections.map((section) => (
          <a
            key={section.value}
            ref={section.value === current ? reveal : undefined}
            href={routes.manage.url({ query: { section: section.value } })}
            aria-current={section.value === current ? 'page' : undefined}
            onClick={(event) => {
              if (event.ctrlKey || event.metaKey || event.shiftKey) return
              event.preventDefault()
              onOpen(section.value)
            }}
            className="flex min-h-11 items-center rounded-lg px-3 py-1 font-medium wrap-anywhere text-quiet -outline-offset-2 hover:bg-sunk hover:text-ink aria-[current=page]:bg-tint aria-[current=page]:text-ink aria-[current=page]:inset-ring-2 aria-[current=page]:inset-ring-brand"
          >
            {section.label}
          </a>
        ))}
      </nav>
    </div>
  )
}

function reveal(link: HTMLElement | null) {
  link?.scrollIntoView({ block: 'nearest' })
}

/** The fuller page for an area's daily work, when there is one and this person may open it. */
export function Related({ section, licence }: Pick<DeskView, 'section' | 'licence'>) {
  const { viewer } = usePage().props
  const payments = { href: routes.payments.url(), label: 'Payments to check', show: viewer.mayReconcile }
  const pages: Record<string, { href: string; label: string; show: boolean }> = {
    catalogue: { href: routes.products.url(), label: 'Prices and price history', show: true },
    customers: { href: routes.customers.url(), label: 'Accounts and points', show: viewer.maySeeCustomers },
    orders: payments,
    finance: payments,
    reports: { href: routes.sales.url(), label: 'Sales and receipts', show: viewer.maySeeSales },
    settings: { href: routes.tills.url(), label: 'Tills', show: viewer.mayEnroll },
    billing: { href: routes.licence.url(), label: 'Box licence', show: licence },
  }
  const page = pages[section]
  if (!page?.show) return null
  return (
    <Link
      href={page.href}
      className="inline-flex min-h-11 items-center gap-1.5 rounded-lg px-3 font-medium text-brand hover:bg-sunk"
    >
      {page.label}
      <ArrowRight size={16} aria-hidden />
    </Link>
  )
}
