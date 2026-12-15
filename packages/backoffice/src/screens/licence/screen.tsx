import { useSuspenseQuery } from "@tanstack/react-query";
import { Button } from "@shopper/ui/components/button";
import { Card, CardContent } from "@shopper/ui/components/card";
import { useShortcuts } from "@shopper/ui/hooks/shortcuts";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { formatDay } from "@shopper/utils";
import { Gate, OfflineNote } from "../../components/register/states";
import { BillingSkeleton } from "../../components/billing/states";
import { Activate, Move } from "../../components/licence/activate";
import { Buy } from "../../components/licence/buy";
import { Downloads } from "../../components/licence/downloads";
import { focusIfIdle } from "../../lib/focus";
import { licenceQuery } from "../../queries/licence/licence";

export function LicenceScreen() {
  const shortcuts = useShortcuts({
    P: () => document.getElementById("pay")?.click(),
    A: () => document.getElementById("request")?.focus(),
    D: () => document.getElementById("download")?.click(),
    M: () => document.getElementById("move")?.click(),
  });
  const online = useOnline();
  return (
    <div ref={shortcuts} className="flex max-w-3xl flex-col gap-6">
      <h1
        ref={focusIfIdle}
        tabIndex={-1}
        className="text-2xl font-semibold tracking-tight outline-none"
      >
        Downloads &amp; licence
      </h1>
      {!online && <OfflineNote>Reconnect to pay, activate or refresh your downloads.</OfflineNote>}
      <Gate need="billing.manage" what="licences" fallback={<BillingSkeleton />}>
        <Account />
      </Gate>
    </div>
  );
}

function Account() {
  const query = useSuspenseQuery(licenceQuery());
  const purchase = query.data.purchase;
  const licence = purchase?.licence;
  return (
    <>
      <Card>
        <CardContent className="flex flex-col items-start gap-3">
          {purchase?.status !== "paid" ? (
            <Buy offer={query.data} refresh={() => void query.refetch()} />
          ) : licence ? (
            <>
              <h2 className="text-lg font-semibold">{licence.site}</h2>
              <p>
                {licence.terminals} registers · Support until {formatDay(licence.maintenanceUntil)}
              </p>
              <Button key={licence.id} asChild>
                <a
                  id="download"
                  ref={focusIfIdle}
                  href={`data:application/json;charset=utf-8,${encodeURIComponent(JSON.stringify(licence, null, 2))}`}
                  download="licence.json"
                >
                  Download licence.json (D)
                </a>
              </Button>
              <Move key={`move-${licence.id}`} id={licence.id} />
            </>
          ) : (
            <Activate id={purchase.id} />
          )}
        </CardContent>
      </Card>
      {purchase?.status === "paid" && <Downloads />}
    </>
  );
}
