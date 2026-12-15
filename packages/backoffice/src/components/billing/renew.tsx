import { useState } from "react";
import { Input } from "@shopper/ui/components/input";
import { Label } from "@shopper/ui/components/label";
import { Button } from "@shopper/ui/components/button";
import { useInstallRenewal } from "../../queries/billing";

export function Renewal() {
  const [open, setOpen] = useState(false);
  const install = useInstallRenewal();
  if (!open)
    return (
      <Button variant="outline" onClick={() => setOpen(true)}>
        Install renewal
      </Button>
    );
  return (
    <form
      className="flex flex-col gap-3"
      onSubmit={(event) => {
        event.preventDefault();
        const value = new FormData(event.currentTarget).get("licence");
        if (typeof value === "string") install.mutate(value, { onSuccess: () => setOpen(false) });
      }}
    >
      <Label htmlFor="renew">Paste licence.json</Label>
      <Input autoFocus id="renew" name="licence" required autoComplete="off" spellCheck={false} />
      {install.error && (
        <p role="alert" className="text-destructive">
          {install.error.message}
        </p>
      )}
      <div className="flex gap-2">
        <Button disabled={install.isPending}>Apply renewal</Button>
        <Button
          type="button"
          variant="outline"
          onClick={() => {
            install.reset();
            setOpen(false);
          }}
        >
          Cancel
        </Button>
      </div>
    </form>
  );
}
