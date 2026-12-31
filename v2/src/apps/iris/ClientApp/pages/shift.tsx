import { Head, Link, router } from '@inertiajs/react'
import { Button, Key } from '@shopper/v2-webui/components/controls'
import { Shell } from '../components/shell'
import { Movements, TotalsReport, Variances } from '../components/shift/report'
import { when } from '@shopper/v2-webui/lib/format'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import { routes } from '../../types/routes'
import type { ShiftPage } from '../../types/inertia'

/** The Z report: what was stored when the shift closed. Nothing here can be changed. */
export default function Shift({ report, branch, openedBy, closedBy, approver }: ShiftPage) {
  const shifts = routes.shifts.url()
  return (
    <Shell ref={shortcuts({ 'Alt+H': () => router.visit(shifts), 'Alt+P': () => window.print() })}>
      <Head title="Z report" />
      <div className="h-full overflow-y-auto">
        <article className="mx-auto grid max-w-3xl gap-8 p-4 lg:p-6">
          <header className="flex flex-wrap items-start justify-between gap-4">
            <div>
              <h1 className="text-2xl font-semibold tracking-tight">Z report</h1>
              <p className="text-quiet">
                {[report.registerName, branch].filter(Boolean).join(', ')}
                <br />
                Opened {when(report.openedAt)} by {openedBy}
                <br />
                Closed {when(report.closedAt)} by {closedBy}
                {approver && `, approved by ${approver}`}
              </p>
            </div>
            <div className="flex gap-2 print:hidden">
              <Button onClick={() => window.print()} keys="Alt+P">
                Print
              </Button>
              <Link
                href={shifts}
                className="inline-flex min-h-11 items-center gap-2 rounded-lg bg-brand px-4 font-medium text-on-brand hover:opacity-90"
              >
                Shifts <Key>Alt+H</Key>
              </Link>
            </div>
          </header>
          <Variances variances={report.variances} />
          <TotalsReport totals={report} />
          {report.movements.length > 0 && (
            <section>
              <h2 className="mb-2 font-semibold">Drawer opened</h2>
              <Movements movements={report.movements} />
            </section>
          )}
          <p className="text-sm break-all text-quiet">
            Audit record {report.anchor.seq}: {report.anchor.hash}
          </p>
        </article>
      </div>
    </Shell>
  )
}
