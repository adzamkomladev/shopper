using CushtyUI;
using Shopper.Desktop.Features;
using Shopper.Desktop.Sync;
using Shopper.Tests.Support;

namespace Shopper.Tests.Tills;

/// <summary>The till's own window, used from the keyboard the way a cashier uses it, against a real box.</summary>
public sealed class WindowTests
{
    [Fact]
    public async Task A_new_till_is_set_up_and_sells_and_one_stray_key_does_not_finish_a_sale()
    {
        await using var database = await Database.EmptyAsync();
        var (shop, _) = await DemoRegister.CreateAsync(database);
        await using var box = await Box.StartAsync(database);
        var code = await TestTill.CodeAsync(database, shop);
        var folder = TestTill.NewFolder();
        // The window lives on one thread: nothing in here may await.
        await Task.Factory.StartNew(() => Walk(folder, box.Address, code), TaskCreationOptions.LongRunning);

        await Until.TrueAsync(async () => await database.OneAsync("SELECT count(*) FROM sale") == "2");
        Assert.Equal(
            ["689000|700000|11000", "346080|346080|0"],
            await database.RowsAsync("SELECT concat_ws('|', total, paid, change) FROM sale ORDER BY receipt_number")
        );
        Assert.Equal("0", await database.OneAsync("SELECT sum(amount) FROM journal_line"));
    }

    private static void Walk(string folder, Uri box, string code)
    {
        using var fonts = FontLibrary.CreateDefault();
        var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
        using var window = new HeadlessHost(
            app,
            new HeadlessOptions
            {
                Width = 1366,
                Height = 768,
                Fonts = fonts,
            }
        );

        See(window, "Set up this till", Role.Button);
        window.Focus("Shop’s address");
        window.Type(box.ToString());
        window.Focus("Code");
        window.Type(code);
        window.Focus("Name of this till");
        window.Type("Front till");
        window.Key(Keys.Enter);

        See(window, "Efua Mensah Cashier");
        NothingToTripOn(window);
        window.Click("Efua Mensah Cashier");
        window.Type("1234");
        window.Key(Keys.Enter);

        See(window, "Cash in the drawer, GH₵");
        window.Type("200");
        window.Key(Keys.Enter);

        See(window, "Ready for the next customer");
        window.Type("6034000120024");
        window.Key(Keys.Enter);
        See(window, "Remove Milo tin 400 g");
        NothingToTripOn(window);

        // The first F5 only goes to the money.
        window.Key(Keys.F5);
        window.Settle();
        Assert.Equal("Cash received, GH₵", window.Focused?.Name);
        Assert.Empty(window.FindAll("Next customer"));
        window.Type("70");
        window.Key(Keys.F5);
        See(window, "Next customer");
        NothingToTripOn(window);

        // The scanner starts the next sale by itself. Weighed goods come to 34.608; the card terminal takes 34.61.
        window.Type("2000001012369");
        window.Key(Keys.Enter);
        See(window, "Remove Fresh tomatoes");
        window.Key(Keys.D3, KeyModifiers.Alt);
        window.Settle();
        window.Type("004512");
        window.Key(Keys.F5);
        See(window, "Next customer");
        // Sent to the box before this window closes.
        window.WaitFor(() => app.Till!.Status is { Pending: 0, Server: ServerState.Online }, 20, "the sale to be sent");
    }

    /// <summary>Unnamed controls, cut-off text and the rest of what the framework can see for itself.</summary>
    internal static void NothingToTripOn(HeadlessHost window)
    {
        // A dialog growing to fit its list covers it for a moment. What a person is left looking at is what counts.
        window.Settle();
        var problems = window.Check();
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    internal static void See(HeadlessHost window, string name, Role role = default)
    {
        try
        {
            window.WaitFor(() => window.FindAll(name, role).Count > 0, 20, name);
        }
        catch (TimeoutException late)
        {
            throw new TimeoutException($"{late.Message}. On the screen instead:\n{window.Dump(400)}", late);
        }
    }

    internal static Task OnItsThread(string folder, string who, string pin, Action<HeadlessHost> walk) =>
        Task
            .Factory.StartNew(
                () =>
                {
                    using var fonts = FontLibrary.CreateDefault();
                    var app = new TillApp(folder, Path.Combine(folder, "no-older-till"));
                    var options = new HeadlessOptions
                    {
                        Width = 1024,
                        Height = 700,
                        Fonts = fonts,
                    };
                    using var window = new HeadlessHost(app, options);
                    See(window, who);
                    window.Click(who);
                    window.Type(pin);
                    window.Key(Keys.Enter);
                    See(window, "Ready for the next customer");
                    walk(window);
                    window.Close();
                    return app.Closing;
                },
                TaskCreationOptions.LongRunning
            )
            .Unwrap();
}
