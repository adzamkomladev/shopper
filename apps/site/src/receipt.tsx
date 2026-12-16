import { useState } from "react";
import { add, formatGHS, fromDecimal } from "@shopper/money";
import { Button } from "@shopper/ui/components/button";

const basket = [
  { name: "Jasmine rice · 5 kg", price: fromDecimal("125") },
  { name: "Fresh pineapple", price: fromDecimal("12") },
  { name: "Coconut water", price: fromDecimal("8.50") },
];
const total = basket.map((item) => item.price).reduce(add);
const steps = [
  { status: "No internet · Cash due", action: "Take cash offline" },
  { status: "Paid · Saved on this till", action: "Reconnect" },
  { status: "Synced · Sale in back office", action: "Try again" },
];

export function Receipt() {
  const [step, setStep] = useState(0);
  const current = steps[step]!;
  return (
    <section
      aria-label="Try a sample sale"
      className="receipt-stage grid place-items-center rounded-lg bg-backdrop-deep px-4 py-8 sm:py-12 short-hero:py-6"
    >
      <div className="w-full max-w-xs">
        <div className="-mx-2 h-3 rounded-sm bg-black/70 shadow-inner" />
        <div className="receipt relative -mt-2 bg-card px-5 pt-7 pb-6 text-card-foreground shadow-2xl sm:px-7 short-hero:py-4">
          <div className="text-center text-xl font-bold tracking-tight">Osu Market</div>
          <div className="mt-1 text-center font-mono text-xs uppercase tracking-widest text-muted-foreground">
            Sample sale / Till 01
          </div>
          <dl className="my-5 space-y-3 border-y border-dashed border-foreground/30 py-5 font-mono text-xs sm:text-sm short-hero:my-3 short-hero:space-y-2 short-hero:py-3">
            {basket.map((item) => (
              <div key={item.name} className="flex justify-between gap-2">
                <dt>{item.name}</dt>
                <dd className="whitespace-nowrap">{formatGHS(item.price)}</dd>
              </div>
            ))}
          </dl>
          <div className="flex justify-between text-xl font-semibold tracking-tight">
            <span>Total</span>
            {formatGHS(total)}
          </div>
          <div
            className="barcode mx-auto mt-6 h-9 w-40 bg-foreground short-hero:mt-4 short-hero:h-7"
            aria-hidden
          />
          <p
            role="status"
            className="mt-4 text-center text-sm font-medium text-primary short-hero:mt-3"
          >
            <span
              key={step}
              className="inline-block motion-safe:animate-in motion-safe:fade-in motion-safe:slide-in-from-bottom-1"
            >
              {current.status}
            </span>
          </p>
        </div>
        <Button
          size="touch"
          variant="outline"
          className="mt-6 w-full bg-card text-card-foreground dark:bg-card dark:hover:bg-accent"
          onClick={() => setStep((step + 1) % steps.length)}
        >
          {current.action}
          <span aria-hidden>→</span>
        </Button>
      </div>
    </section>
  );
}
