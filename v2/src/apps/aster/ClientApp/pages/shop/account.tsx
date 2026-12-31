import { Link, router, useForm } from '@inertiajs/react'
import type { ShopAccountPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Addresses } from '../../components/shop/addresses'
import { Refusal, ShopFrame } from '../../components/shop/frame'
import { cedis, grouped, when } from '@shopper/v2-webui/lib/format'

const panel = 'grid min-w-0 content-start gap-4 rounded-xl border border-line bg-surface p-5 sm:p-6'
export default function Account({ shop, profile, receipts, loyalty }: ShopAccountPage) {
  const args = { shop: shop.slug }
  const form = useForm({ name: profile.name ?? '', email: profile.email ?? '' })
  return (
    <ShopFrame shop={shop} title="My account">
      <div className="mb-6 flex items-center justify-between gap-2">
        <h1 className="text-2xl font-semibold tracking-tight sm:text-3xl">My account</h1>
        <Button onClick={() => router.post(routes.shop.signout.url(args))}>Sign out</Button>
      </div>
      <Refusal />
      <div className="grid items-start gap-6 lg:grid-cols-[minmax(0,1.3fr)_minmax(0,1fr)]">
        <div className="grid min-w-0 gap-6">
          {(loyalty.enabled || loyalty.entries.length > 0) && (
            <section className={panel}>
              <div className="flex flex-wrap items-baseline justify-between gap-2">
                <h2 className="text-lg font-semibold">Loyalty points</h2>
                <strong className="num text-2xl text-brand">{grouped(String(loyalty.points))}</strong>
              </div>
              {loyalty.tier && <p>{loyalty.tier}</p>}
              {!loyalty.enabled && <p>Points are paused at this shop.</p>}
              {loyalty.entries.length > 0 && (
                <details>
                  <summary className="min-h-11 cursor-pointer py-2 font-medium">Recent points</summary>
                  {loyalty.entries.map((entry, index) => (
                    <div key={index} className="flex justify-between gap-2 border-t border-line py-3">
                      <div>
                        <p className="capitalize">{entry.reason.replaceAll('_', ' ')}</p>
                        <p className="text-sm text-quiet">{when(entry.at)}</p>
                      </div>
                      <span className="num">
                        {entry.points > 0 ? '+' : ''}
                        {entry.points}
                      </span>
                    </div>
                  ))}
                </details>
              )}
            </section>
          )}
          <section className={panel}>
            <h2 className="text-lg font-semibold">My receipts</h2>
            {receipts.length === 0 && (
              <p className="text-quiet">
                Receipts from this shop will appear here when you give the cashier your phone number.
              </p>
            )}
            <div className="divide-y divide-line">
              {receipts.map((row) => (
                <Link
                  key={row.id}
                  href={routes.shop.receipt.url({ ...args, id: row.id })}
                  className="flex flex-wrap items-center justify-between gap-2 py-4 hover:text-brand"
                >
                  <div>
                    <span className="sr-only">View receipt </span>
                    <strong className="font-medium">{row.number ?? row.branch}</strong>
                    <p className="text-sm text-quiet">
                      {row.branch} · {when(row.at)}
                    </p>
                  </div>
                  {row.total != null && <span className="num font-medium">{cedis(row.total)}</span>}
                </Link>
              ))}
            </div>
          </section>
        </div>
        <div className="grid min-w-0 gap-6">
          <form
            className={panel}
            onSubmit={(event) => {
              event.preventDefault()
              form.post(routes.shop.account.save.url(args), { preserveScroll: true })
            }}
          >
            <div>
              <h2 className="text-lg font-semibold">Contact details</h2>
              <p className="num text-quiet">{profile.phone}</p>
            </div>
            <Field
              label="Your name"
              autoComplete="name"
              maxLength={80}
              value={form.data.name}
              onChange={(event) => form.setData('name', event.target.value)}
            />
            <Field
              label="Email"
              type="email"
              autoComplete="email"
              maxLength={254}
              value={form.data.email}
              onChange={(event) => form.setData('email', event.target.value)}
            />
            <Button type="submit" busy={form.processing}>
              Save profile
            </Button>
            {form.recentlySuccessful && <p role="status">Profile saved.</p>}
          </form>
          <section className={panel}>
            <Addresses shop={shop.slug} profile={profile} />
          </section>
        </div>
      </div>
    </ShopFrame>
  )
}
