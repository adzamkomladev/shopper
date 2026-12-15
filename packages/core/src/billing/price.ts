import { add, fromDecimal, mulQty, mulRate, type Money } from "@shopper/money";

export const STORE = fromDecimal("550");
export const SECOND_AND_THIRD = fromDecimal("300");
export const FOURTH_ON = fromDecimal("250");

/**
 * A month's price for an org with these registers per store: GHS 550 a store, its first register included; GHS 300
 * each for its second and third; GHS 250 each from its fourth.
 */
export function invoiceAmount(registersPerStore: number[]) {
  return registersPerStore.reduce<Money>(
    (total, registers) =>
      add(
        add(total, STORE),
        add(
          mulQty(SECOND_AND_THIRD, Math.min(Math.max(registers - 1, 0), 2) * 1000),
          mulQty(FOURTH_ON, Math.max(registers - 3, 0) * 1000),
        ),
      ),
    fromDecimal("0"),
  );
}

/** The Online Orders add-on for an on-prem shop (v1.5): GHS 400 a month for each site with it on. */
export const RELAY_ADDON = fromDecimal("400");

/** Ex-VAT, one store. Maintenance is mandatory at purchase and optional thereafter. */
export const BOX_LICENCE = fromDecimal("20000");
export const BOX_LICENCE_TERMS = { terminals: 5, maintenanceMonths: 12 } as const;
export const BOX_SUPPORT_RENEWAL = fromDecimal("6000");
export const BOX_PREPAY = fromDecimal("15000");
export const BOX_REGISTER = fromDecimal("3500");
export const BOX_SERVICES = {
  commissioning: fromDecimal("1500"),
  hardware: fromDecimal("6540"),
  spare: fromDecimal("3120"),
  migration: fromDecimal("2500"),
  hourly: fromDecimal("150"),
};

// Shopper's own supplier tariff, independent of the customer's retail VAT registration.
export const BILLING_VAT_BPS = 2000;
export function billingTotal(net: Money) {
  const vat = mulRate(net, BILLING_VAT_BPS);
  return { net, vat, amount: add(net, vat) };
}

export function boxQuote(extraTerminals = 0, years: 1 | 3 = 1) {
  const support = years === 3 ? BOX_PREPAY : BOX_SUPPORT_RENEWAL;
  const seats = mulQty(BOX_REGISTER, extraTerminals * 1000);
  return {
    ...billingTotal(add(add(BOX_LICENCE, seats), support)),
    terminals: BOX_LICENCE_TERMS.terminals + extraTerminals,
    maintenanceMonths: years * BOX_LICENCE_TERMS.maintenanceMonths,
  };
}
