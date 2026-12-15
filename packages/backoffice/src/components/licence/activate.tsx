import { Button } from "@shopper/ui/components/button";
import { Label } from "@shopper/ui/components/label";
import { Input } from "@shopper/ui/components/input";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { useActivate } from "../../queries/licence/licence";
import { focusOnMount } from "../../lib/focus";
import { useState } from "react";

export function Move({ id }: { id: string }) {
  const [open, setOpen] = useState(false);
  return open ? (
    <Activate id={id} cancel={() => setOpen(false)} />
  ) : (
    <Button id="move" variant="outline" aria-keyshortcuts="M" onClick={() => setOpen(true)}>
      Move to a new box (M)
    </Button>
  );
}
export function Activate({ id, cancel }: { id: string; cancel?: () => void }) {
  const activate = useActivate(id, !!cancel);
  const online = useOnline();
  return (
    <form
      className="flex flex-col items-start gap-3"
      onSubmit={(event) => {
        event.preventDefault();
        const request = new FormData(event.currentTarget).get("request");
        if (typeof request === "string") activate.mutate(request.trim());
      }}
    >
      <h2 className="text-lg font-semibold">
        {cancel ? "Move to a new box" : "Activate your box"}
      </h2>
      {cancel ? (
        <p>
          Paste the new box’s request code. Moving revokes the old licence and stops its Online
          Orders. You’ll need support to move again within 30 days.
        </p>
      ) : (
        <p>Install Shopper, then paste the code shown on the box’s Licence step.</p>
      )}
      <Label htmlFor="request">Request code (A)</Label>
      <Input
        id="request"
        ref={cancel ? focusOnMount : undefined}
        name="request"
        required
        maxLength={2048}
        spellCheck={false}
        autoComplete="off"
      />
      {activate.error && (
        <p className="text-destructive" role="alert">
          {activate.error.message}
        </p>
      )}
      <div className="flex flex-wrap gap-2">
        <Button disabled={!online || activate.isPending}>
          {cancel
            ? activate.isPending
              ? "Moving…"
              : "Move licence"
            : activate.isPending
              ? "Activating…"
              : "Activate licence"}
        </Button>
        {cancel && (
          <Button type="button" variant="outline" disabled={activate.isPending} onClick={cancel}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  );
}
