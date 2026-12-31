import { useForm } from '@inertiajs/react'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { when } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { RelayRow } from '../../../types/inertia'

export function Box({ box, slug, update }: { box: RelayRow; slug: string; update: boolean }) {
  const form = useForm({ licence: box.licence, request: '', action: '' })
  const save = (action: string) => {
    form.transform((data) => ({ ...data, action }))
    form.post(routes.platform.relay.url(slug), { onFinish: () => form.reset() })
  }
  return (
    <section className="grid min-w-0 content-start gap-4 rounded-xl border border-line bg-surface p-5">
      <h2 className="text-lg font-semibold">Box · {box.site}</h2>
      <p className="text-quiet wrap-anywhere">{box.licence}</p>
      <div>
        <p>
          {!box.active
            ? 'Revoked'
            : !box.enrolled
              ? 'Not enrolled'
              : box.online
                ? 'Online orders enabled'
                : 'Online orders paused'}
        </p>
        {box.until && <p>Support until {box.until}</p>}
        {box.lastSeen && <p>Last seen {when(box.lastSeen)}</p>}
        {box.lag !== null && <p>Publish lag {box.lag} ms</p>}
      </div>
      {update && box.active && (
        <>
          {box.enrolled ? (
            <>
              <Button busy={form.processing} onClick={() => save(box.online ? 'pause' : 'resume')}>
                {box.online ? 'Pause online orders' : 'Resume online orders'}
              </Button>
              <Button
                look="danger"
                busy={form.processing}
                onBlur={() => form.setData('action', '')}
                onClick={() => {
                  if (form.data.action === 'revoke') save('revoke')
                  else form.setData('action', 'revoke')
                }}
              >
                {form.data.action === 'revoke' ? 'Press again to revoke' : 'Revoke relay'}
              </Button>
            </>
          ) : (
            <Button onClick={() => save('enrol')} busy={form.processing}>
              Enrol relay
            </Button>
          )}
        </>
      )}
      {update && box.movable && (
        <details>
          <summary className="min-h-11 cursor-pointer py-3 font-medium">Move licence</summary>
          <form
            data-dirty={form.isDirty}
            className="grid gap-3"
            onSubmit={(event) => {
              event.preventDefault()
              save('move')
            }}
          >
            <Field
              label="Replacement box request code"
              required
              maxLength={2048}
              value={form.data.request}
              onChange={(event) => form.setData('request', event.target.value)}
            />
            <label className="flex min-h-11 items-center gap-3">
              <input type="checkbox" required />
              Revoke the old licence and relay.
            </label>
            <Button type="submit" busy={form.processing}>
              Move to replacement box
            </Button>
          </form>
        </details>
      )}
    </section>
  )
}
