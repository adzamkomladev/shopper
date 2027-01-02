import { Head, Link } from '@inertiajs/react'
import { Button, Key } from '@shopper/v2-webui/components/controls'
import { RegisterSetup } from '../components/register-setup'
import { Shell } from '../components/shell'
import { ApproveClose, CountDrawer } from '../components/shift/count'
import { DrawerForms, OpenShift } from '../components/shift/forms'
import { difference, Movements, TotalsReport } from '../components/shift/report'
import { amount, when } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { show } from '../lib/visit'
import { routes } from '../../types/routes'
import type { ClosedShift, ShiftsPage } from '../../types/inertia'

const focus = (id: string) => () => document.getElementById(id)?.focus()

export default function Shifts({ register, ...page }: ShiftsPage) {
  const { shift, totals, mayReadTotals } = page
  if (!register)
    return (
      <Shell>
        <Head title="Shift" />
        <RegisterSetup branches={page.branches} />
      </Shell>
    )
  const counted = shift?.counted
  const readTotals = () => show(routes.shifts.url(), { x: totals ? undefined : 'true' }, ['totals'])
  const keys = {
    'Alt+1': focus('drop'),
    'Alt+2': focus('no_sale-reason'),
    'Alt+3': focus('count'),
    ...(shift && mayReadTotals && !counted && { 'Alt+X': readTotals }),
  }
  return (
    <Shell
      ref={shortcuts(keys)}
      aside={
        <Link
          href={routes.checkout.url()}
          className="hidden min-h-11 items-center gap-2 rounded-lg px-2 text-sm text-quiet hover:bg-sunk hover:text-ink xl:flex"
        >
          Checkout <Key>Alt+S</Key>
        </Link>
      }
    >
      <Head title="Shift" />
      <div className="grid h-full content-start overflow-y-auto lg:grid-cols-[minmax(0,1fr)_25rem] lg:content-stretch">
        <div className="grid content-start gap-8 p-4 max-lg:order-2 lg:overflow-y-auto lg:p-6">
          <header>
            <h1 className="text-2xl font-semibold tracking-tight">
              {!shift ? 'No shift is open' : counted ? 'Counted, not closed yet' : 'Shift open'}
            </h1>
            <p className="text-quiet">
              {register.name}, {register.branch}
              {shift && ` · opened ${when(shift.openedAt)} by ${shift.openedBy} with ${amount(shift.float)}`}
            </p>
          </header>
          {shift && !counted && <DrawerForms shiftId={shift.id} />}
          {shift && mayReadTotals && !counted && (
            <section aria-label="Totals so far" className="grid gap-4">
              <Button onClick={readTotals} aria-expanded={!!totals} keys="Alt+X" className="justify-self-start">
                {totals ? 'Hide the X report' : 'Show the X report'}
              </Button>
              {totals && <TotalsReport totals={totals} />}
            </section>
          )}
          {!!shift?.movements.length && (
            <section>
              <h2 className="mb-2 font-semibold">Drawer opened</h2>
              <Movements movements={shift.movements} />
            </section>
          )}
          <Closed shifts={page.closed} />
        </div>
        <aside
          aria-label={shift ? 'Close the shift' : 'Open a shift'}
          className="border-line bg-surface p-4 max-lg:border-b lg:overflow-y-auto lg:border-l lg:p-6"
        >
          {!shift ? (
            <OpenShift />
          ) : counted ? (
            <ApproveClose shift={shift} managers={page.managers} />
          ) : (
            <CountDrawer key={shift.id} shiftId={shift.id} faces={page.faces} />
          )}
        </aside>
      </div>
    </Shell>
  )
}

function Closed({ shifts }: { shifts: ClosedShift[] }) {
  if (shifts.length === 0) return null
  return (
    <section>
      <h2 className="mb-2 font-semibold">Closed shifts</h2>
      <ul className="border-t border-line">
        {shifts.map((shift) => (
          <li key={shift.id} className="border-b border-line">
            <Link
              href={routes.shifts.show.url(shift.id)}
              className="flex min-h-14 items-center justify-between gap-4 py-2 hover:bg-sunk"
            >
              <span className="min-w-0">
                <span className="block font-medium">{when(shift.closedAt)}</span>
                <span className="block truncate text-sm text-quiet">{shift.closedBy}</span>
              </span>
              <span className="num text-sm">Cash: {difference(shift.variance)}</span>
            </Link>
          </li>
        ))}
      </ul>
    </section>
  )
}
