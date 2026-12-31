import { Link, router, useForm, usePage } from '@inertiajs/react'
import { Button, Choice, Field } from '@shopper/v2-webui/components/controls'
import { Welcome } from '../../components/welcome'
import { cedis } from '@shopper/v2-webui/lib/format'
import { routes } from '../../../types/routes'
import type { LicencePage } from '../../../types/inertia'

const terms = [
  { value: '1', label: 'One year' },
  { value: '3', label: 'Three years' },
]
const action =
  'flex min-h-12 items-center justify-center rounded-lg bg-brand px-4 font-medium text-on-brand hover:opacity-90'

export default function Licence({ shop, available, purchase, checking }: LicencePage) {
  const options = useForm({ years: '1', extraTerminals: '0' })
  const code = useForm({ request: '' })
  const error = usePage().props.errors['form']
  return (
    <Welcome title="Box licence">
      <p className="font-medium break-words">{shop}</p>
      {error && (
        <p role="alert" className="text-danger">
          {error}
        </p>
      )}
      {purchase && (
        <div className="grid gap-1 rounded-lg bg-sunk p-4">
          <p>
            {purchase.terminals} registers · {purchase.months} months of support
          </p>
          <p className="num text-2xl font-semibold">{cedis(purchase.amount)}</p>
          <p className="text-sm text-quiet">Includes {cedis(purchase.vat)} VAT</p>
        </div>
      )}
      {purchase?.issued ? (
        <a className={action} href={routes.licence.download.url()}>
          Download licence
        </a>
      ) : !available ? (
        <p role="status">Licence sales are unavailable. Contact Shopper support before paying.</p>
      ) : purchase?.paid ? (
        <form
          className="grid gap-4"
          onSubmit={(event) => {
            event.preventDefault()
            code.post(routes.licence.issue.url())
          }}
        >
          <p>
            Payment confirmed. Paste the code from the computer that will run your shop. The licence stays with that
            box.
          </p>
          <Field
            label="Box request code"
            required
            maxLength={2048}
            spellCheck={false}
            autoComplete="off"
            value={code.data.request}
            onChange={(event) => code.setData('request', event.target.value)}
          />
          <Button type="submit" look="primary" busy={code.processing}>
            Activate this box
          </Button>
        </form>
      ) : purchase ? (
        <>
          {checking && (
            <p role="status">Payment is still unconfirmed. If you have paid, check again before trying to pay.</p>
          )}
          {purchase.checkout && (
            <a className={action} href={purchase.checkout}>
              Pay with Paystack
            </a>
          )}
          <Link
            className="grid min-h-11 place-items-center font-medium text-brand"
            href={routes.licence.url({ query: { reference: purchase.id } })}
          >
            Check payment
          </Link>
        </>
      ) : (
        <form
          className="grid gap-4"
          onSubmit={(event) => {
            event.preventDefault()
            options.transform((data) => ({ years: Number(data.years), extraTerminals: Number(data.extraTerminals) }))
            options.post(routes.licence.buy.url())
          }}
        >
          <p>Includes five registers and ongoing use of this version. Choose how long you want updates and support.</p>
          <Choice
            label="Support"
            options={terms}
            value={options.data.years}
            onChange={(years) => options.setData('years', years)}
          />
          <Field
            label="Extra registers"
            inputMode="numeric"
            pattern="[0-9]{1,4}"
            required
            value={options.data.extraTerminals}
            onChange={(event) => options.setData('extraTerminals', event.target.value)}
          />
          <Button type="submit" look="primary" busy={options.processing}>
            Review total
          </Button>
          <p className="text-sm text-quiet">This fixes your licence options. You’ll see the total before paying.</p>
        </form>
      )}
      <Button onClick={() => router.post(routes.signOut.url())}>Sign out</Button>
    </Welcome>
  )
}
