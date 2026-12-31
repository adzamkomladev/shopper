import { Head, Link, router, useForm } from '@inertiajs/react'
import { useState } from 'react'
import type { PaymentException, PaymentsPage } from '../../types/inertia'
import { routes } from '../../types/routes'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Shell } from '../components/shell'
import { cedis, PAID_BY, when } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'

const PROVIDERS: Record<string, string> = { paystack: 'Paystack', hubtel: 'Hubtel' }

const STATUS: Record<string, string> = {
  refund_due: 'Refund by hand',
  failed: 'Refund failed',
  requested: 'Refund not confirmed',
  pending: 'Refund not sent yet',
}

const pager = 'inline-flex min-h-11 items-center rounded-lg px-3 font-medium hover:bg-sunk'

export default function Payments({ rows, page, next }: PaymentsPage) {
  const [busy, setBusy] = useState(false)
  const [failed, setFailed] = useState(false)
  const lost = () => {
    setFailed(true)
    return false as const
  }
  const refresh = () => {
    if (busy) return
    router.reload({
      onStart: () => setBusy(true),
      onSuccess: () => setFailed(false),
      onNetworkError: lost,
      onHttpException: lost,
      onFinish: () => setBusy(false),
    })
  }
  const at = (to: number) => `${routes.payments.url()}?page=${to}`
  return (
    <Shell ref={shortcuts({ F8: refresh })}>
      <Head title="Payments" />
      <div className="h-full overflow-y-auto p-4 lg:p-8">
        <div className="mx-auto grid max-w-3xl gap-6" aria-busy={busy}>
          <header className="flex items-start justify-between gap-3">
            <div>
              <h1 className="text-2xl font-semibold">Payments to check</h1>
              <p className="text-quiet">Online refunds and charges without a final answer.</p>
            </div>
            <Button keys="F8" busy={busy} onClick={refresh}>
              Refresh
            </Button>
          </header>
          {failed && (
            <p role="alert" className="text-danger">
              This list could not be refreshed and may be out of date. Check the connection, then try again.
            </p>
          )}
          {rows.length === 0 && (
            <section role="status" className="rounded-xl border border-line bg-surface px-6 py-14 text-center">
              <h2 className="text-lg font-semibold">{page > 1 ? 'Nothing on this page' : 'No payments to check'}</h2>
              <p className="mt-1 text-quiet">Refunds and charges that need a person appear here.</p>
            </section>
          )}
          <Group title="Refunds" rows={rows.filter((row) => row.kind === 'refund')} />
          <Group title="Charges with no answer" rows={rows.filter((row) => row.kind === 'charge')} />
          {(page > 1 || next) && (
            <nav aria-label="Payment pages" className="flex items-center justify-between gap-2">
              {page > 1 && (
                <Link className={pager} href={at(page - 1)}>
                  ← Previous
                </Link>
              )}
              <span className="mx-auto text-sm text-quiet">Page {page}</span>
              {next && (
                <Link className={pager} href={at(page + 1)}>
                  Next →
                </Link>
              )}
            </nav>
          )}
        </div>
      </div>
    </Shell>
  )
}

function Group({ title, rows }: { title: string; rows: PaymentException[] }) {
  if (rows.length === 0) return null
  return (
    <section aria-label={title} className="grid gap-3">
      <h2 className="font-semibold">{title}</h2>
      {rows.map((row) => (
        <Row key={row.id} row={row} />
      ))}
    </section>
  )
}

function Row({ row }: { row: PaymentException }) {
  const provider = PROVIDERS[row.provider] ?? row.provider
  return (
    <article className="grid gap-3 rounded-xl border border-line bg-surface p-5 wrap-anywhere">
      <div className="flex flex-wrap items-baseline justify-between gap-2 font-semibold">
        <h3 className="text-lg">Order {row.order}</h3>
        <span className="num text-2xl">{cedis(row.amount)}</span>
      </div>
      <p>
        <strong className="font-semibold">{state(row)}</strong> · {provider} {PAID_BY[row.method] ?? row.method} ·{' '}
        {row.branch} · {when(row.at)}
      </p>
      <p className="rounded-lg bg-sunk p-3">{instruction(row, provider)}</p>
      <dl className="grid gap-3 text-sm sm:grid-cols-2">
        {row.reason && <Detail label="Reason" value={reason(row.reason)} />}
        {row.kind === 'refund' && <Detail label="Refund ID" value={row.id} />}
        <Detail label="Payment reference" value={row.reference} />
        {row.providerPayment && row.providerPayment !== row.reference && (
          <Detail label={`${provider} payment reference`} value={row.providerPayment} />
        )}
        {row.refundId && <Detail label={`${provider} refund receipt`} value={row.refundId} />}
      </dl>
      {row.canRecord && <RecordRefund id={row.id} />}
    </article>
  )
}

function Detail({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-quiet">{label}</dt>
      <dd className="select-all">{value}</dd>
    </div>
  )
}

/** The server sends a code such as `late_payment`; the page shows it as a sentence. */
function reason(code: string) {
  const text = code.replaceAll('_', ' ').trim()
  return text.charAt(0).toUpperCase() + text.slice(1)
}

function state(row: PaymentException) {
  if (row.kind === 'refund') return STATUS[row.status] ?? row.status
  return row.status === 'expired' ? 'Replaced by another payment' : 'Not confirmed'
}

function instruction(row: PaymentException, provider: string) {
  const find = `Look up the payment reference in ${provider}.`
  if (row.kind === 'charge')
    return `${find} If paid, check for a matching order or refund. Contact support before moving money.`
  if (row.status === 'refund_due') return `${find} Refund it there unless a refund already shows.`
  if (row.status === 'failed')
    return `${find} Check for a completed or pending refund before retrying in the dashboard.`
  if (row.status === 'requested') return `${find} A refund may already be on its way, so do not send another.`
  return 'Shopper has not sent this refund yet. Do not refund it by hand. Refresh later to see the result.'
}

function RecordRefund({ id }: { id: string }) {
  const form = useForm({ reference: '' })
  const error = (form.errors as Record<string, string>)['form']
  return (
    <form
      className="grid gap-3"
      onSubmit={(event) => {
        event.preventDefault()
        form.post(routes.payments.record.url(id), { preserveScroll: true })
      }}
    >
      <Field
        label="Hubtel refund reference"
        note="Use the reference of a completed refund. Recording it here sends no money."
        required
        maxLength={100}
        autoComplete="off"
        value={form.data.reference}
        onChange={(event) => form.setData('reference', event.target.value)}
      />
      {error && (
        <p role="alert" className="text-danger">
          {error}
        </p>
      )}
      <Button type="submit" busy={form.processing}>
        Record completed refund
      </Button>
    </form>
  )
}
