// Produces print.json from v1's own encoder: the exact bytes v1 sends a printer for the golden day and for the receipts
// that are easy to get wrong. Run from the v1 repository root: bun v2/tests/fixtures/v1/print.ts
import { readFileSync, writeFileSync } from "node:fs";
import { encodeAccountPayment } from "../../../../packages/hardware/src/escpos/payment";
import { encodeReceipt } from "../../../../packages/hardware/src/escpos/receipt";
import { encodeTestPage } from "../../../../packages/hardware/src/escpos/shift";
import { printerProfiles } from "../../../../packages/hardware/src/profiles";
import type { AccountPaymentSlip, PaperMm, PrinterModel } from "../../../../packages/hardware/src/types";

const golden = JSON.parse(readFileSync(new URL("golden.json", import.meta.url), "utf8"));
const receipts = Object.fromEntries(golden.sales.map((s: any) => [s.name, s.tillReceipt]));
const base = receipts["three way split"];
const base64 = (bytes: Uint8Array) => Buffer.from(bytes).toString("base64");

const print = (
  name: string,
  receipt: any,
  { model = "epson", paperMm = 80, reprint = false, openDrawer = false }: Partial<{ model: PrinterModel; paperMm: PaperMm; reprint: boolean; openDrawer: boolean }> = {},
) => ({
  name, receipt, model, paperMm, reprint, openDrawer,
  bytes: base64(encodeReceipt(receipt, { profile: printerProfiles[model], paperMm, reprint, openDrawer })),
});

const buyer = { ...base, buyer: { name: "Esi Trading Ltd", tin: "C0012345678" } };
const refund = (tender: object) => ({
  ...base, kind: "refund", refundOf: "BR01-T01-000006", paid: 0, change: 0, tenders: [{ ...base.tenders[0], ...tender }],
});
const awkward = {
  ...base,
  header: { ...base.header, org: "Épicerie Kɔkɔɔ ₵ & Sons of Makola Junction", address: "12 Liberation Road, beside the very long market hall, Accra" },
  lines: base.lines.map((line: any) => ({ ...line, name: "Crème brûlée “Grande” \u001b@ tin with a name far too long for any paper ₵5" })),
};
const slip: AccountPaymentSlip = {
  shopName: "Makola Fresh Market", registerName: "Front till", customerName: "Auntie Esi Chop Bar", method: "cash",
  amount: 12_345_600, reference: null, at: "2026-10-22 14:05", cashierName: "Efua Mensah",
};
const account = (name: string, change: Partial<AccountPaymentSlip>, model: PrinterModel, paperMm: PaperMm) => ({
  name, model, paperMm, slip: { ...slip, ...change },
  bytes: base64(encodeAccountPayment({ ...slip, ...change }, { profile: printerProfiles[model], paperMm })),
});

writeFileSync(
  new URL("print.json", import.meta.url),
  JSON.stringify(
    {
      receipts: [
        ...golden.sales.map((s: any) => print(s.name, s.tillReceipt, { openDrawer: s.tillReceipt.tenders.some((t: any) => t.kind === "cash") })),
        print("reprint on narrow paper", base, { model: "bixolon", paperMm: 58, reprint: true }),
        print("a VAT buyer", buyer),
        print("a VAT buyer on narrow paper", buyer, { model: "xprinter", paperMm: 58 }),
        print("cash credit note", refund({ kind: "cash", reference: null, approvalCode: null, phone: null }), { openDrawer: true }),
        print("card credit note", refund({ kind: "card", reference: "REF-1", approvalCode: null, phone: null }), { model: "xprinter" }),
        print("signed by the tax authority", { ...base, fiscal: { sdcId: "SDC001", counter: 42, qr: "https://evat.example/verify?c=42" } }),
        print("a shop not registered for VAT", { ...base, header: { ...base.header, vatInvoice: false, tin: null } }),
        print("a day with the COVID levy", { ...base, taxSummary: { ...base.taxSummary, covid: 1_200 } }),
        print("names no printer can print", awkward, { paperMm: 58 }),
      ],
      slips: [
        account("cash", {}, "epson", 80),
        account("MoMo on narrow paper", { method: "momo", reference: "MP2610221405" }, "bixolon", 58),
      ],
      tests: (["epson", "xprinter", "bixolon"] as const).map((model) => ({
        model, paperMm: 58, connection: "192.168.1.50:9100",
        bytes: base64(encodeTestPage(printerProfiles[model], 58, model, "192.168.1.50:9100")),
      })),
    },
    null,
    1,
  ) + "\n",
);
