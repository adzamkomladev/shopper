import { Head, Link, router, usePage } from '@inertiajs/react'
import { Download, Printer, Undo2 } from 'lucide-react'
import { Button, Key } from '@shopper/v2-webui/components/controls'
import { Receipt } from '@shopper/v2-webui/components/receipt'
import { Shell } from '../components/shell'
import { Total } from '../components/total'
import { shortcuts } from '@shopper/v2-webui/lib/shortcuts'
import type { SalePage } from '../../types/inertia'

/** What the cashier does next with a refund. */
const BACK: Record<string, string> = {
  cash: 'Give this back in cash',
  card: 'Refunded on the card machine',
  momo: 'MoMo refund recorded. Check wallet status before paying again.',
}

export default function Sale({ receipt, pdf, stamp }: SalePage) {
  const page = usePage()
  const fresh = page.flash['saved'] === page.url
  const { viewer } = page.props
  const number = receipt.header.receiptNumber
  const refund = receipt.kind === 'refund'
  const home = fresh ? '/checkout' : refund ? '/refunds' : '/sales'
  const next = () => router.visit(home)
  const owed = refund ? receipt.total : receipt.change
  const print = () => window.print()
  return (
    <Shell
      at={refund ? '/refunds' : home}
      ref={shortcuts({
        Enter: next,
        F2: next,
        'Ctrl+p': print,
        'Alt+D': () => document.getElementById('download')?.click(),
      })}
    >
      <Head title={number ?? 'Sale'} />
      <div className="h-full overflow-y-auto">
        <div className="mx-auto grid min-h-full max-w-4xl content-center items-center gap-8 p-6 md:grid-cols-[auto_1fr] md:gap-16">
          {/* The amount on the right, where it was while they paid, as on the till. */}
          <div className="grid gap-6 md:order-last">
            {fresh ? (
              <div>
                <p className="text-good">
                  {refund ? 'Refund' : 'Sale'} saved as {number}
                </p>
                <p className="mt-6 text-2xl font-semibold">
                  {refund
                    ? owed === 0
                      ? 'Nothing to hand over'
                      : BACK[receipt.tenders[0]?.kind ?? 'cash']
                    : owed > 0
                      ? 'Give this change'
                      : 'Paid exactly'}
                </p>
                <p>
                  <Total value={refund ? owed : owed || receipt.paid} className="text-6xl lg:text-7xl" />
                </p>
              </div>
            ) : (
              <h1 className="num text-3xl font-semibold tracking-tight">{number}</h1>
            )}
            <div className="flex flex-wrap gap-3">
              <Link
                href={home}
                className="inline-flex h-14 items-center gap-2 rounded-lg bg-brand px-6 text-lg font-medium text-on-brand hover:opacity-90"
              >
                {fresh ? 'Next customer' : refund ? 'Another return' : 'Back to sales'} <Key>Enter</Key>
              </Link>
              <Button className="h-14 px-5" onClick={print}>
                <Printer size={18} aria-hidden /> Print
              </Button>
              {pdf && (
                <a
                  id="download"
                  href={pdf}
                  download
                  className="inline-flex h-14 items-center gap-2 rounded-lg border border-line bg-surface px-5 font-medium hover:bg-sunk"
                >
                  <Download size={18} aria-hidden /> Download PDF <Key>Alt+D</Key>
                </a>
              )}
              {!fresh && !refund && viewer.mayRefund && number && (
                <Link
                  href={`/refunds?receipt=${number}`}
                  className="inline-flex h-14 items-center gap-2 rounded-lg border border-line bg-surface px-5 font-medium hover:bg-sunk"
                >
                  <Undo2 size={18} aria-hidden /> Take goods back
                </Link>
              )}
            </div>
          </div>
          <Receipt receipt={receipt} stamp={stamp} />
        </div>
      </div>
    </Shell>
  )
}
