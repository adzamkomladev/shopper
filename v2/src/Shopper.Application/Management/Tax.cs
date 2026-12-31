using System.Text.Json;
using Shopper.Application.Catalogue;
using Shopper.Application.Changes;
using Shopper.Contracts;
using Shopper.Domain;
using Shopper.Domain.Customers;
using Shopper.Persistence;
using Shopper.Persistence.Commands;

namespace Shopper.Application.Management;

internal sealed partial record Desk
{
    private async Task<Section> TaxAsync(CancellationToken ct)
    {
        var registration = May("tax.write") && Search == "";
        var skip = registration && Offset != 0 ? Offset - 1 : Offset;
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,effective_from,vat_bps,nhil_bps,getfund_bps,covid_bps,source FROM tax_rule
            WHERE org_id={Org} AND (source ILIKE {Pattern} OR effective_from::text ILIKE {Pattern})
            ORDER BY effective_from DESC LIMIT {Limit} OFFSET {skip}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                $"From {r.GetFieldValue<DateOnly>(1):yyyy-MM-dd}",
                $"VAT {r.GetInt32(2) / 100m:0.##}% · NHIL {r.GetInt32(3) / 100m:0.##}% · GETFund {r.GetInt32(4) / 100m:0.##}% · COVID {r.GetInt32(5) / 100m:0.##}%\n{r.GetString(6)}",
                r.GetFieldValue<DateOnly>(1) > Day ? "Future" : "Effective by this day",
                "",
                []
            ),
            ct
        );
        var totals = await Db.QueryAsync(
            $"""
            SELECT a.name,-sum(l.amount)::bigint FROM journal_line l JOIN ledger_account a ON a.org_id=l.org_id AND a.id=l.account_id
            WHERE l.org_id={Org} AND l.posted_on={Day} AND a.system_key IN ('vat','nhil','getfund','covid')
            GROUP BY a.name ORDER BY a.name
            """,
            r => $"{r.GetString(0)} {Money.Format(r.GetInt64(1))}",
            ct
        );
        var summary = totals.Count == 0 ? "No tax postings on this day." : string.Join(" · ", totals);
        DeskAction[] actions = May("tax.write")
            ?
            [
                new(
                    "add",
                    "Schedule tax rule",
                    [
                        new("date", "Effective from", Accra.Day(DateTimeOffset.UtcNow).AddDays(1).ToString("yyyy-MM-dd"), "date"),
                        new("vat", "VAT (basis points)"),
                        new("nhil", "NHIL (basis points)"),
                        new("getfund", "GETFund (basis points)"),
                        new("covid", "COVID (basis points)", "0"),
                        new("source", "Source"),
                    ],
                    true
                ),
            ]
            : [];
        if (registration && Offset == 0)
            rows.Insert(0, await RegistrationAsync(ct));
        return new($"{summary} A new rule applies from its start date. 100 basis points equals 1%.", actions, rows);
    }

    private async Task RuleAsync(CommandScope scope, DeskEdit edit, CancellationToken ct)
    {
        var v = edit.Values;
        if (edit.Action == "registration")
        {
            var tin = v["tin"].ToUpperInvariant();
            if (tin != "" && !CustomerFields.ValidTin(tin) || tin == "" && v["date"] != "")
                throw new RuleException("MALFORMED", "Enter the business TIN for a VAT registration.");
            DateOnly? registered = v["date"] == "" ? null : Date(v["date"]);
            var before = await CatalogueReader.SettingsAsync(Db, Org, ct);
            if (tin != (before.Tin ?? ""))
                await ReferenceHistory.RememberAsync(scope, "tin", "", before.Tin ?? "", ct);
            if (registered != before.VatRegisteredFrom)
                await ReferenceHistory.RememberAsync(
                    scope,
                    "vat",
                    "",
                    before.VatRegisteredFrom?.ToString("yyyy-MM-dd") ?? "",
                    ct
                );
            await Db.ExecuteAsync(
                $"""
                UPDATE org SET tin={(tin == "" ? null : tin)},vat_registered_from={registered},price_mode={v[
                    "mode"
                ]},cash_rounding={v["rounding"]}
                WHERE id={Org}
                """,
                ct
            );
            var settings = await CatalogueReader.SettingsAsync(Db, Org, ct);
            await ChangeFeed.RecordAsync(
                scope,
                [new("org-setting", Org, "upsert", JsonSerializer.SerializeToNode(settings, DomainJson.Default.OrgSettings)!)],
                await ChangeFeed.AffectedStoresAsync(scope, null, ct),
                ct
            );
            return;
        }
        var date = Date(v["date"]);
        if (date <= Accra.Day(DateTimeOffset.UtcNow))
            throw new RuleException("MALFORMED", "Choose a future start date to preserve completed sales.");
        int RateOf(string key) =>
            int.TryParse(v[key], out var rate) && rate is >= 0 and <= 10000
                ? rate
                : throw new RuleException("MALFORMED", "Enter each rate as whole basis points between 0 and 10,000.");
        await Db.ExecuteAsync(
            $"""
            INSERT INTO tax_rule(id,org_id,effective_from,vat_bps,nhil_bps,getfund_bps,covid_bps,source)
            VALUES({edit.RequestId},{Org},{date},{RateOf("vat")},{RateOf("nhil")},{RateOf("getfund")},{RateOf("covid")},{v[
                "source"
            ]})
            """,
            ct
        );
        var rule = (await CatalogueReader.TaxRulesAsync(Db, Org, ct)).Single(x => x.Id == edit.RequestId);
        await ChangeFeed.RecordAsync(
            scope,
            [new("tax-rule", rule.Id, "upsert", JsonSerializer.SerializeToNode(rule, DomainJson.Default.TaxRule)!)],
            await ChangeFeed.AffectedStoresAsync(scope, null, ct),
            ct
        );
    }

    private async Task<DeskRow> RegistrationAsync(CancellationToken ct)
    {
        var current = await CatalogueReader.SettingsAsync(Db, Org, ct);
        var action = new DeskAction(
            "registration",
            "Registration",
            [
                new("tin", "Business TIN", current.Tin ?? "", Required: false),
                new(
                    "date",
                    "Registered for VAT from",
                    current.VatRegisteredFrom?.ToString("yyyy-MM-dd") ?? "",
                    "date",
                    Required: false
                ),
                Choice(
                    "mode",
                    "Tax in prices",
                    [new("inclusive", "Included"), new("exclusive", "Added at sale")],
                    current.PriceMode
                ),
                Choice(
                    "rounding",
                    "Cash rounding",
                    [new("none", "None"), new("10p", "Nearest 10 pesewas")],
                    current.CashRounding
                ),
            ],
            true
        );
        var version = Shopper.Domain.Audit.CanonicalJson.Sha256(
            JsonSerializer.Serialize(current, DomainJson.Default.OrgSettings)
        );
        return new(
            Org.ToString(),
            "Business tax settings",
            current.VatRegisteredFrom is { } day ? $"VAT registered from {day:yyyy-MM-dd}" : "No VAT registration date",
            current.PriceMode,
            version,
            [action]
        );
    }

    private async Task<Section> FiscalAsync(CancellationToken ct)
    {
        var rows = await Db.QueryAsync(
            $"""
            SELECT id,invoice_number,kind,status,attempts,sdc_id,rejection_message FROM fiscal_doc
            WHERE org_id={Org} AND (cardinality({Branches})=0 OR branch_id=ANY({Branches}))
              AND created_at>=({Day}::date::timestamp AT TIME ZONE 'UTC') AND created_at<({Day.AddDays(
                1
            )}::date::timestamp AT TIME ZONE 'UTC')
              AND (invoice_number ILIKE {Pattern} OR status ILIKE {Pattern})
            ORDER BY created_at DESC,id LIMIT {Limit} OFFSET {Offset}
            """,
            r => new DeskRow(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                $"{r.GetString(2)} · {r.GetInt32(4)} attempts · {r.Text(5)} {r.Text(6)}",
                r.GetString(3),
                "",
                []
            ),
            ct
        );
        return new("Check submission status and the fiscal identifier against the original receipt.", [], rows);
    }
}
