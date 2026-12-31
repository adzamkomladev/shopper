import { Head, router, useForm } from '@inertiajs/react'
import { useState } from 'react'
import type { ApprovalsPage, WaitingApproval } from '../../types/inertia'
import { routes } from '../../types/routes'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Shell } from '../components/shell'
import { cedis, quantity, when } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'

export default function Approvals({ waiting }: ApprovalsPage) {
  const refresh = () => router.reload()
  return (
    <Shell ref={shortcuts({ F8: refresh })}>
      <Head title="Approvals" />
      <div className="h-full overflow-y-auto p-4 lg:p-8">
        <div className="mx-auto grid max-w-3xl gap-4">
          <div className="flex items-center justify-between gap-3">
            <h1 className="text-2xl font-semibold">Approvals</h1>
            <Button keys="F8" onClick={refresh}>
              Refresh
            </Button>
          </div>
          {waiting.length ? (
            waiting.map((request, index) => <Decision key={request.id} request={request} first={index === 0} />)
          ) : (
            <section role="status" className="rounded-xl border border-line bg-surface px-6 py-14 text-center">
              <h2 className="text-lg font-semibold">No requests waiting</h2>
              <p className="mt-1 text-quiet">Refresh when a cashier asks for a discount or return.</p>
            </section>
          )}
        </div>
      </div>
    </Shell>
  )
}

function Decision({ request, first }: { request: WaitingApproval; first: boolean }) {
  const [declining, decline] = useState(false)
  const form = useForm({ reason: '' })
  const error = (form.errors as Record<string, string>)['form']
  const decide = (approved: boolean) => {
    form.transform(({ reason }) =>
      approved ? { decision: 'approved' } : { decision: 'declined', reason: reason.trim() || null },
    )
    form.post(routes.approvals.decide.url(request.id), { preserveScroll: true })
  }
  return (
    <article
      onKeyDown={(event) => {
        if (!event.altKey || event.ctrlKey || event.repeat || form.processing || declining) return
        if (event.code === 'KeyA') decide(true)
        else if (event.code === 'KeyD') decline(true)
        else return
        event.preventDefault()
        event.stopPropagation()
      }}
      className="grid gap-4 rounded-xl border border-line bg-surface p-5 wrap-anywhere"
    >
      <div className="flex flex-wrap items-baseline justify-between gap-2 font-semibold">
        <h2 className="text-lg">
          {request.kind === 'refund' ? 'Return' : 'Discount'} {request.receipt}
        </h2>
        <span className="num text-2xl">{cedis(request.amount)}</span>
      </div>
      <div>
        <p>
          {request.cashier} · {request.register} · {request.branch}
        </p>
        <p className="text-sm text-quiet">Answer by {when(request.expiresAt)}</p>
      </div>
      {request.goods ? (
        <div>
          <p className="font-medium">Refund by {request.goods.method === 'momo' ? 'MoMo' : request.goods.method}</p>
          <ul>
            {request.goods.lines.map((line) => (
              <li key={line.id}>
                {quantity(line.quantity)}
                {line.unit === 'each' ? ' × ' : ` ${line.unit} `}
                {line.name}
              </li>
            ))}
          </ul>
        </div>
      ) : (
        request.kind === 'refund' && (
          <p>This register sent only the receipt and amount. Check the items and payment method with the cashier.</p>
        )
      )}
      <p className="rounded-lg bg-sunk p-3">{request.reason}</p>
      {declining ? (
        <form
          className="grid gap-3"
          onSubmit={(event) => {
            event.preventDefault()
            decide(false)
          }}
        >
          <Field
            label="Reason for the cashier (optional)"
            autoFocus
            maxLength={500}
            value={form.data.reason}
            onChange={(event) => form.setData('reason', event.target.value)}
          />
          <div className="flex justify-end gap-2">
            <Button disabled={form.processing} onClick={() => decline(false)}>
              Cancel
            </Button>
            <Button type="submit" look="danger" busy={form.processing}>
              Decline request
            </Button>
          </div>
        </form>
      ) : (
        <div className="flex justify-end gap-2">
          <Button
            ref={(button) => {
              // Removing any answered request can leave focus on the document. Leave a manager editing another card alone.
              if (first && document.activeElement === document.body) button?.focus()
            }}
            aria-label="Decline"
            keys="Alt+D"
            disabled={form.processing}
            onClick={() => decline(true)}
          >
            Decline
          </Button>
          <Button aria-label="Approve" keys="Alt+A" look="primary" busy={form.processing} onClick={() => decide(true)}>
            Approve
          </Button>
        </div>
      )}
      {error && (
        <p role="alert" className="text-danger">
          {error}
        </p>
      )}
    </article>
  )
}
