import { Button } from "@shopper/ui/components/button";
import { Label } from "@shopper/ui/components/label";
import { Input } from "@shopper/ui/components/input";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { useActivate } from "../../queries/licence/licence";

export function Activate({ id }: { id: string }) {
  const activate = useActivate(id);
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
      <h2 className="text-lg font-semibold">Activate your box</h2>
      <p>Install Shopper, then paste the code shown on the box’s Licence step.</p>
      <Label htmlFor="request">Request code (A)</Label>
      <Input
        id="request"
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
      <Button disabled={!online || activate.isPending}>
        {activate.isPending ? "Activating…" : "Activate licence"}
      </Button>
    </form>
  );
}
