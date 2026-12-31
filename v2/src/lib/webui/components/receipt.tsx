import { amount, PAID_BY, quantity } from '../lib/format'
type ReceiptDocument = {
  header: {
    org: string
    branch: string
    address: string | null
    tin: string | null
    receiptNumber: string | null
    accraTime: string
    cashier: string
    device: string
    vatInvoice: boolean
  }
  taxSummary: { net: number; nhil: number; getfund: number; covid: number; vat: number }
  buyer: { name: string; tin: string } | null
  lines: { name: string; gross: number; quantityThousandths: number; unit: string; unitPrice: number; discount: number }[]
  tenders: { kind: string; amount: number; last4: string | null }[]
  kind: string
  footer: string
  refundOf: string | null
  gross: number
  cashRounding: number
  total: number
  change: number
}

type ReceiptStamp = { device: string; counter: number; signature: string; image: string | null }

/** Draws a stored receipt as it was made. It adds nothing up. */
export function Receipt({ receipt, stamp }: { receipt: ReceiptDocument; stamp: ReceiptStamp | null }) {
  const { header, taxSummary: tax, buyer } = receipt
  const refund = receipt.kind === 'refund'
  return (
    <article
      aria-label={`${refund ? 'Credit note' : 'Receipt'} ${header.receiptNumber ?? ''}`}
      className="receipt num w-80 bg-paper px-5 py-6 text-[0.8125rem] leading-normal text-carbon shadow-lg shadow-carbon/10"
    >
      <header className="text-center">
        <p className="text-base font-semibold">{header.org}</p>
        <p>{header.branch}</p>
        {header.address && <p>{header.address}</p>}
        {header.tin && <p>TIN {header.tin}</p>}
      </header>
      <p className="mt-3 text-center font-semibold">
        {refund ? 'CREDIT NOTE' : header.vatInvoice ? 'VAT INVOICE' : 'RECEIPT'}
        {receipt.refundOf && <span className="block font-normal">for {receipt.refundOf}</span>}
      </p>
      <Cut />
      {buyer && <Row name={buyer.name} value={buyer.tin} />}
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
        <span>{refund ? 'Refunded' : 'Total'}, GH₵</span>
        <span>{amount(receipt.total)}</span>
      </p>
      {refund && receipt.gross + receipt.cashRounding > receipt.total && (
        <Row name="Back on account or in points" value={amount(receipt.gross + receipt.cashRounding - receipt.total)} />
      )}
      {receipt.tenders.map((tender) => (
        <Row
          key={`${tender.kind}-${tender.amount}`}
          name={`${PAID_BY[tender.kind] ?? tender.kind}${tender.last4 ? ` •••• ${tender.last4}` : ''}`}
          value={amount(tender.amount)}
        />
      ))}
      {!refund && <Row name="Change" value={amount(receipt.change)} />}
      <Cut />
      <Row name="Before tax" value={amount(tax.net)} />
      <Row name="NHIL" value={amount(tax.nhil)} />
      <Row name="GETFund" value={amount(tax.getfund)} />
      {tax.covid > 0 && <Row name="COVID levy" value={amount(tax.covid)} />}
      <Row name="VAT" value={amount(tax.vat)} />
      <Cut />
      {stamp && (
        <div className="mb-3 grid justify-items-center text-center wrap-anywhere">
          {stamp.image && <img src={stamp.image} width={176} height={176} alt="Scan to verify this E-VAT document" />}
          <p>
            E-VAT {stamp.device} #{stamp.counter}
          </p>
          <p>{stamp.signature}</p>
        </div>
      )}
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
