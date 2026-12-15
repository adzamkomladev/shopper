import { portalOrigins } from "@shopper/config";
import {
  BOX_LICENCE,
  BOX_LICENCE_TERMS,
  BOX_SUPPORT_RENEWAL,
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
              One store with one register. Add more as you grow. We host your back office so you can
              check sales from anywhere.
            </p>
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
                {formatGHS(BOX_LICENCE)}
              </strong>{" "}
              once
            </p>
            <p className="grow text-muted-foreground">
              Run your back office on your own Linux computer. Includes{" "}
              {BOX_LICENCE_TERMS.terminals} registers and {BOX_LICENCE_TERMS.maintenanceMonths}{" "}
              months of support and updates.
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
