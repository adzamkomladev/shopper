import { useState } from "react";
import { Link, createFileRoute, useRouter, useNavigate } from "@tanstack/react-router";
import { useSuspenseQuery } from "@tanstack/react-query";
import { ArrowLeft } from "lucide-react";
import { useShortcuts } from "@shopper/ui/hooks/shortcuts";
import { Sheet } from "@shopper/ui/components/sheet";
import { signInWhenRefused } from "../../queries/api";
import { accountQuery, pointsQuery, receiptsQuery } from "../../queries/account";
import { AccountHeader } from "../../components/account/header";
import { PointsCard } from "../../components/account/points";
import { Receipts } from "../../components/account/receipts";
import { AccountSkeleton } from "../../components/account/skeleton";
import { YouSheet } from "../../components/you/sheet";
import { Missing } from "../../components/shop/missing";
import { pageRef } from "../../components/shop/focus";

/** The shopper's data loads in the browser, never on the server; a signed-out browser goes to sign in. */
export const Route = createFileRoute("/$shop/account")({
  ssr: false,
  // The account answers first, so a signed-out browser makes one refused request rather than three.
  loader: ({ context, params }) =>
    context.queryClient
      .ensureQueryData(accountQuery(params.shop))
      .then(() =>
        Promise.all([
          context.queryClient.ensureQueryData(pointsQuery(params.shop)),
          context.queryClient.ensureQueryData(receiptsQuery(params.shop)),
        ]),
      )
      .catch(signInWhenRefused(params.shop)),
  pendingComponent: PendingAccount,
  errorComponent: AccountError,
  component: Account,
});

function PendingAccount() {
  return (
    <main
      className="mx-auto max-w-xl px-5 pb-16"
      aria-busy="true"
      aria-label="Loading your account"
    >
      <BackToStore />
      <AccountSkeleton />
    </main>
  );
}

function Account() {
  const { shop } = Route.useParams();
  const account = useSuspenseQuery(accountQuery(shop)).data;
  const points = useSuspenseQuery(pointsQuery(shop)).data;
  const receipts = useSuspenseQuery(receiptsQuery(shop)).data;
  const [you, setYou] = useState(false);
  const navigate = useNavigate();
  const shortcuts = useShortcuts({
    Y: () => setYou(true),
    Escape: (event) => {
      // The sheet dismisses before this shortcut runs, but the key still belongs to it.
      if (event.target instanceof Element && event.target.closest('[role="dialog"]')) return;
      void navigate({ to: "/$shop", params: { shop } });
    },
  });
  return (
    <main
      ref={pageRef(shortcuts)}
      tabIndex={-1}
      className="mx-auto outline-none max-w-xl px-5 pb-16"
    >
      <BackToStore shortcut />
      <Sheet open={you} onOpenChange={setYou}>
        <AccountHeader account={account} />
        <YouSheet shop={shop} account={account} />
      </Sheet>
      {points.enabled ? <PointsCard points={points} /> : null}
      <Receipts shop={shop} items={receipts.items} phone={account.phone} />
    </main>
  );
}

function BackToStore({ shortcut }: { shortcut?: boolean }) {
  return (
    <Link
      to="/$shop"
      params={Route.useParams()}
      aria-keyshortcuts={shortcut ? "Escape" : undefined}
      className="mt-6 inline-flex h-10 items-center gap-2 rounded-md pr-3 font-semibold text-muted-foreground outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50"
    >
      <ArrowLeft aria-hidden className="size-4" />
      Back to the store
    </Link>
  );
}

function AccountError({ reset }: { reset: () => void }) {
  const router = useRouter();
  return (
    <Missing
      title="We could not load your account"
      description="Check your connection, then try again."
      action={{
        label: "Try again",
        onClick: () => {
          reset();
          void router.invalidate();
        },
      }}
    />
  );
}
