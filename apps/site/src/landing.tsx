import { portalOrigins } from "@shopper/config";
import { useState } from "react";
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
import { ThemePicker } from "@shopper/ui/components/theme/menu";
import { Receipt } from "./receipt";

const mode = import.meta.env.MODE;
const portal =
  portalOrigins[mode === "prod" ? "production" : mode === "staging" ? "staging" : "dev"];

export function Landing() {
  const [registers, setRegisters] = useState(1);
  const extra = Math.max(0, registers - BOX_LICENCE_TERMS.terminals);
  return (
    <div className="mx-auto max-w-7xl px-5 sm:px-10">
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
        <nav className="flex items-center gap-3 sm:gap-6">
          <a href="#plans" className="hidden text-sm font-medium hover:underline sm:block">
            Pricing
          </a>
          <a href="#questions" className="hidden text-sm font-medium hover:underline sm:block">
            FAQ
          </a>
          <ThemePicker />
          <Button variant="outline" size="lg" asChild>
            <a href={`${portal}/login`}>Log in</a>
          </Button>
        </nav>
      </header>
      <main>
        <div className="grid items-center gap-10 py-10 sm:py-16 lg:grid-cols-2 lg:gap-14 short-hero:py-6">
          <div>
            <p className="mb-6 text-sm font-semibold text-primary">
              Point of sale for Ghanaian supermarkets
            </p>
            <h1 className="text-5xl font-semibold tracking-tighter sm:text-7xl xl:text-8xl short-hero:text-7xl">
              Keep selling.
              <br />
              <span className="text-primary">Even offline.</span>
            </h1>
            <p className="mt-6 max-w-md text-lg leading-relaxed text-kbd-foreground">
              Take cash and print receipts when the internet goes down. Your till saves each sale
              and syncs it with the back office when you reconnect.
            </p>
            <Button size="touch" className="group mt-8" asChild>
              <a href="#plans">
                Compare plans
                <span
                  aria-hidden
                  className="motion-safe:transition-transform motion-safe:group-hover:translate-y-0.5"
                >
                  ↓
                </span>
              </a>
            </Button>
          </div>
          <Receipt />
        </div>
        <section id="plans" className="border-t py-10 sm:py-16">
          <h2 className="mb-3 text-3xl font-semibold tracking-tight sm:text-4xl">
            Where will your shop run?
          </h2>
          <p className="mb-6 max-w-2xl text-kbd-foreground">
            Both plans let you track stock, take payments and close shifts. Estimate the cost for
            one store, then pick a plan and verify your email to start setup.
          </p>
          <div className="mb-6 flex flex-wrap items-center justify-between gap-4">
            <div
              role="group"
              aria-label="Estimate for one store"
              className="flex flex-wrap items-center gap-3"
            >
              <span className="font-medium">Registers per store</span>
              <div className="flex items-center">
                <Button
                  variant="outline"
                  size="icon-touch"
                  aria-label="Remove a register"
                  disabled={registers === 1}
                  onClick={() => setRegisters(registers - 1)}
                >
                  −
                </Button>
                <span
                  className="min-w-14 text-center text-lg font-semibold tabular-nums"
                  aria-live="polite"
                >
                  {registers}
                </span>
                <Button
                  variant="outline"
                  size="icon-touch"
                  aria-label="Add a register"
                  disabled={extra >= 9999}
                  onClick={() => setRegisters(registers + 1)}
                >
                  +
                </Button>
              </div>
            </div>
            <p className="text-sm text-muted-foreground">
              Prices exclude {BILLING_VAT_BPS / 100}% VAT, added at checkout or on your invoice.
            </p>
          </div>
          <div className="grid divide-y rounded-lg border bg-card md:grid-cols-2 md:divide-x md:divide-y-0">
            <article className="flex flex-col gap-4 p-6 sm:p-8" aria-labelledby="cloud">
              <h3 id="cloud" className="text-xl font-semibold">
                Cloud
              </h3>
              <p>
                Shopper hosts your records. Manage your store online without maintaining a server.
              </p>
              <p aria-live="polite" aria-atomic="true">
                <span className="sr-only">Cloud estimate: </span>
                <strong className="text-3xl font-semibold tabular-nums">
                  {formatGHS(invoiceAmount([registers]))}
                </strong>{" "}
                / month
              </p>
              <p className="grow text-muted-foreground">
                Per store, including the first register. Registers 2 and 3 cost{" "}
                {formatGHS(SECOND_AND_THIRD)} each per month. From register 4, pay{" "}
                {formatGHS(FOURTH_ON)} each per month.
              </p>
              <p>
                After signup, set up your first branch and connect a till. Shopper bills you for the
                registers in use.
              </p>
              <Button size="touch" asChild>
                <a href={`${portal}/signup?offer=cloud`}>Start with Cloud</a>
              </Button>
            </article>
            <article className="flex flex-col gap-4 p-6 sm:p-8" aria-labelledby="box">
              <h3 id="box" className="text-xl font-semibold">
                Box
              </h3>
              <p>
                Use a Linux computer in your shop. The back office stays available on your local
                network during outages.
              </p>
              <p aria-live="polite" aria-atomic="true">
                <span className="sr-only">Box estimate: </span>
                <strong className="text-3xl font-semibold tabular-nums">
                  {formatGHS(boxQuote(extra).net)}
                </strong>{" "}
                first year
              </p>
              <p className="grow text-muted-foreground">
                {formatGHS(BOX_LICENCE)} for a perpetual licence at one store with up to{" "}
                {BOX_LICENCE_TERMS.terminals} registers, plus {formatGHS(BOX_SUPPORT_RENEWAL)} for
                the required first year of support and updates.
              </p>
              <p>
                At checkout, select any extra registers ({formatGHS(BOX_REGISTER)} each, once). You
                can prepay three years of support for {formatGHS(BOX_PREPAY)}.
              </p>
              <Button size="touch" variant="outline" asChild>
                <a href={`${portal}/signup?offer=box`}>Buy a box licence</a>
              </Button>
            </article>
          </div>
        </section>
        <section id="questions" className="grid gap-6 border-t py-10 md:grid-cols-3">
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
              <details key={question} className="group py-4 first:pt-1">
                <summary className="flex cursor-pointer list-none justify-between gap-4 rounded-sm font-medium hover:text-primary focus-visible:focus-ring">
                  {question}
                  <span
                    aria-hidden
                    className="text-xl leading-none motion-safe:transition-transform group-open:rotate-45"
                  >
                    +
                  </span>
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
