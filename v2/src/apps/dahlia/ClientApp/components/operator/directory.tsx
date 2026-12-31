import { Link } from '@inertiajs/react'
import { ChevronRight } from 'lucide-react'
import type { DirectoryPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { when } from '@shopper/v2-webui/lib/format'

type Props = {
  directory: DirectoryPage
  search: string
  mayReview: boolean
  mayRead: boolean
}

export const checks = [
  ['in_review', 'In review'],
  ['checks_failed', 'Checks failed'],
  ['approved', 'Approved'],
  ['rejected', 'Rejected'],
  ['expired', 'Lapsed'],
] as const

const link = 'flex min-h-11 items-center gap-2 rounded-lg px-3 text-sm font-medium hover:bg-tint'
const row =
  'grid min-h-11 grid-cols-[minmax(0,1fr)_auto] items-center gap-3 p-4 wrap-anywhere hover:bg-tint sm:grid-cols-[minmax(0,1.3fr)_1fr_1fr_auto]'
const arrow = <ChevronRight className="text-quiet max-sm:hidden" size={18} aria-hidden />

export function Directory({ directory, search, mayReview, mayRead }: Props) {
  const { shops, relays, reviews, view, page, next } = directory
  const queues = [
    ...(mayRead
      ? ([
          ['shops', 'Shops'],
          ['relays', 'Box relays'],
        ] as const)
      : []),
    ...(mayReview ? checks : []),
  ]
  const at = (target: number) => routes.platform.url({ query: { q: search, view, page: target } })
  return (
    <>
      <nav aria-label="Operations" className="flex flex-wrap gap-1">
        {queues.map(([key, label]) => (
          <Link
            key={key}
            href={routes.platform.url({ query: { view: key } })}
            aria-current={key === view ? 'page' : undefined}
            className={`${link} border border-line ${view === key ? 'bg-tint text-brand ring-2 ring-brand ring-inset' : 'bg-surface text-ink'}`}
          >
            {label}
          </Link>
        ))}
      </nav>
      <section aria-label="Results" className="divide-y divide-line rounded-xl border border-line bg-surface">
        {shops.length + relays.length + reviews.length === 0 && (
          <p className="p-6 text-quiet">
            {search ? 'Nothing found. Try a different name or code.' : 'Nothing here yet.'}
          </p>
        )}
        {shops.map((shop) => (
          <Link key={shop.slug} href={routes.platform.tenant.url(shop.slug)} className={row}>
            <div className="grid gap-1">
              <strong>{shop.name}</strong>
              <span className="text-sm text-quiet">{shop.slug}</span>
            </div>
            <span className="text-sm text-quiet max-sm:row-start-2">
              {shop.mode === 'relay' ? 'Box' : 'Cloud'} · {shop.devices} {shop.devices === 1 ? 'register' : 'registers'}
            </span>
            <span className="text-sm font-medium text-brand">
              {shop.progress && `${shop.progress.replaceAll('_', ' ')} · `}
              {shop.channel}
            </span>
            {arrow}
          </Link>
        ))}
        {reviews.map((item) => (
          <Link key={item.slug} href={routes.platform.tenant.url(item.slug)} className={row}>
            <div className="grid gap-1">
              <strong>{item.business || item.shop}</strong>
              <span className="text-sm text-quiet">
                {item.slug} · Submission {item.version}
              </span>
            </div>
            <span className="text-sm text-quiet max-sm:row-start-2">
              {item.submitted && `Submitted ${when(item.submitted)}`}
              {item.expires && ` · Expires ${item.expires}`}
            </span>
            <span className="text-sm font-medium">{item.payouts ? 'Payouts set up' : 'No payouts'}</span>
            {arrow}
          </Link>
        ))}
        {relays.map((box) => (
          <Link key={box.licence} href={routes.platform.tenant.url(box.slug)} className={row}>
            <div className="grid gap-1">
              <strong>{box.site}</strong>
              <span className="text-sm text-quiet">
                {box.slug} · {box.revoked ? 'Revoked' : box.online ? 'Orders on' : 'Orders paused'}
              </span>
              <span className="text-sm text-quiet">
                {box.billing?.replaceAll('_', ' ')}
                {box.support && ` Support until ${box.support}`}
              </span>
            </div>
            <div className="grid gap-1 text-sm text-quiet max-sm:col-span-2 max-sm:row-start-2">
              <span>{box.seen ? `Last seen ${when(box.seen)}` : 'Never connected'}</span>
              {box.published && <span>Published {when(box.published)}</span>}
              {box.lag !== null && <span>Publish lag {box.lag} ms</span>}
            </div>
            <div className="text-sm">
              <strong>{box.waiting} paid waiting</strong>
              {box.oldest && <p>Since {when(box.oldest)}</p>}
            </div>
            {arrow}
          </Link>
        ))}
      </section>
      {(page > 1 || next) && (
        <nav aria-label="Results pages" className="flex items-center justify-between gap-2">
          {page > 1 && (
            <Link className={link} href={at(page - 1)}>
              ← Previous
            </Link>
          )}
          <span className="mx-auto text-sm text-quiet">Page {page}</span>
          {next && (
            <Link className={link} href={at(page + 1)}>
              Next →
            </Link>
          )}
        </nav>
      )}
    </>
  )
}
