import { useForm } from '@inertiajs/react'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Welcome } from '../../components/welcome'
import type { InvitationPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'

export default function Invitation({ id, token, shop, email, role }: InvitationPage) {
  const form = useForm({ token, name: '', password: '' })
  return (
    <Welcome title={`Join ${shop}`}>
      <div className="grid gap-1 wrap-anywhere">
        <p>
          Your role will be <strong className="font-semibold">{role}</strong>.
        </p>
        <p className="text-quiet">You’ll sign in with {email} and the password you choose here.</p>
      </div>
      <form
        className="grid gap-4"
        aria-busy={form.processing}
        onSubmit={(event) => {
          event.preventDefault()
          if (form.processing) return
          form.post(routes.invitation.accept.url(id), {
            onError: () => form.reset('password'),
            onNetworkError: () => {
              form.setError('password', 'The shop did not answer. Check your connection, then try again.')
              return false
            },
          })
        }}
      >
        <Field
          label="Name"
          needs="Enter your name."
          autoComplete="name"
          autoFocus
          maxLength={120}
          required
          value={form.data.name}
          onChange={(event) => form.setData('name', event.target.value)}
        />
        <Field
          label="Password"
          note="Use at least 12 characters."
          needs="Use 12 to 128 characters."
          type="password"
          autoComplete="new-password"
          minLength={12}
          maxLength={128}
          required
          value={form.data.password}
          onChange={(event) => form.setData('password', event.target.value)}
          problem={(form.errors as Record<string, string>)['form'] ?? form.errors.password}
        />
        <Button type="submit" look="primary" busy={form.processing}>
          {form.processing ? 'Joining…' : 'Join shop'}
        </Button>
      </form>
    </Welcome>
  )
}
