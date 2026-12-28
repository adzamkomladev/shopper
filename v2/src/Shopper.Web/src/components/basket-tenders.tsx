import { useForm } from '@inertiajs/react'
import { Check, LoaderCircle, TriangleAlert, X } from 'lucide-react'
import type { FormEvent } from 'react'
import { amount, PAID_BY } from '../lib/format'
import { routes } from '../../types/routes'
import type { TenderView } from '../../types/inertia'
import { Button, Field } from './controls'

type Props = { id: string; tenders: TenderView[]; onRemove: (id: string) => void }

/** What has been paid so far. Each payment can be taken off until a customer's MoMo has gone through. */
export function BasketTenders({ id, tenders, onRemove }: Props) {
  if (tenders.length === 0) return null
  return (
    <ul aria-label="Paid so far" className="grid gap-1 border-y border-line py-2">
      {tenders.map((tender) => (
        <li key={tender.id}>
          <div className="grid min-h-11 grid-cols-[minmax(0,1fr)_auto_2.75rem] items-center gap-2">
            <div className="min-w-0">
              <p className="truncate font-medium">
                {PAID_BY[tender.kind]} <span className="num font-normal text-quiet">{tender.detail}</span>
              </p>
              <State tender={tender} />
            </div>
            <span className={`num font-semibold ${dead(tender) ? 'text-quiet line-through' : ''}`}>
              {amount(tender.amount)}
            </span>
            {tender.status === 'confirmed' ? (
              <span />
            ) : (
              <button
                type="button"
                aria-label={`Take off ${PAID_BY[tender.kind]} ${amount(tender.amount)}`}
                onClick={() => onRemove(tender.id)}
                className="grid size-11 place-items-center rounded-lg text-quiet hover:bg-sunk hover:text-danger"
              >
                <X size={18} aria-hidden />
              </button>
            )}
          </div>
          {tender.status === 'otp' && <Code id={id} tender={tender} />}
        </li>
      ))}
    </ul>
  )
}

const dead = (tender: TenderView) => tender.status === 'failed' || tender.status === 'expired'

function State({ tender }: { tender: TenderView }) {
  if (!tender.status) return null
  const line = 'flex items-center gap-1.5 text-sm'
  if (dead(tender))
    return (
      <p role="alert" className={`${line} text-danger`}>
        <TriangleAlert size={14} aria-hidden />
        {tender.status === 'expired' ? 'They did not answer in time' : (tender.problem ?? 'It did not go through')}
      </p>
    )
  if (tender.status === 'confirmed')
    return (
      <p role="status" className={`${line} text-good`}>
        <Check size={14} aria-hidden /> Approved
      </p>
    )
  return (
    <p role="status" className={`${line} text-quiet`}>
      <LoaderCircle size={14} aria-hidden className="animate-spin motion-reduce:animate-none" />
      {tender.status === 'otp' ? 'They were sent a code' : 'Waiting for their approval'}
    </p>
  )
}

/** Some networks send the payer a code to read out, before asking for their PIN. */
function Code({ id, tender }: { id: string; tender: TenderView }) {
  const form = useForm({ reference: tender.reference, code: '' })
  const send = (event: FormEvent) => {
    event.preventDefault()
    form.post(routes.checkout.momo.code.url(), { preserveState: true, preserveScroll: true, only: ['basket'] })
  }
  return (
    <form onSubmit={send} className="grid grid-cols-[1fr_auto] items-end gap-2 pb-2">
      <Field
        id={`${id}-code`}
        label="Code from their phone"
        autoFocus
        inputMode="numeric"
        autoComplete="off"
        required
        pattern="[0-9]{4,10}"
        needs="Digits only."
        problem={(form.errors as Record<string, string>)['form']}
        value={form.data.code}
        onChange={(event) => form.setData('code', event.target.value)}
      />
      <Button type="submit" busy={form.processing}>
        Send code
      </Button>
    </form>
  )
}
