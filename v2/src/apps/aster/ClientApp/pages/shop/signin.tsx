import { useChallenge } from '../../components/shop/challenge'
import { Link, useForm } from '@inertiajs/react'
import { Button, Field } from '@shopper/v2-webui/components/controls'
import { Refusal, ShopFrame } from '../../components/shop/frame'
import type { ShopLoginPage } from '../../../types/inertia'
import { routes } from '../../../types/routes'

export default function Signin({ shop, login }: ShopLoginPage) {
  const check = useChallenge(shop.challenge, 'signin')
  const phone = useForm({ phone: '' })
  const verify = useForm({ code: '' })
  const resend = useForm({})
  const args = { shop: shop.slug, id: login ?? '' }
  return (
    <ShopFrame shop={shop} title="My account">
      <section className="mx-auto mt-4 grid max-w-md gap-5 rounded-xl border border-line bg-surface p-5 sm:mt-16 sm:p-8">
        <h1 className="text-2xl font-semibold tracking-tight">{login ? 'Check your messages' : 'My account'}</h1>
        <Refusal />
        {login ? (
          <form
            className="grid gap-4"
            onSubmit={(event) => {
              event.preventDefault()
              verify.post(routes.shop.signin.verify.url(args), { onFinish: () => verify.reset() })
            }}
          >
            <p>Enter the six digits we sent to your phone. The code expires in ten minutes.</p>
            <Field
              label="Sign-in code"
              inputMode="numeric"
              autoFocus
              autoComplete="one-time-code"
              maxLength={6}
              pattern="[0-9]{6}"
              required
              value={verify.data.code}
              onChange={(event) => verify.setData('code', event.target.value)}
            />
            <Button type="submit" look="primary" busy={verify.processing}>
              Sign in
            </Button>
            <Button busy={resend.processing} onClick={() => resend.post(routes.shop.signin.resend.url(args))}>
              Send a new code
            </Button>
            {resend.recentlySuccessful && <p role="status">Use the most recent text.</p>}
            <Link
              className="grid min-h-11 place-items-center text-brand"
              href={routes.shop.signin.url({ shop: shop.slug })}
            >
              Use a different phone
            </Link>
          </form>
        ) : (
          <form
            className="grid gap-4"
            onSubmit={(event) => {
              event.preventDefault()
              phone.post(routes.shop.signin.start.url({ shop: shop.slug }), check.options)
            }}
          >
            <p>See your receipts and points, and save addresses for your next delivery.</p>
            <Field
              label="Phone number"
              type="tel"
              autoFocus
              autoComplete="tel"
              required
              placeholder="024 123 4567"
              value={phone.data.phone}
              onChange={(event) => phone.setData('phone', event.target.value)}
            />
            {check.widget}
            <Button type="submit" look="primary" disabled={check.waiting} busy={phone.processing}>
              Text my code
            </Button>
          </form>
        )}
      </section>
    </ShopFrame>
  )
}
