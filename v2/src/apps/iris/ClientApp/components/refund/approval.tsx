import { useForm } from '@inertiajs/react'
import { useState } from 'react'
import { routes } from '../../../types/routes'
import { Button } from '@shopper/v2-webui/components/controls'
import { uuidv7 } from '../customer-form'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'

type Return = { saleId: string; take: string; reason: string; method: string }
type Decision = { id: string; subject: string; status: string; why?: string }

export function useReturnApproval(order: Return, ready: boolean) {
  const [remote, setRemote] = useState(false)
  const [last, remember] = useState<Decision>()
  const form = useForm({})
  const error = (form.errors as Record<string, string>)['form']
  const subject = JSON.stringify(order)
  const current = ready && last?.subject === subject ? last : undefined
  const approved = current?.status === 'approved'
  const ask = () => {
    if (!remote || !ready || !order.reason || form.processing || approved) return
    const id = current && ['asking', 'pending'].includes(current.status) ? current.id : uuidv7()
    remember({ id, subject, status: 'asking' })
    form.transform(() => ({ ...order, id }))
    form.post(routes.refunds.approval.url(), {
      preserveScroll: true,
      onSuccess: (page) => {
        const status = page.flash['decision']
        const why = page.flash['declineReason']
        if (typeof status === 'string') remember({ id, subject, status, why: typeof why === 'string' ? why : '' })
      },
    })
  }
  const toggle = () => setRemote(!remote)
  return {
    remote,
    id: remote && approved ? current.id : null,
    controls: (
      <div className="grid gap-2" ref={shortcuts({ 'Alt+R': toggle, 'Alt+A': ask })}>
        <Button onClick={toggle} aria-pressed={remote} keys="Alt+R" disabled={form.processing}>
          {remote ? 'Return to local approval' : 'Ask remotely'}
        </Button>
        {remote && (
          <div className="grid gap-3 rounded-lg bg-sunk p-4">
            <p role="status">
              {!order.reason
                ? 'Choose a reason for the manager.'
                : approved
                  ? 'Approved for this return.'
                  : current?.status === 'pending'
                    ? 'Waiting for a manager.'
                    : current?.status === 'declined'
                      ? `The manager declined this return. ${current.why ?? ''}`
                      : current?.status === 'expired'
                        ? 'The request expired.'
                        : 'A manager can answer from Approvals within 10 minutes.'}
            </p>
            {!approved && (
              <Button onClick={ask} keys="Alt+A" disabled={!ready || !order.reason} busy={form.processing}>
                {current?.status === 'pending' ? 'Check answer' : 'Ask a manager'}
              </Button>
            )}
            {error && (
              <p role="alert" className="text-danger">
                {error}
              </p>
            )}
          </div>
        )}
      </div>
    ),
  }
}
