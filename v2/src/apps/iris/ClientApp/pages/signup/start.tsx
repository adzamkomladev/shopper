import { Link, useForm } from '@inertiajs/react'
import { Button, Choice, Field } from '@shopper/v2-webui/components/controls'
import { Welcome } from '../../components/welcome'
import type { SignupPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'

const offers = [
  { value: 'cloud', label: 'Cloud' },
  { value: 'box', label: 'Box' },
]

export default function Signup({ offer }: SignupPage) {
  const form = useForm({ name: '', email: '', shopName: '', shopCode: '', offer })
  const bind = (key: 'name' | 'email' | 'shopName' | 'shopCode') => ({
    required: true,
    value: form.data[key],
    onChange: (event: { target: { value: string } }) => form.setData(key, event.target.value),
  })
  return (
    <Welcome title="Set up your shop">
      <form
        className="grid gap-4"
        onSubmit={(event) => {
          event.preventDefault()
          form.post(routes.signup.start.url())
        }}
      >
        <Choice
          label="Where to run Shopper"
          value={form.data.offer}
          options={offers}
          onChange={(value) => form.setData('offer', value)}
        />
        <p className="text-sm text-quiet">
          {form.data.offer === 'cloud'
            ? 'Run your shop online with a monthly subscription.'
            : 'Run Shopper on a computer in your shop. Buy a licence after verifying your email.'}
        </p>
        <Field label="Your name" autoComplete="name" maxLength={120} {...bind('name')} />
        <Field label="Email" type="email" autoComplete="email" maxLength={254} {...bind('email')} />
        <Field label="Shop name" autoComplete="organization" maxLength={120} {...bind('shopName')} />
        <Field
          label="Shop code"
          note="Use a short name to sign in, for example ansa-foods."
          minLength={2}
          maxLength={80}
          problem={(form.errors as Record<string, string>)['form']}
          {...bind('shopCode')}
        />
        <Button type="submit" look="primary" busy={form.processing}>
          {form.processing ? 'Sending…' : 'Send verification link'}
        </Button>
      </form>
      <Link href={routes.signIn.url()} className="grid min-h-11 place-items-center font-medium text-brand">
        Sign in to an existing shop
      </Link>
    </Welcome>
  )
}
