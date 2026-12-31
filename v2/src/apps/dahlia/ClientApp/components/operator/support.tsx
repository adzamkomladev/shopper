import type { ReactNode } from 'react'
import { cedis } from '@shopper/v2-webui/lib/format'
import type { TenantFile } from '../../../types/inertia'

const stamp = new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Africa/Accra' })
const time = (date: string) => stamp.format(new Date(date))

export function SupportDesk({ file }: { file: TenantFile }) {
  const { support, team } = file
  if (!support) return null
  const { subscription } = support
  return (
    <section className="min-w-0 rounded-xl border border-line bg-surface px-5 lg:col-span-2">
      <h2 className="pt-4 text-lg font-semibold">Shop history</h2>
      <p className="pb-4 text-sm text-quiet">
        Created {time(support.created)} · {file.shop.progress ?? 'No setup record'}
        {support.trading && ` · First sale ${time(support.trading)}`}
      </p>
      <Panel label="Stores and registers">
        {support.locations.map((site, index) => (
          <li key={index}>
            <strong>{site.store}</strong> · {site.hours}
            <p>{site.branch ? `${site.branch} · ${site.code}` : 'No branches'}</p>
            {site.device ? (
              <p>
                {site.device} · {site.register} ·{' '}
                {site.revoked ? 'Revoked' : site.seen ? `Last seen ${time(site.seen)}` : 'Never connected'}
              </p>
            ) : (
              <p>No register</p>
            )}
          </li>
        ))}
      </Panel>
      <Panel label="Products">
        <li>
          {support.active} active · {support.archived} archived · Last 25 changes
        </li>
        {support.products.map((product) => (
          <li key={product.sku}>
            <strong>{product.name}</strong> · {product.sku}
            <p>
              {product.archived ? 'Archived' : product.visible ? 'Online' : 'In store only'} · {time(product.updated)}
            </p>
          </li>
        ))}
      </Panel>
      <Panel label="Team and invitations">
        {team.map((member) => (
          <li key={member.email}>
            <strong>{member.name}</strong> · {member.email}
            <p>
              {member.role}
              {member.owner && ' · Shop owner'}
              {!member.active && ' · Deactivated'}
            </p>
          </li>
        ))}
        {support.invitations.map((invite, index) => (
          <li key={index}>
            <strong>{invite.email}</strong> · {invite.role ?? 'No assigned role'}
            <p>
              {invite.channel} invitation · {invite.status} · Expiry {time(invite.until)}
            </p>
          </li>
        ))}
      </Panel>
      <Panel label="Workflows">
        {support.workflows.map((run) => (
          <li key={run.instance}>
            <strong>{run.type}</strong> · {run.status} · {run.step}
            <p>
              {time(run.updated)} · {run.instance}
            </p>
          </li>
        ))}
      </Panel>
      <Panel label="Billing">
        <li>
          {subscription
            ? `${subscription.status.replaceAll('_', ' ')} · Billed on day ${subscription.day} · Next invoice ${subscription.next}`
            : 'No subscription'}
        </li>
        {support.invoices.map((bill) => (
          <li key={bill.reference}>
            <strong>
              {bill.reference} · {cedis(bill.amount)}
            </strong>{' '}
            · {bill.status}
            <p>
              {bill.start} to {bill.end} · {bill.stores} {bill.stores === 1 ? 'store' : 'stores'} · {bill.registers}{' '}
              {bill.registers === 1 ? 'register' : 'registers'}
            </p>
            <p>
              VAT {cedis(bill.vat)} ·{' '}
              {bill.paid
                ? `Paid ${time(bill.paid)}`
                : `${bill.reminders} ${bill.reminders === 1 ? 'reminder' : 'reminders'}`}
            </p>
          </li>
        ))}
      </Panel>
      <Panel label="Recent activity">
        {support.activity.map((entry, index) => (
          <li key={index}>
            <strong>{entry.action}</strong>
            {entry.entity && ` · ${entry.entity}`} · {time(entry.at)}
            <p>
              {entry.actor ?? 'System'}
              {entry.role && ` · ${entry.role}`}
              {entry.reason && ` · ${entry.reason}`}
            </p>
          </li>
        ))}
      </Panel>
    </section>
  )
}

function Panel({ label, children }: { label: string; children: ReactNode }) {
  return (
    <details className="border-t border-line">
      <summary className="min-h-12 cursor-pointer py-3 font-semibold text-brand">{label}</summary>
      <ul className="divide-y divide-line wrap-anywhere text-quiet [&>li]:py-3 [&_strong]:text-ink">{children}</ul>
      <p className="hidden pb-4 text-quiet [ul:empty+&]:block">No records yet</p>
    </details>
  )
}
