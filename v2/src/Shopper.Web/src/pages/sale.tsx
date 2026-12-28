import { Head, Link, router } from '@inertiajs/react'
import { Printer } from 'lucide-react'
import { Button, Key } from '../components/controls'
import { Receipt } from '../components/receipt'
import { Shell } from '../components/shell'
import { Total } from '../components/total'
import { shortcuts } from '../lib/shortcuts'
import type { SalePage } from '../../types/inertia'

export default function Sale({ receipt, new: fresh }: SalePage) {
  const next = () => router.visit(fresh ? '/checkout' : '/sales')
  const print = () => window.print()
  return (
    <Shell at={fresh ? '/checkout' : '/sales'} ref={shortcuts({ Enter: next, F2: next, 'Ctrl+p': print })}>
      <Head title={receipt.header.receiptNumber ?? 'Sale'} />
      <div className="h-full overflow-y-auto">
        <div className="mx-auto grid min-h-full max-w-4xl content-center items-center gap-8 p-6 md:grid-cols-[1fr_auto] md:gap-16">
          <div className="grid gap-6">
            {fresh ? (
              <div>
                <p className="text-good font-medium">Sale saved as {receipt.header.receiptNumber}</p>
                <p className="mt-6 text-lg text-quiet">{receipt.change > 0 ? 'Give change' : 'Paid exactly'}</p>
                <p>
                  <Total value={receipt.change || receipt.paid} className="text-6xl lg:text-7xl" />
                </p>
              </div>
            ) : (
              <h1 className="num text-3xl font-semibold tracking-tight">{receipt.header.receiptNumber}</h1>
            )}
            <div className="flex flex-wrap gap-3">
              <Link
                href={fresh ? '/checkout' : '/sales'}
                className="inline-flex h-14 items-center gap-2 rounded-lg bg-brand px-6 text-lg font-medium text-on-brand hover:opacity-90"
              >
                {fresh ? 'Next customer' : 'Back to sales'} <Key>Enter</Key>
              </Link>
              <Button className="h-14 px-5" onClick={print}>
                <Printer size={18} aria-hidden /> Print
              </Button>
            </div>
          </div>
          <Receipt receipt={receipt} />
        </div>
      </div>
    </Shell>
  )
}
