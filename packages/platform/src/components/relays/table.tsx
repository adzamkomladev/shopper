import { Link } from "@tanstack/react-router";
import { toast } from "sonner";
import { Badge } from "@shopper/ui/components/badge";
import { DataTable, type DataTableColumn } from "@shopper/ui/components/data-table";
import { Switch } from "@shopper/ui/components/switch";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { useSetAddOn } from "../../queries/platform";
import type { Relay } from "../../schemas/types";
import { FROM_LG, FROM_MD } from "../tenants/list/table";

/** A box silent this long in opening hours has its branches' online ordering paused (Day 49). */
const SILENT_MS = 5 * 60_000;
const ago = new Intl.RelativeTimeFormat("en-GB", { numeric: "auto", style: "short" });
const BILLING = { active: "Paid up", past_due: "Overdue", read_only: "Unpaid: refused" } as const;

/** How long ago, in the largest whole unit; "Never" when it has not happened. */
export function since(at: string | null, now = Date.now()) {
  if (!at) return "Never";
  const seconds = Math.round((Date.parse(at) - now) / 1000);
  if (seconds > -60) return ago.format(seconds, "second");
  if (seconds > -3600) return ago.format(Math.round(seconds / 60), "minute");
  if (seconds > -86_400) return ago.format(Math.round(seconds / 3600), "hour");
  return ago.format(Math.round(seconds / 86_400), "day");
}

/** Where a box stands, worst first: revoked, add-on off, silent, or live. */
export function relayState(relay: Relay, now = Date.now()) {
  if (relay.revokedAt) return { label: "Revoked", variant: "destructive" } as const;
  if (!relay.onlineOrders) return { label: "Add-on off", variant: "outline" } as const;
  if (!relay.lastSeenAt || now - Date.parse(relay.lastSeenAt) > SILENT_MS)
    return { label: "Silent", variant: "destructive" } as const;
  return { label: "Live", variant: "secondary" } as const;
}

const lag = (ms: number | null) =>
  ms === null ? "Not reported" : ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`;

// A phone keeps the site, its state and its waiting orders; a tablet adds the heartbeat; a laptop the rest.
export function RelaysTable({ relays }: { relays: Relay[] }) {
  const columns: DataTableColumn<Relay>[] = [
    {
      id: "site",
      header: "Site",
      meta: { className: "whitespace-normal" },
      cell: ({ row }) => (
        <div className="flex flex-col">
          <Link
            to="/tenants/$orgId"
            params={{ orgId: row.original.orgId }}
            className="w-fit font-medium underline-offset-4 hover:underline"
          >
            {row.original.site}
          </Link>
          <span className="font-mono text-xs text-muted-foreground">
            {row.original.licenceId.slice(-8)}
          </span>
        </div>
      ),
    },
    {
      id: "state",
      header: "Status",
      cell: ({ row }) => {
        const state = relayState(row.original);
        return <Badge variant={state.variant}>{state.label}</Badge>;
      },
    },
    {
      id: "waiting",
      header: "Waiting orders",
      meta: { className: "whitespace-normal" },
      cell: ({ row }) =>
        row.original.waiting ? (
          <div className="flex flex-col">
            <span className="font-medium tabular-nums">{row.original.waiting}</span>
            <span className="text-xs text-muted-foreground">
              oldest {since(row.original.oldestWaitingAt)}
            </span>
          </div>
        ) : (
          <span className="text-muted-foreground tabular-nums">0</span>
        ),
    },
    {
      id: "heartbeat",
      header: "Last heartbeat",
      meta: { className: FROM_MD },
      cell: ({ row }) => since(row.original.lastSeenAt),
    },
    {
      id: "lag",
      header: "Publish lag",
      meta: { className: `${FROM_LG} tabular-nums` },
      cell: ({ row }) => lag(row.original.publishLagMs),
    },
    {
      id: "published",
      header: "Last publish",
      meta: { className: FROM_LG },
      cell: ({ row }) => since(row.original.lastPublishedAt),
    },
    {
      id: "support",
      header: "Support until",
      meta: { className: `${FROM_LG} tabular-nums` },
      cell: ({ row }) => row.original.maintenanceUntil ?? "Not recorded",
    },
    {
      id: "billing",
      header: "Add-on billing",
      meta: { className: FROM_LG },
      cell: ({ row }) =>
        row.original.billing ? (
          BILLING[row.original.billing]
        ) : (
          <span className="text-muted-foreground">Not billed yet</span>
        ),
    },
    {
      id: "addOn",
      header: "Online Orders",
      cell: ({ row }) => <AddOnSwitch relay={row.original} />,
    },
  ];
  return (
    <DataTable
      columns={columns}
      data={relays}
      getRowId={(row) => row.licenceId}
      label="Relays"
      className="min-h-0"
    />
  );
}

/** The box's Online Orders licence flag; a revoked box stays off. */
function AddOnSwitch({ relay }: { relay: Relay }) {
  const online = useOnline();
  const setAddOn = useSetAddOn();
  const pending = setAddOn.isPending ? setAddOn.variables.onlineOrders : undefined;
  return (
    <Switch
      aria-label={`Online Orders for ${relay.site}`}
      checked={pending ?? relay.onlineOrders}
      disabled={!online || setAddOn.isPending || !!relay.revokedAt}
      onCheckedChange={(onlineOrders) =>
        setAddOn.mutate(
          { licenceId: relay.licenceId, onlineOrders },
          {
            onSuccess: () =>
              toast.success(`Online Orders is ${onlineOrders ? "on" : "off"} for ${relay.site}`),
            onError: (error) => toast.error(error.message),
          },
        )
      }
    />
  );
}
