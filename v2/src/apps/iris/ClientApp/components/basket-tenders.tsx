import { useForm } from '@inertiajs/react'
import { Check, LoaderCircle, TriangleAlert, X } from 'lucide-react'
import type { FormEvent } from 'react'
import { amount, PAID_BY } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { BasketView, TenderView } from '../../types/inertia'
import { Button, Field } from '@shopper/v2-webui/components/controls'

type Props = { id: string; basket: BasketView; onRemove: (id: string) => void }

/** How the total comes down to what is left, one payment at a time. Each payment can be taken off until a customer's MoMo has gone through. */
export function BasketTenders({ id, basket: { tenders, total, rounding, overpaid }, onRemove }: Props) {
  if (tenders.length === 0) return null
  return (
    <ul aria-label="Paid so far" className="grid gap-1 border-y border-line py-2">
      {tenders.some((tender) => !dead(tender)) && <Figure name="Basket total" value={amount(total)} />}
      {rounding !== 0 && <Figure name="Cash rounding" value={signed(rounding)} />}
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
              {dead(tender) ? amount(tender.amount) : signed(-tender.amount)}
            </span>
            {(tender.status === 'confirmed' && !overpaid) || waits(tender) ? (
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
          {waits(tender) && (
            <>
              <p className="text-sm text-quiet">
                They can still approve after removal. Look under Unused MoMo if it arrives.
              </p>
              <Button look="quiet" className="-ml-4" onClick={() => onRemove(tender.id)}>
                Remove from this sale
              </Button>
            </>
          )}
          {!overpaid && tender.status === 'otp' && <Code id={id} tender={tender} />}
        </li>
      ))}
    </ul>
  )
}

function Figure({ name, value }: { name: string; value: string }) {
  return (
    <li className="num flex justify-between pr-13 text-quiet">
      <span>{name}</span>
      <span>{value}</span>
    </li>
  )
}

const signed = (value: number) => `${value < 0 ? '−' : '+'}${amount(Math.abs(value))}`
const waits = (tender: TenderView) => tender.status === 'pending' || tender.status === 'otp'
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
