import { Skeleton } from "@shopper/ui/components/skeleton";

/** The account while it loads: the header, points card and receipt cards at their loaded sizes. */
export function AccountSkeleton() {
  return (
    <>
      <div className="flex items-start justify-between gap-4 pt-8 pb-6">
        <div className="space-y-1">
          <Skeleton className="h-6 w-32" />
          <Skeleton className="h-10 w-44" />
        </div>
        <Skeleton className="h-12 w-18 rounded-md" />
      </div>
      <Skeleton className="h-49 rounded-panel" />
      <div className="space-y-3 pt-8">
        <Skeleton className="h-7 w-40" />
        <div className="space-y-2.5">
          {[0, 1, 2].map((row) => (
            <Skeleton key={row} className="h-19 rounded-md sm:h-20" />
          ))}
        </div>
      </div>
    </>
  );
}
