import { Head, useForm, usePage } from '@inertiajs/react'
import { Button } from '@shopper/v2-webui/components/controls'
import { Shell } from '../components/shell'
import { useArrivals } from '../lib/arrivals'
import { time, when } from '@shopper/v2-webui/lib/format'
import { routes } from '../../types/routes'
import type { BranchChoice, RegisterRow, TillsPage } from '../../types/inertia'

type TillCode = { code: string; expiresAt: string }

export default function Tills({ tills = [], branches, address }: TillsPage) {
  const mark = useArrivals(tills.map((till) => till.id))
  const code = usePage().flash['tillCode'] as TillCode | undefined
  return (
    <Shell>
      <Head title="Tills" />
      <div className="grid h-full content-start overflow-y-auto lg:grid-cols-[minmax(0,1fr)_25rem] lg:content-stretch">
        <section aria-labelledby="tills" className="max-lg:order-2">
          <h1 id="tills" className="px-4 pt-6 pb-3 text-2xl font-semibold tracking-tight lg:px-6">
            Tills
          </h1>
          {tills.length === 0 ? (
            <p className="px-4 text-quiet lg:px-6">No tills yet. Add the first one with a code.</p>
          ) : (
            <ul className="border-t border-line">
              {tills.map((till) => (
                <Row key={till.id} till={till} mark={mark(till.id)} />
              ))}
            </ul>
          )}
        </section>
        <section
          aria-label="Add a till"
          className="border-line bg-surface p-4 max-lg:border-b lg:overflow-y-auto lg:border-l lg:p-6"
        >
          {code ? <Code code={code} address={address} /> : <Add branches={branches} />}
        </section>
      </div>
    </Shell>
  )
}

function Row({ till, mark }: { till: RegisterRow; mark: string }) {
  return (
    <li
      className={`grid min-h-16 grid-cols-[minmax(0,1fr)_auto] items-center gap-4 border-b border-line px-4 py-2 lg:px-6 ${mark}`}
    >
      <span className="min-w-0">
        <span className="block truncate font-medium">
          <span className="num">{till.code}</span> · {till.name}
        </span>
        <span className="block truncate text-sm text-quiet">
          {till.branch}
          {till.browser && ', in a browser'}
        </span>
      </span>
      <span className="text-right text-sm text-quiet">
        {till.lastSale ? `Last sale ${when(till.lastSale)}` : 'No sales yet'}
      </span>
    </li>
  )
}

function Add({ branches }: { branches: BranchChoice[] }) {
  const form = useForm({ branchId: branches[0]?.id ?? '' })
  const problem = (form.errors as Record<string, string>)['form']
  return (
    <form
      className="grid gap-5"
      onSubmit={(event) => {
        event.preventDefault()
        form.post(routes.tills.code.url())
      }}
    >
      <div className="grid gap-1">
        <h2 className="text-lg font-semibold">Add a till</h2>
        <p className="text-quiet">Install Shopper on the new till, then type the code you get here.</p>
      </div>
      {branches.length > 1 && (
        <label className="grid gap-1.5 text-sm font-medium">
          Branch
          <select
            value={form.data.branchId}
            onChange={(event) => form.setData('branchId', event.target.value)}
            className="h-11 rounded-lg border border-field bg-surface px-3 text-base font-normal"
          >
            {branches.map((branch) => (
              <option key={branch.id} value={branch.id}>
                {branch.name}
              </option>
            ))}
          </select>
        </label>
      )}
      {problem && (
        <p role="alert" className="text-sm text-danger">
          {problem}
        </p>
      )}
      <Button type="submit" look="primary" busy={form.processing} className="h-12 sm:max-lg:w-fit sm:max-lg:px-8">
        Get a code
      </Button>
    </form>
  )
}

/** The code is shown once and works once. Only its hash is kept, so it cannot be looked up again. */
function Code({ code, address }: { code: TillCode; address: string }) {
  return (
    <div role="status" className="grid gap-5">
      <h2 className="text-lg font-semibold">Type this on the new till</h2>
      <div>
        <p className="text-sm text-quiet">Shop’s address</p>
        <p className="text-lg font-medium break-all">{address}</p>
      </div>
      <div>
        <p className="text-sm text-quiet">Code</p>
        <p className="num text-5xl font-semibold tracking-wider">{code.code}</p>
        <p className="mt-1 text-sm text-quiet">Works once, until {time(code.expiresAt)}.</p>
      </div>
    </div>
  )
}
