import { money } from "@shopper/money";
import { Money } from "@shopper/ui/components/money";
import { Button } from "@shopper/ui/components/button";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { useBuy } from "../../queries/licence/licence";
import type { Offer } from "../../schemas/licence";

export function Buy({ offer, refresh }: { offer: Offer; refresh: () => void }) {
  const buy = useBuy();
  const online = useOnline();
  const terms = offer.purchase ?? offer;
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
      <p>
        <Money className="inline font-semibold" amount={money(terms.amount)} /> once for{" "}
        {terms.terminals} registers, including {terms.maintenanceMonths} months of updates and
        support.
      </p>
      <div className="flex flex-wrap gap-2">
        {offer.purchase && (
          <Button disabled={!online} onClick={refresh}>
            Check payment
          </Button>
        )}
        <Button id="pay" disabled={!online || buy.isPending} onClick={() => buy.mutate()}>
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
