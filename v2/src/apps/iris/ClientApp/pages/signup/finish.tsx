import { useForm } from '@inertiajs/react'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Welcome } from '../../components/welcome'
import type { FinishPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'

export default function Finish({ owner, id, token }: FinishPage) {
  const form = useForm({ token, password: '', shopCode: owner.shopCode })
  return (
    <Welcome title={owner.shopName}>
      <p className="break-words">You’ll sign in with {owner.email} and the shop code below.</p>
      <form
        className="grid gap-4"
        onSubmit={(event) => {
          event.preventDefault()
          form.post(routes.signup.finish.url(id), { onError: () => form.reset('password') })
        }}
      >
        <Field
          label="Shop code"
          maxLength={80}
          required
          value={form.data.shopCode}
          onChange={(event) => form.setData('shopCode', event.target.value)}
        />
        <Field
          label="Choose a password"
          note="Use at least 12 characters."
          type="password"
          autoComplete="new-password"
          minLength={12}
          maxLength={128}
          required
          value={form.data.password}
          onChange={(event) => form.setData('password', event.target.value)}
          problem={(form.errors as Record<string, string>)['form']}
        />
        <Button type="submit" look="primary" busy={form.processing}>
          {form.processing ? 'Creating your shop…' : 'Create my shop'}
        </Button>
      </form>
    </Welcome>
  )
}
