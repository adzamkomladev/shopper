import { useForm } from '@inertiajs/react'
import type { FormEvent } from 'react'
import { amount, parse, typed } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { LoyaltySettings } from '../../types/inertia'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { SidePanel } from './side-panel'

/** The shop's points: what customers earn, what a point pays, and when it lapses. */
export function PointsPanel({ settings, onClose }: { settings: LoyaltySettings; onClose: () => void }) {
  const form = useForm({
    enabled: settings.enabled,
    earn: String(settings.earnBps / 100),
    pointValue: settings.pointValue > 0 ? typed(settings.pointValue) : '0.01',
    expiryDays: String(settings.expiryDays),
  })
  const { enabled, earn, pointValue } = form.data
  const [rate, worth] = [parse(earn), parse(pointValue)]
  // What GH₵ 100 earns, so the owner sees the cost before saving: 1% of it is GH₵ 1, which is what "1" reads as.
  const back = rate && worth ? Math.floor(rate / worth) * worth : 0
  const save = (event: FormEvent) => {
    event.preventDefault()
    form.transform((data) => ({ ...data, expiryDays: Number(data.expiryDays) || 0 }))
    form.post(routes.customers.points.url(), { preserveScroll: true, onSuccess: onClose })
  }
  return (
    <SidePanel title="Points" under="For every customer of the shop" onClose={onClose}>
      <form onSubmit={save} className="grid gap-4 p-4 lg:p-6">
        <label className="flex min-h-11 cursor-pointer items-center gap-3">
          <input
            type="checkbox"
            className="size-5"
            checked={enabled}
            onChange={(event) => form.setData('enabled', event.target.checked)}
          />
          <span className="font-medium">Customers earn and spend points</span>
        </label>
        <Field
          id="earn"
          label="They get back, % of what they pay"
          inputMode="decimal"
          autoComplete="off"
          required
          disabled={!enabled}
          needs="Type a percentage like 1 or 1.5."
          note={back > 0 ? `Someone who pays 100.00 earns ${amount(back)} in points.` : undefined}
          value={earn}
          onChange={(event) => form.setData('earn', event.target.value)}
        />
        <Field
          id="pointValue"
          label="One point pays, GH₵"
          inputMode="decimal"
          autoComplete="off"
          required
          disabled={!enabled}
          needs="Type an amount like 0.01."
          note="Points already earned change to this value when they are spent."
          value={pointValue}
          onChange={(event) => form.setData('pointValue', event.target.value)}
        />
        <Field
          id="expiryDays"
          label="Points expire after, days"
          inputMode="numeric"
          autoComplete="off"
          pattern="[0-9]{1,4}"
          disabled={!enabled}
          needs="Type a number of days, or 0 for never."
          note="0 means they never expire."
          value={form.data.expiryDays}
          onChange={(event) => form.setData('expiryDays', event.target.value)}
        />
        {(form.errors as Record<string, string>)['form'] && (
          <p role="alert" className="text-sm text-danger">
            {(form.errors as Record<string, string>)['form']}
          </p>
        )}
        <Button type="submit" look="primary" busy={form.processing}>
          Save points settings
        </Button>
      </form>
    </SidePanel>
  )
}
