import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { formatGHS, money, sub } from "@shopper/money";
import { Money } from "@shopper/ui/components/money";
import { Input } from "@shopper/ui/components/input";
import { Label } from "@shopper/ui/components/label";
import { Checkbox } from "@shopper/ui/components/checkbox";
import { Button } from "@shopper/ui/components/button";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { licenceQuery, useBuy } from "../../queries/licence/licence";
import type { Offer } from "../../schemas/licence";

export function Buy({ offer, refresh }: { offer: Offer; refresh: () => void }) {
  const buy = useBuy();
  const online = useOnline();
  const [extra, setExtra] = useState("0");
  const [prepay, setPrepay] = useState(false);
  const options = { extraTerminals: Number(extra), years: prepay ? 3 : 1 };
  const valid = /^\d{1,4}$/.test(extra);
  const quote = useQuery({ ...licenceQuery(options), enabled: valid && !offer.purchase });
  const terms = offer.purchase ?? (valid && quote.data);
  const prices = offer.prices;
  return (
    <>
      <h2 className="text-lg font-semibold">
        {offer.purchase ? "Confirming your payment" : "Box licence"}
      </h2>
      {offer.purchase && (
        <p role="status">
          If you’ve paid, check again in a moment. Otherwise, return to Paystack to finish.
        </p>
      )}
      {!offer.purchase && (
        <>
          <p>
            One store, up to {offer.terminals} registers: {formatGHS(money(prices.site))}. Required
            first year of support and updates: {formatGHS(money(prices.annual))}. Prices exclude
            VAT.
          </p>
          <Label htmlFor="extra">Additional registers</Label>
          <div className="flex items-center gap-3">
            <Input
              className="w-24"
              id="extra"
              type="number"
              min={0}
              max={9999}
              value={extra}
              aria-invalid={!valid}
              onChange={(event) => setExtra(event.target.value)}
            />
            <span>{formatGHS(money(prices.seat))} each</span>
          </div>
          {!valid && <p role="alert">Enter a whole number from 0 to 9,999.</p>}
          <Label htmlFor="prepay">
            <Checkbox
              id="prepay"
              checked={prepay}
              onCheckedChange={(checked) => setPrepay(checked === true)}
            />
            Prepay three years of support for {formatGHS(money(prices.prepay))} instead
          </Label>
        </>
      )}
      {terms ? (
        <div aria-live="polite">
          <p>
            {terms.terminals} registers · {terms.maintenanceMonths} months of support and updates
          </p>
          <p>
            {formatGHS(sub(money(terms.amount), money(terms.vat)))} + {formatGHS(money(terms.vat))}{" "}
            VAT
          </p>
          <p>
            Due now: <Money className="inline font-semibold" amount={money(terms.amount)} />
          </p>
        </div>
      ) : quote.error ? (
        <Button variant="outline" onClick={() => void quote.refetch()}>
          Retry quote
        </Button>
      ) : (
        valid && <p role="status">Calculating total…</p>
      )}
      <div className="flex flex-wrap gap-2">
        {offer.purchase && (
          <Button disabled={!online} onClick={refresh}>
            Check payment
          </Button>
        )}
        <Button
          id="pay"
          disabled={!online || !terms || buy.isPending}
          onClick={() => buy.mutate(options)}
        >
          {buy.isPending ? "Opening checkout…" : "Pay with Paystack (P)"}
        </Button>
      </div>
      {buy.error && (
        <p role="alert" className="text-destructive">
          {buy.error.message}
        </p>
      )}
    </>
  );
}
