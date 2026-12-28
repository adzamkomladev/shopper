import { Head, useForm } from '@inertiajs/react'
import { Button, Field } from '../components/controls'
import { routes } from '../../types/routes'
import type { SignInPage } from '../../types/inertia'

export default function SignIn({ shop }: SignInPage) {
  const form = useForm({ email: '', password: '' })
  const problem = (form.errors as Record<string, string>)['form']
  const query = typeof window === 'undefined' ? '' : window.location.search
  return (
    <div className="grid min-h-dvh lg:grid-cols-[minmax(0,5fr)_minmax(0,7fr)]">
      <Head title="Sign in" />
      <div className="flex flex-col gap-6 bg-[oklch(0.3981_0.0598_208.13)] p-6 text-paper lg:p-12">
        <img src="/icon.svg" alt="Shopper" className="size-9 rounded-lg ring-1 ring-paper/30" />
        <p className="max-w-[14ch] text-3xl leading-tight font-semibold tracking-tight text-balance lg:my-auto lg:pb-9 lg:text-5xl">
          {shop ?? 'No shop here yet'}
        </p>
      </div>
      <form
        className="mx-auto flex w-full max-w-sm flex-col justify-center gap-5 p-6"
        onSubmit={(event) => {
          event.preventDefault()
          form.post(routes.signIn.store.url() + query.replace('ReturnUrl', 'returnUrl'), {
            onError: () => form.reset('password'),
          })
        }}
      >
        <h1 className="text-2xl font-semibold tracking-tight">Sign in</h1>
        <Field
          label="Email"
          needs="Type your email address."
          type="email"
          autoComplete="username"
          autoFocus
          required
          value={form.data.email}
          onChange={(event) => form.setData('email', event.target.value)}
        />
        <Field
          label="Password"
          needs="Type your password."
          type="password"
          autoComplete="current-password"
          required
          problem={problem}
          value={form.data.password}
          onChange={(event) => form.setData('password', event.target.value)}
        />
        <Button type="submit" look="primary" busy={form.processing} className="h-12">
          {form.processing ? 'Signing in…' : 'Sign in'}
        </Button>
      </form>
    </div>
  )
}
