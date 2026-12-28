import { amount, quantity } from '../lib/format'
import type { ReceiptDocument } from '../../types/inertia'

const TENDERS: Record<string, string> = {
  cash: 'Cash',
  card: 'Card',
  momo: 'Mobile money',
  credit: 'On account',
  loyalty: 'Points',
}

/** Draws a stored receipt as it was made. It adds nothing up. */
export function Receipt({ receipt }: { receipt: ReceiptDocument }) {
  const { header, taxSummary: tax } = receipt
  return (
    <article
      aria-label={`Receipt ${header.receiptNumber ?? ''}`}
      className="receipt num w-80 bg-paper px-5 py-6 text-[0.8125rem] leading-normal text-carbon shadow-lg shadow-carbon/10"
    >
      <header className="text-center">
        <p className="text-base font-semibold">{header.org}</p>
        <p>{header.branch}</p>
        {header.address && <p>{header.address}</p>}
        {header.tin && <p>TIN {header.tin}</p>}
      </header>
      <Cut />
      <Row name={header.receiptNumber ?? 'No number'} value={header.accraTime.slice(0, 16)} />
      <Row name={header.cashier} value={header.device} />
      <Cut />
      <ul className="grid gap-1.5">
        {receipt.lines.map((line, index) => (
          <li key={`${index}-${line.name}`}>
            <Row name={line.name} value={amount(line.gross)} />
            <p className="opacity-70">
              {quantity(line.quantityThousandths)} {line.unit === 'each' ? '' : line.unit} × {amount(line.unitPrice)}
              {line.discount > 0 && `, less ${amount(line.discount)}`}
            </p>
          </li>
        ))}
      </ul>
      <Cut />
      {receipt.cashRounding !== 0 && (
        <>
          <Row name="Subtotal" value={amount(receipt.gross)} />
          <Row name="Cash rounding" value={amount(receipt.cashRounding)} />
        </>
      )}
      <p className="flex justify-between text-base font-semibold">
        <span>Total, GH₵</span>
        <span>{amount(receipt.total)}</span>
      </p>
      {receipt.tenders.map((tender) => (
        <Row
          key={`${tender.kind}-${tender.amount}`}
          name={`${TENDERS[tender.kind] ?? tender.kind}${tender.last4 ? ` •••• ${tender.last4}` : ''}`}
          value={amount(tender.amount)}
        />
      ))}
      <Row name="Change" value={amount(receipt.change)} />
      <Cut />
      <Row name="Before tax" value={amount(tax.net)} />
      <Row name="NHIL" value={amount(tax.nhil)} />
      <Row name="GETFund" value={amount(tax.getfund)} />
      {tax.covid > 0 && <Row name="COVID levy" value={amount(tax.covid)} />}
      <Row name="VAT" value={amount(tax.vat)} />
      <Cut />
      <p className="text-center text-balance">{receipt.footer}</p>
    </article>
  )
}

const Cut = () => <hr className="my-3 border-t border-dashed border-carbon/40" />

function Row({ name, value }: { name: string; value: string }) {
  return (
    <p className="flex justify-between gap-3">
      <span className="min-w-0">{name}</span>
      <span className="shrink-0">{value}</span>
    </p>
  )
}
