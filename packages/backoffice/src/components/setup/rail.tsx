import { useNavigate, useRouter } from "@tanstack/react-router";
import { CheckIcon, ClipboardListIcon } from "lucide-react";
import { STEPS } from "../../lib/setup/steps";
import type { SetupStep } from "../../schemas/setup";

type Props = { current: SetupStep; done: Partial<Record<SetupStep, boolean>> };

/** Keep every destination visible, including the review after the six tasks. */
export function SetupRail({ current, done }: Props) {
  const router = useRouter();
  const navigate = useNavigate();
  return (
    <nav aria-label="Setup steps">
      <ol className="grid grid-cols-4 gap-1 sm:grid-cols-7 lg:grid-cols-1 lg:gap-2">
        {STEPS.map(({ step, title }, index) => {
          const finished = Boolean(done[step]);
          return (
            <li key={step} className="max-sm:last:col-span-2">
              {/* A plain link: the router's Link marks itself the current page, and in a wizard it is the current step. */}
              <a
                href={router.buildLocation({ to: "/setup", search: { step } }).href}
                onClick={(event) => {
                  if (event.metaKey || event.ctrlKey || event.shiftKey || event.button !== 0)
                    return;
                  event.preventDefault();
                  void navigate({ to: "/setup", search: { step } });
                }}
                aria-current={step === current ? "step" : undefined}
                aria-describedby={`setup-${step}-state`}
                aria-keyshortcuts={`Alt+${index + 1}`}
                className="flex flex-col items-center gap-1 rounded-md py-1.5 text-xs font-medium text-muted-foreground hover:bg-muted hover:text-foreground aria-[current=step]:bg-muted aria-[current=step]:text-foreground lg:flex-row lg:gap-3 lg:px-3 lg:py-2 lg:text-sm"
              >
                <span
                  aria-hidden
                  className={`grid size-6 shrink-0 place-items-center rounded-full border text-xs tabular-nums ${finished ? "border-primary bg-primary text-primary-foreground" : ""}`}
                >
                  {step === "done" ? (
                    <ClipboardListIcon className="size-3.5" />
                  ) : finished ? (
                    <CheckIcon className="size-3.5" />
                  ) : (
                    index + 1
                  )}
                </span>
                {title}
              </a>
              {/* Outside the link, so it describes the step without becoming part of its name. */}
              <span id={`setup-${step}-state`} hidden>
                {step === "done" ? "" : finished ? "Done" : "To do"}
              </span>
            </li>
          );
        })}
      </ol>
    </nav>
  );
}
