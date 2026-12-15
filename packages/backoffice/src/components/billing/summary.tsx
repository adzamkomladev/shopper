import { STORE, SECOND_AND_THIRD, FOURTH_ON, BILLING_VAT_BPS } from "@shopper/core/billing/price";
import { formatGHS } from "@shopper/money";
import { Badge } from "@shopper/ui/components/badge";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@shopper/ui/components/card";
import { statementDay } from "../../lib/statements/format";
import type { BillingView } from "../../schemas/billing";

const STATUS = {
  active: { label: "Active", variant: "default" },
  past_due: { label: "Payment due", variant: "secondary" },
  read_only: { label: "Read-only", variant: "destructive" },
} as const;

/** The subscription's state and when the next invoice is raised. */
export function SubscriptionSummary({
  subscription,
}: {
  subscription: BillingView["subscription"];
}) {
  if (!subscription)
    return (
      <Card>
        <CardHeader>
          <CardTitle>No subscription</CardTitle>
          <CardDescription>This organisation is not billed by Shopper.</CardDescription>
        </CardHeader>
      </Card>
    );
  const status = STATUS[subscription.status];
  return (
    <Card>
      <CardHeader>
        <CardDescription>Subscription</CardDescription>
        <CardTitle className="flex items-center gap-3">
          Shopper <Badge variant={status.variant}>{status.label}</Badge>
        </CardTitle>
      </CardHeader>
      <CardContent className="text-sm text-muted-foreground">
        Next invoice on {statementDay(subscription.nextInvoiceOn)}. {formatGHS(STORE)} per store
        includes the first register. The second and third cost {formatGHS(SECOND_AND_THIRD)} each,
        then {formatGHS(FOURTH_ON)} each. Prices exclude {BILLING_VAT_BPS / 100}% VAT.
      </CardContent>
    </Card>
  );
}
