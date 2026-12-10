import { RadioTowerIcon } from "lucide-react";
import { CellLines, EmptyList } from "@shopper/backoffice/kit";
import { Skeleton } from "@shopper/ui/components/skeleton";
import { DataTableSkeleton } from "@shopper/ui/components/table/skeleton";
import { FROM_LG, FROM_MD } from "../tenants/list/table";

export function NoRelays() {
  return (
    <EmptyList
      icon={RadioTowerIcon}
      title="No boxes enrolled yet"
      description="An on-prem box appears here once its licence is enrolled with a relay for Online Orders."
    />
  );
}

/** The heading with its count, then the table's card, header and rows. */
export function RelaysSkeleton() {
  return (
    <div className="flex min-h-0 flex-1 flex-col gap-6">
      <div className="flex items-baseline gap-3">
        <h1 className="text-2xl font-semibold tracking-tight">Relays</h1>
        <Skeleton className="h-5 w-5" />
      </div>
      <DataTableSkeleton
        label="Loading relays"
        className="min-h-0"
        rows={8}
        columns={[
          { header: "Site", cell: <CellLines lines={["h-5 w-36", "h-4 w-20"]} /> },
          { header: "Status", cell: <Skeleton className="h-5 w-14 rounded-full" /> },
          { header: "Waiting orders", cell: <Skeleton className="h-5 w-8" /> },
          { header: "Last heartbeat", className: FROM_MD, cell: <Skeleton className="h-5 w-20" /> },
          { header: "Publish lag", className: FROM_LG, cell: <Skeleton className="h-5 w-14" /> },
          { header: "Last publish", className: FROM_LG, cell: <Skeleton className="h-5 w-20" /> },
          { header: "Support until", className: FROM_LG, cell: <Skeleton className="h-5 w-24" /> },
          { header: "Add-on billing", className: FROM_LG, cell: <Skeleton className="h-5 w-16" /> },
          { header: "Online Orders", cell: <Skeleton className="h-5 w-9 rounded-full" /> },
        ]}
      />
    </div>
  );
}
