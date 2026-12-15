import { portalOrigins } from "@shopper/config";
import {
  BOX_LICENCE,
  BOX_LICENCE_TERMS,
  BOX_SUPPORT_RENEWAL,
  BOX_REGISTER,
  BOX_PREPAY,
  BOX_SERVICES,
  BILLING_VAT_BPS,
  SECOND_AND_THIRD,
  FOURTH_ON,
  boxQuote,
  invoiceAmount,
} from "@shopper/core/billing/price";
import { formatGHS } from "@shopper/money";
import { Button } from "@shopper/ui/components/button";

const mode = import.meta.env.MODE;
const portal =
  portalOrigins[mode === "prod" ? "production" : mode === "staging" ? "staging" : "dev"];

export function Landing() {
  return (
    <div className="mx-auto max-w-5xl px-5 sm:px-10">
      <header className="flex items-center justify-between border-b py-4">
        <div className="flex items-center gap-2 text-lg font-semibold tracking-tight">
          <span
            aria-hidden
            className="grid size-8 place-items-center rounded-md bg-primary text-primary-foreground"
          >
            S
          </span>
          Shopper
        </div>
        <Button variant="outline" asChild>
          <a href={`${portal}/login`}>Log in</a>
        </Button>
      </header>
      <main>
        <div className="py-10 sm:py-16">
          <p className="mb-4 text-sm font-semibold text-primary">
            Point of sale for Ghanaian supermarkets
          </p>
          <h1 className="max-w-3xl text-4xl font-semibold tracking-tight text-balance sm:text-6xl">
            Keep selling when the internet goes down.
          </h1>
          <p className="mt-5 max-w-2xl text-lg text-muted-foreground">
            Track stock, take payments and close each shift. Choose where your sales records live:
            in the cloud or on a computer in your shop.
          </p>
        </div>
        <p className="mb-3 text-sm text-muted-foreground">
          Prices exclude {BILLING_VAT_BPS / 100}% VAT, added at checkout or on your invoice.
        </p>
        <div className="grid divide-y rounded-panel border bg-card shadow-sm md:grid-cols-2 md:divide-x md:divide-y-0">
          <article className="flex flex-col gap-4 p-6 sm:p-8" aria-labelledby="cloud">
            <h2 id="cloud" className="text-xl font-semibold">
              Cloud
            </h2>
            <p>
              <strong className="text-3xl font-semibold tabular-nums">
                {formatGHS(invoiceAmount([1]))}
              </strong>{" "}
              / month
            </p>
            <p className="grow text-muted-foreground">
              Per store, including the first register. Registers 2 and 3 cost{" "}
              {formatGHS(SECOND_AND_THIRD)} each per month. From register 4, pay{" "}
              {formatGHS(FOURTH_ON)} each per month.
            </p>
            <p>Four registers at one store: {formatGHS(invoiceAmount([4]))} per month.</p>
            <Button size="touch" asChild>
              <a href={`${portal}/signup?offer=cloud`}>Start with Cloud</a>
            </Button>
          </article>
          <article className="flex flex-col gap-4 p-6 sm:p-8" aria-labelledby="box">
            <h2 id="box" className="text-xl font-semibold">
              Box
            </h2>
            <p>
              <strong className="text-3xl font-semibold tabular-nums">
                {formatGHS(boxQuote().net)}
              </strong>{" "}
              first year
            </p>
            <p className="grow text-muted-foreground">
              {formatGHS(BOX_LICENCE)} for a perpetual licence at one store with up to{" "}
              {BOX_LICENCE_TERMS.terminals} registers, plus {formatGHS(BOX_SUPPORT_RENEWAL)} for the
              required first year of support and updates.
            </p>
            <p>
              Each extra register costs {formatGHS(BOX_REGISTER)} once. Prepay three years of
              support for {formatGHS(BOX_PREPAY)} instead of paying annually.
            </p>
            <Button size="touch" variant="outline" asChild>
              <a href={`${portal}/signup?offer=box`}>Buy a box licence</a>
            </Button>
          </article>
        </div>
        <section className="grid gap-6 py-10 md:grid-cols-3">
          <h2 className="text-xl font-semibold">Common questions</h2>
          <div className="divide-y md:col-span-2">
            {[
              [
                "What works offline?",
                "Tills keep selling and sync when they reconnect. With Box, your back office works over the shop network too.",
              ],
              [
                "What do I get with Box?",
                "After payment, open Downloads & licence for the Linux installer, Docker Compose files, till installer and setup guides. Paste the request code from your box there to get your licence.",
              ],
              [
                "Do I have to renew?",
                `Your box keeps working. Renew support for ${formatGHS(BOX_SUPPORT_RENEWAL)} to get another ${BOX_LICENCE_TERMS.maintenanceMonths} months of updates.`,
              ],
              [
                "Can I supply my own hardware?",
                `Yes. Install on your own Linux computer or request a hardware bundle (box, UPS, switch, router and enclosure) for ${formatGHS(BOX_SERVICES.hardware)}. A pre-imaged spare costs ${formatGHS(BOX_SERVICES.spare)}. One day of on-site setup costs ${formatGHS(BOX_SERVICES.commissioning)} and data migration costs ${formatGHS(BOX_SERVICES.migration)}. These are separate from online checkout.`,
              ],
              [
                "What does support cover?",
                `Remote support covers updates, E-VAT changes, repairs and backup checks. You provide internet and Tailscale access. Work beyond the agreed hours costs ${formatGHS(BOX_SERVICES.hourly)} per hour. Training, data cleanup and new branches are separate projects.`,
              ],
            ].map(([question, answer]) => (
              <details key={question} className="py-4 first:pt-1">
                <summary className="cursor-pointer rounded-sm font-medium focus-visible:focus-ring">
                  {question}
                </summary>
                <p className="mt-2 text-muted-foreground">{answer}</p>
              </details>
            ))}
          </div>
        </section>
      </main>
      <footer className="border-t py-6 text-sm text-muted-foreground">Shopper · Ghana</footer>
    </div>
  );
}
