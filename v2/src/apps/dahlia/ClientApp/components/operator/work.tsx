import { useForm } from '@inertiajs/react'
import { when } from '@shopper/v2-webui/lib/format'
import { Button, Choice } from '@shopper/v2-webui/components/controls'
import { routes } from '../../../types/routes'
import type { ReviewFile, TenantFile } from '../../../types/inertia'
import { Box } from './box'
import { SupportDesk } from './support'

const channels = [
  { value: 'stable', label: 'Stable' },
  { value: 'pilot', label: 'Pilot' },
]
const decisions = [
  { value: 'approved', label: 'Approve' },
  { value: 'rejected', label: 'Reject' },
]
const panel = 'grid min-w-0 content-start gap-4 rounded-xl border border-line bg-surface p-5'

export function Work({ file, update, read }: { file: TenantFile; update: boolean; read: boolean }) {
  const { shop, team, review, boxes } = file
  const owner = team.find((member) => member.owner && member.active)
  const form = useForm({ channel: shop.channel })
  return (
    <div className="grid items-start gap-5 lg:grid-cols-2">
      {read && (
        <section className={panel}>
          <h2 className="text-lg font-semibold">Shop details</h2>
          <div className="text-quiet wrap-anywhere">
            {shop.slug} · {shop.mode === 'relay' ? 'Box' : 'Cloud'} · {shop.channel}
          </div>
          <div>
            {shop.branches} {shop.branches === 1 ? 'branch' : 'branches'} · {shop.devices}{' '}
            {shop.devices === 1 ? 'register' : 'registers'}
          </div>
          {owner && <p className="wrap-anywhere">Owner · {owner.name}</p>}
          {update && (
            <form
              data-dirty={form.isDirty}
              className="grid gap-3 border-t border-line pt-4"
              onSubmit={(event) => {
                event.preventDefault()
                form.post(routes.platform.channel.url(shop.slug))
              }}
            >
              <Choice
                label="Release channel"
                options={channels}
                value={form.data.channel}
                onChange={(channel) => form.setData('channel', channel)}
              />
              <Button type="submit" busy={form.processing} disabled={shop.channel === form.data.channel}>
                Save channel
              </Button>
            </form>
          )}
        </section>
      )}
      {review && <Review key={review.version} file={review} slug={shop.slug} />}
      {boxes.map((box) => (
        <Box key={box.licence} {...{ box, update }} slug={shop.slug} />
      ))}
      {read && <SupportDesk file={file} />}
    </div>
  )
}

function Review({ file, slug }: { file: ReviewFile; slug: string }) {
  const form = useForm({ version: file.version, decision: '', note: '' })
  return (
    <section className={panel}>
      <h2 className="text-lg font-semibold">Business verification</h2>
      <div className="grid gap-1 wrap-anywhere">
        <strong className="text-brand">
          {file.status.replaceAll('_', ' ')} · Submission {file.version}
        </strong>
        <p>
          {file.name} · {file.registration}
        </p>
        {file.tinEnd && <p>TIN ending in {file.tinEnd}</p>}
        {file.bankEnd && (
          <p>
            {file.bank ? `Bank ${file.bank} · Account` : 'Bank account'} ending in {file.bankEnd}
          </p>
        )}
        {file.submitted && <p>Submitted {when(file.submitted)}</p>}
        {file.decided && <p>Decision {when(file.decided)}</p>}
        <p>{file.payouts ? 'Payout account linked' : 'Payout account not linked'}</p>
        {file.checks.map((check) => (
          <p key={check.name}>
            {check.name.replaceAll('_', ' ')} · {check.passed ? 'Passed' : 'Failed'} {check.reason}
          </p>
        ))}
        {file.expires && <p>Expires {file.expires}</p>}
        {file.note && <p>{file.note}</p>}
      </div>
      {file.status === 'in_review' && (
        <>
          {file.documents.map((document) => (
            <a
              key={document.id}
              className="flex min-h-11 items-center font-medium wrap-anywhere text-brand"
              href={routes.platform.document.url({ slug, id: document.id }, { query: { version: file.version } })}
            >
              Download {document.kind.replaceAll('_', ' ')}
              {document.director && ` · ${document.director} · Ending in ${document.cardEnd}`}
              {document.expires && ` · Expires ${document.expires}`}
            </a>
          ))}
          <form
            data-dirty={form.isDirty}
            className="grid gap-4 border-t border-line pt-4"
            onSubmit={(event) => {
              event.preventDefault()
              form.post(routes.platform.decide.url(slug))
            }}
          >
            <Choice
              label="Decision"
              value={form.data.decision}
              options={decisions}
              onChange={(decision) => form.setData('decision', decision)}
            />
            <label className="grid gap-1 font-medium">
              Note for the owner
              <textarea
                rows={3}
                className="min-h-16 w-full rounded-lg border border-field bg-surface px-3 py-2 font-normal"
                maxLength={1000}
                value={form.data.note}
                required={form.data.decision === 'rejected'}
                onChange={(event) => form.setData('note', event.target.value)}
              />
            </label>
            <Button type="submit" look="primary" disabled={!form.data.decision} busy={form.processing}>
              Record decision
            </Button>
          </form>
        </>
      )}
    </section>
  )
}
