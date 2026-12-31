using Shopper.Contracts;
using Shopper.Persistence;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> GatewaysAsync(CancellationToken ct)
    {
        var choices = new[] { "paystack", "hubtel" }
            .Where(name => Gateways.For(name) != null)
            .Select(x => new DeskOption(x, x))
            .ToArray();
        var rows = await Db.QueryAsync(
            $"SELECT momo_provider,xmin::text FROM org WHERE id={Org}",
            r =>
            {
                var current = r.GetString(0);
                var ready = Gateways.For(current) != null;
                return new DeskRow(
                    Org.ToString(),
                    current,
                    "Mobile money",
                    ready ? "Configured" : "Connection unavailable",
                    r.GetString(1),
                    choices.Length > 0
                        ?
                        [
                            new(
                                "change",
                                "Change provider",
                                [Choice("provider", "Provider", choices, ready ? current : null)],
                                true
                            ),
                        ]
                        : []
                );
            },
            ct
        );
        return new("Changes apply to new collections. Existing payments and refunds keep their original provider.", [], rows);
    }

    private Task GatewayAsync(DeskEdit edit, CancellationToken ct) =>
        Db.ExecuteAsync($"UPDATE org SET momo_provider={edit.Values["provider"]} WHERE id={Org}", ct);

    private async Task<Section> BusinessAsync(CancellationToken ct)
    {
        var item = await Db.FirstAsync(
            $"""
            SELECT k.id,k.business_name,k.status,k.version,k.submitted_at,k.expires_on,k.xmin::text,k.registration_number,
              k.decision_note, (SELECT string_agg(replace(c->>'check','_',' '),', ') FROM jsonb_array_elements(k.checks) c
                WHERE c->>'ok'='false'),k.subaccount_code IS NOT NULL,
              EXISTS(SELECT FROM workflow_run w WHERE w.org_id=o.id AND w.type='kyb'
                AND w.engine IS DISTINCT FROM 'runwick' AND w.status IN ('waiting','running','compensating')),
              (k.business_name ILIKE {Pattern} OR k.status ILIKE {Pattern}),
              ARRAY(SELECT d->>'name' FROM jsonb_array_elements(k.directors) d),k.settlement_bank,
              k.business_name IS NOT NULL AND k.registration_number IS NOT NULL AND k.tin IS NOT NULL
              AND k.settlement_account IS NOT NULL AND jsonb_array_length(k.documents)=2
            FROM org o LEFT JOIN kyb_case k ON k.org_id=o.id WHERE o.id={Org}
            """,
            r => new
            {
                Id = r.Maybe<Guid>(0),
                Name = r.Text(1),
                Status = r.Text(2),
                Version = r.Maybe<int>(3),
                Submitted = r.Maybe<DateTimeOffset>(4),
                Expires = r.Maybe<DateOnly>(5),
                Stamp = r.Text(6),
                Registration = r.Text(7),
                Note = r.Text(8),
                Failed = r.Text(9),
                Payouts = r.GetBoolean(10),
                Legacy = r.GetBoolean(11),
                Matches = r.Maybe<bool>(12) == true,
                Directors = r.GetFieldValue<string[]>(13),
                Bank = r.Text(14),
                Complete = r.Maybe<bool>(15) == true,
            },
            ct
        ) ?? throw Denied();
        var editable = ReviewOffice && item.Status is not ("in_review" or "submitted") && !item.Legacy;
        var description =
            item.Legacy ? "Continue with the service that opened this verification."
            : !ReviewOffice ? "Status only. Submit documents through the service with a separate review office."
            : !editable ? "Track your business verification and document expiry here."
            : Banks.Length == 0 ? "Payout banks could not be loaded. Check the Paystack connection and refresh."
            : item.Status == "approved" ? "Saving a renewal draft reopens this approval. Upload current certificates to continue."
            : item.Status == "draft" ? "Add each director and their Ghana Card, then submit the draft for review."
            : "Upload separate PDFs up to 5 MiB each. For multiple directors, save the business details as a draft first.";
        if (item.Payouts && editable)
            description += " Keep your existing payout account. Contact support to change it.";
        var actions = new List<DeskAction>();
        DeskField[] director =
        [
            new("director", "Director name"),
            new("ghanaCard", "Ghana Card number", Kind: "password"),
            new("cardExpiresOn", "Card expires on", Kind: "date"),
            new("cardAssetId", "Director Ghana Card", Kind: "pdf"),
        ];
        if (editable && item.Status == "draft")
        {
            if (item.Directors.Length < 10)
                actions.Add(new("director", "Add director", director));
            if (item.Directors.Length > 0)
            {
                if (item.Complete && Banks.Length > 0)
                    actions.Add(new("send", "Submit draft for review", [], true));
                var names = item.Directors.Select((name, i) => new DeskOption(i.ToString(), name)).ToArray();
                actions.Add(new("remove", "Remove director", [Choice("index", "Director", names)], true));
            }
        }
        if (editable && Banks.Length > 0)
        {
            DeskOption[] choices = Banks.Length == 1 ? Banks : [new("", "Choose a payout bank"), .. Banks];
            DeskField[] business =
            [
                new("businessName", "Registered name", item.Name ?? ""),
                new("registrationNumber", "Registration number", item.Registration ?? ""),
                new("tin", "Business TIN", Kind: "password"),
                Choice(
                    "settlementBank",
                    "Bank or mobile money",
                    choices,
                    Banks.Any(b => b.Value == item.Bank) ? item.Bank : null
                ),
                new("settlementAccount", "Account or wallet number", Kind: "password"),
                new("registrationAssetId", "Registration certificate", Kind: "pdf"),
                new("registrationExpiresOn", "Registration expires on", Kind: "date", Required: false),
                new("tinAssetId", "TIN certificate", Kind: "pdf"),
                new("tinExpiresOn", "TIN expires on", Kind: "date", Required: false),
            ];
            if (item.Status is not ("draft" or "approved") && item.Directors.Length <= 1)
                actions.Add(new("submit", "Submit for review", [.. business, .. director], true));
            actions.Add(
                new(
                    "draft",
                    item.Status == "approved" ? "Start renewal draft" : "Save business draft",
                    business,
                    item.Status == "approved"
                )
            );
        }
        if (item.Id is null)
            return new(description, [.. actions], []);
        var detail = $"Version {item.Version}";
        if (item.Directors.Length > 0)
            detail += $" · Directors — {string.Join(", ", item.Directors)}";
        if (item.Submitted != null)
            detail += $" · Submitted {item.Submitted:dd MMM yyyy}";
        if (item.Expires != null)
            detail += $" · Expires {item.Expires:dd MMM yyyy}";
        if (item.Status == "checks_failed")
            detail += $"\nCorrect these details and submit again — {item.Failed}.";
        if (item.Status == "rejected")
            detail += $"\n{item.Note}";
        return new(
            description,
            [],
            item.Matches && Offset == 0
                ?
                [
                    new(
                        item.Id.Value.ToString(),
                        item.Name ?? "Business details",
                        detail,
                        item.Status!.Replace('_', ' '),
                        item.Stamp!,
                        [.. actions]
                    ),
                ]
                : []
        );
    }
}
