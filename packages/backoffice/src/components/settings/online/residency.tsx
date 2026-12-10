import { useForm } from "@tanstack/react-form";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@shopper/ui/components/card";
import { useShortcuts } from "@shopper/ui/hooks/shortcuts";
import { useOnline } from "@shopper/ui/hooks/use-online";
import { focusFirstInvalid } from "../../../lib/focus";
import type { useSaveOnlineOrders } from "../../../queries/settings/online";
import { purgeFormSchema, type OnlineSettingsView } from "../../../schemas/settings/online";
import { TextField } from "../../fields/text";
import { SaveBar } from "../page";

type Save = ReturnType<typeof useSaveOnlineOrders>;
type Residency = NonNullable<OnlineSettingsView["residency"]>;

/**
 * "What leaves your building" (v1.5 Day 53): every field the box sends Shopper's cloud while Online Orders is on, in
 * the owner's words, what never leaves, and how long the cloud keeps a finished online order.
 */
export function ResidencyCard({ settings, save }: { settings: OnlineSettingsView; save: Save }) {
  const residency = settings.residency!;
  return (
    <Card>
      <CardHeader>
        <CardTitle>What leaves your building</CardTitle>
        <CardDescription>
          Only what is listed here is sent to Shopper's cloud, and only while Online Orders is on.
          The category switches above decide which products are in it.
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-col gap-6">
        <Published groups={residency.published} />
        <section aria-labelledby="never-sent" className="flex flex-col gap-2 border-t pt-4">
          <h3 id="never-sent" className="text-sm font-medium">
            Never sent
          </h3>
          <ul className="flex list-disc flex-col gap-1 pl-5 text-sm text-muted-foreground">
            {residency.never.map((item) => (
              <li key={item}>{item}</li>
            ))}
          </ul>
        </section>
        <PurgeForm settings={settings} save={save} />
      </CardContent>
    </Card>
  );
}

function Published({ groups }: { groups: Residency["published"] }) {
  return (
    <dl className="grid gap-x-8 gap-y-5 md:grid-cols-2">
      {groups.map((group) => (
        <div key={group.title} className="flex min-w-0 flex-col gap-1.5">
          <dt className="text-sm font-medium">{group.title}</dt>
          {group.fields.map(([key, label]) => (
            <dd key={key} className="text-sm break-words text-muted-foreground">
              {label}
            </dd>
          ))}
        </div>
      ))}
    </dl>
  );
}

/** How long a finished online order stays in the cloud; saving keeps the switch as it is. */
function PurgeForm({ settings, save }: { settings: OnlineSettingsView; save: Save }) {
  const online = useOnline();
  const form = useForm({
    defaultValues: { purgeDays: String(settings.purgeDays) },
    validators: { onSubmit: purgeFormSchema },
    onSubmit: ({ value }) => {
      if (!save.isPending)
        save.mutate({ onlineOrders: settings.onlineOrders, purgeDays: Number(value.purgeDays) });
    },
    onSubmitInvalid: focusFirstInvalid,
  });
  const shortcuts = useShortcuts({
    "Mod+Enter": () => {
      if (online && !save.isPending) void form.handleSubmit();
    },
  });
  const mine = save.variables?.purgeDays !== undefined;
  return (
    <form
      ref={shortcuts}
      noValidate
      aria-label="Purge period"
      className="flex flex-col gap-4 border-t pt-4"
      onSubmit={(event) => {
        event.preventDefault();
        void form.handleSubmit();
      }}
    >
      <form.Field name="purgeDays">
        {(field) => (
          <TextField
            field={field}
            label="Delete finished online orders from the cloud after (days)"
            description="Completed, refunded and cancelled orders, with the shopper's name, phone and address. Your box keeps its own record of every sale."
            inputMode="numeric"
            autoComplete="off"
            className="max-w-32"
            onChange={() => save.isError && save.reset()}
          />
        )}
      </form.Field>
      <SaveBar
        label="Save"
        pending={save.isPending && mine}
        error={mine ? save.error?.message : undefined}
      />
    </form>
  );
}
