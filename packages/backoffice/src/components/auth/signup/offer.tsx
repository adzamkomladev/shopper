import { Button } from "@shopper/ui/components/button";
import type { SignupValues } from "../../../queries/auth/signup";

type Choice = SignupValues["offer"];

const GUIDANCE: Record<Choice, string> = {
  cloud:
    "Shopper hosts your back office. Manage your shop online and pay monthly per store and register.",
  box: "Run the back office on your local network, even without internet. Budget for a licence and at least one year of support.",
};

export function Offer({ value, onChange }: { value: Choice; onChange: (offer: Choice) => void }) {
  return (
    <div className="flex flex-col gap-2">
      <div role="group" aria-label="How will your shop run?" className="grid grid-cols-2 gap-2">
        {(["cloud", "box"] as const).map((choice) => (
          <Button
            key={choice}
            type="button"
            variant={value === choice ? "default" : "outline"}
            aria-pressed={value === choice}
            onClick={() => onChange(choice)}
            className="h-auto flex-col items-start gap-0.5 whitespace-normal py-3 text-left"
          >
            {choice === "cloud" ? "Cloud" : "Box"}
            <span className="text-xs font-normal">
              {choice === "cloud" ? "Monthly plan" : "One-time licence"}
            </span>
          </Button>
        ))}
      </div>
      <p className="text-sm text-muted-foreground" aria-live="polite">
        {GUIDANCE[value]}
      </p>
    </div>
  );
}
