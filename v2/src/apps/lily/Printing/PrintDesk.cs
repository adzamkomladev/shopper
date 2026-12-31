using Shopper.Desktop.Customers;
using Shopper.Desktop.Registers;
using Shopper.Desktop.Selling;
using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Domain.Access;
using Shopper.Domain.Receipts;
using Shopper.Domain.Sales;

namespace Shopper.Desktop.Printing;

public enum PrintOutcome
{
    Printing,
    Printed,
    Failed,
}

/// <param name="Paper">The receipt or credit note number, or null for a paper that belongs to no sale.</param>
public sealed record PrintJob(string? Paper, PrintOutcome Outcome, string? Problem = null);

/// <summary>Prints on this till's printer, one paper at a time. A sale is saved long before its paper, and never waits for it.</summary>
public sealed partial class PrintDesk(
    RegisterFile register,
    LocalStore store,
    LocalCommands commands,
    Shifts shifts,
    TillClock clock
) : IAsyncDisposable
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>The latest receipt, credit note or slip. A drawer that only opened is not one.</summary>
    public PrintJob? Last { get; private set; }

    /// <summary>Raised on any thread when <see cref="Last"/> changes.</summary>
    public event Action? Changed;

    /// <summary>
    /// After a sale or refund is saved: the paper, and the drawer when cash moved. Never throws for the printer's sake; what
    /// went wrong is in <see cref="Last"/> and on the sale.
    /// </summary>
    public Task AfterAsync(Cashier cashier, ReceiptDocument receipt) =>
        AfterwardsAsync(async () =>
        {
            if (await SettingsAsync() is not { Printer: { } printer } settings)
                return;
            var cash = receipt.Tenders.Any(t => t.Kind == TenderKinds.Cash);
            if (settings.PrintAutomatically)
                await PaperAsync(cashier, receipt, printer, settings.PaperMm, reprint: false, cash);
            else if (cash)
                await SendAsync(null, printer, SlipPrint.Drawer(printer.Model), quiet: true);
        });

    private async Task AfterwardsAsync(Func<Task> print)
    {
        try
        {
            await TurnAsync(print);
        }
        catch (Exception told) when (told is RuleException or LocalStoreException)
        {
            // By Last, when it was the printer. What was sold or paid is saved either way.
        }
    }

    /// <summary>Asked for by a person. Once a copy has come out, the next one says it is a reprint.</summary>
    public Task CopyAsync(Cashier cashier, ReceiptDocument receipt) =>
        TurnAsync(async () =>
        {
            cashier.Require(Permissions.Sell, clock.Read().Server);
            if (await SettingsAsync() is not { Printer: { } printer } settings)
                throw new RuleException("PRINTER_UNCONFIGURED", "This till has no printer yet. A manager adds one in Settings.");
            // A credit note prints when it is made, and keeps no record of its own: any later one is a second copy.
            var reprint = receipt.Kind == "refund" || await PrintedAsync(receipt.SaleId);
            await PaperAsync(cashier, receipt, printer, settings.PaperMm, reprint, openDrawer: false);
        });

    /// <summary>The slip for money onto an account. Like a receipt, it costs the payment nothing when it does not print.</summary>
    public Task AccountAsync(Cashier cashier, AccountSlip slip) =>
        AfterwardsAsync(async () =>
        {
            if (await SettingsAsync() is not { Printer: { } printer } settings)
                return;
            var names = new SlipNames(register.ShopName, register.RegisterName, cashier.Name);
            await SendAsync(null, printer, SlipPrint.Account(slip, names, printer.Model, settings.PaperMm));
        });

    /// <summary>Tries a printer before it is saved as this till's.</summary>
    public Task TestAsync(Cashier cashier, Printer printer, int paperMm) =>
        TryOutAsync(cashier, printer, () => SlipPrint.Test(printer.Model, paperMm, printer.Connection.Describe()));

    public Task NoSaleAsync(Cashier cashier, string reason) =>
        TurnAsync(async () =>
        {
            if ((await SettingsAsync()).Printer is not { } printer)
                throw new RuleException("NO_PRINTER", "Connect a drawer printer in Settings.");
            await shifts.NoSaleAsync(cashier, reason);
            await SendAsync(null, printer, SlipPrint.Drawer(printer.Model), quiet: true);
        });

    public Task OpenDrawerAsync(Cashier cashier, Printer printer) =>
        TryOutAsync(cashier, printer, () => SlipPrint.Drawer(printer.Model), () => shifts.NoSaleAsync(cashier, "Drawer test"));

    private Task TryOutAsync(Cashier cashier, Printer printer, Func<byte[]> paper, Func<Task>? first = null)
    {
        cashier.Require(Permissions.ShopSettings, clock.Read().Server);
        SettingsDesk.Check(printer);
        return TurnAsync(async () =>
        {
            if (first is not null)
                await first();
            try
            {
                await PrinterLink.SendAsync(printer.Connection, paper());
            }
            catch (PrinterFault fault)
            {
                throw Refusal(fault);
            }
        });
    }

    public Task<bool> PrintedAsync(Guid saleId) =>
        store.ReadAsync(db =>
            db.First($"SELECT printed_at IS NOT NULL FROM receipt_output WHERE sale_id = {saleId}", r => r.GetBoolean(0))
        );

    /// <summary>The printers and ports this computer knows, to choose from.</summary>
    public static Task<(IReadOnlyList<string> Printers, IReadOnlyList<string> Ports)> FindAsync() =>
        Task.Run(() =>
            OperatingSystem.IsWindows()
                ? (WindowsSpooler.Installed(), WindowsSerial.Ports())
                : ((IReadOnlyList<string>)[], (IReadOnlyList<string>)[])
        );

    private Task<RegisterSettings> SettingsAsync() => store.ReadAsync(db => RegisterSettings.Read(db, register));

    /// <summary>Lets a paper that is on its way finish, and starts no other.</summary>
    public async ValueTask DisposeAsync() => await _turn.WaitAsync();
}
