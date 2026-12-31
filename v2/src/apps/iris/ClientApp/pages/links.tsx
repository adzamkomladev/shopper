import { Head, Link, useForm, usePage } from '@inertiajs/react'
import { useState } from 'react'
import { ArrowLeft } from 'lucide-react'
import type { StatementLinksPage, StatementLinkRow } from '../../types/inertia'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Shell } from '../components/shell'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'

export default function Links({ links, customer, name, available, today: to }: StatementLinksPage) {
  const page = usePage()
  const path = `/customers/${customer}/statements`
  const form = useForm({ from: to.slice(0, 8) + '01', to })
  const shared = page.flash['statement']
  const error = (form.errors as Record<string, string>)['form']
  return (
    <Shell at="/customers" ref={shortcuts({ Escape: () => document.getElementById('back')?.click() })}>
      <Head title="Statement links" />
      <main className="h-full overflow-y-auto p-4 lg:p-8">
        <div className="mx-auto grid max-w-3xl gap-5">
          <Link
            id="back"
            className="inline-flex min-h-11 items-center gap-2 text-quiet"
            href={`/customers?customer=${customer}`}
          >
            <ArrowLeft size={17} aria-hidden />
            Customers
          </Link>
          <div>
            <h1 className="text-2xl font-semibold">Statement links</h1>
            <p className="text-quiet">{name}</p>
          </div>
          <section className="grid gap-4 rounded-xl border border-line bg-surface p-5">
            <p>
              Anyone with the link can see this customer’s statement for 30 days. Only share it directly with {name}.
            </p>
            {available ? (
              <form
                className="grid items-end gap-3 sm:grid-cols-[1fr_1fr_auto]"
                onSubmit={(event) => {
                  event.preventDefault()
                  form.post(path)
                }}
              >
                <Field
                  label="From"
                  type="date"
                  required
                  max={form.data.to}
                  value={form.data.from}
                  onChange={(event) => form.setData('from', event.target.value)}
                />
                <Field
                  label="To"
                  type="date"
                  required
                  min={form.data.from}
                  max={to}
                  value={form.data.to}
                  onChange={(event) => form.setData('to', event.target.value)}
                />
                <Button look="primary" type="submit" busy={form.processing}>
                  Create link
                </Button>
              </form>
            ) : (
              <p role="status" className="text-quiet">
                Ask the server administrator to set up private links.
              </p>
            )}
            {error && (
              <p role="alert" className="text-danger">
                {error}
              </p>
            )}
            {typeof shared === 'string' && (
              <div className="grid gap-2">
                <Field
                  label="Private link"
                  value={new URL(shared, window.location.origin).href}
                  onFocus={(event) => event.target.select()}
                  readOnly
                />
                <p className="text-sm text-quiet">Copy this link now. It won’t be shown again.</p>
              </div>
            )}
          </section>
          <h2 className="text-lg font-semibold">Links issued</h2>
          {!links.length && <p className="text-quiet">No statement links yet.</p>}
          <ul className="divide-y divide-line">
            {links.map((link) => (
              <Issued key={link.id} path={path} link={link} />
            ))}
          </ul>
        </div>
      </main>
    </Shell>
  )
}

function Issued({ path, link }: { path: string; link: StatementLinkRow }) {
  const form = useForm({})
  const [sure, setSure] = useState(false)
  return (
    <li className="flex flex-wrap items-center justify-between gap-3 py-3">
      <div>
        <p className="num font-medium">
          {link.from} – {link.to}
        </p>
        <p className="text-sm text-quiet">
          {link.viewCount} views · Expires {link.expiresAt.slice(0, 10)}
        </p>
      </div>
      {link.revoked ? (
        <span>Revoked</span>
      ) : link.expired ? (
        <span>Expired</span>
      ) : (
        <Button
          look="danger"
          busy={form.processing}
          onBlur={() => setSure(false)}
          onClick={() =>
            sure ? form.post(`${path}/${link.id}/revoke`, { onFinish: () => setSure(false) }) : setSure(true)
          }
        >
          {sure ? 'Press again to revoke' : 'Revoke'}
          <span className="sr-only">
            {' '}
            statement from {link.from} to {link.to}
          </span>
        </Button>
      )}
    </li>
  )
}
