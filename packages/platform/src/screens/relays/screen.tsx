import { useSuspenseQuery } from "@tanstack/react-query";
import { NoRelays } from "../../components/relays/states";
import { RelaysTable } from "../../components/relays/table";
import { relaysQuery } from "../../queries/platform";

/**
 * Every on-prem box selling online through its relay (v1.5 Day 53): whether it is alive, how far behind its online
 * store is, how many paid orders wait for it, its support and add-on billing, and the add-on switch. Sites with
 * orders waiting come first.
 */
export function RelaysScreen() {
  const { data } = useSuspenseQuery(relaysQuery());
  return (
    <div className="flex min-h-0 flex-1 flex-col gap-6">
      <div className="flex items-baseline gap-3">
        <h1 className="text-2xl font-semibold tracking-tight">Relays</h1>
        <span className="text-sm text-muted-foreground tabular-nums">{data.length}</span>
      </div>
      {data.length === 0 ? <NoRelays /> : <RelaysTable relays={data} />}
    </div>
  );
}
