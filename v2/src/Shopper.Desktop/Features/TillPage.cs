using Shopper.Desktop.Storage;
using Shopper.Domain;
using Shopper.Sync;

namespace Shopper.Desktop.Features;

/// <summary>What every screen shares: one place where refusals become words, and a keypad for a till with no keyboard.</summary>
public abstract partial class TillPage : Page
{
    /// <summary>Why the last thing asked for did not happen, in words for the person who asked.</summary>
    protected string? Problem { get; set; }

    /// <summary>Which rule refused, for a page that shows the reason beside the box it is about.</summary>
    protected string? ProblemCode { get; private set; }

    /// <summary>The refusal itself, for a page that must know whether the request may still have been done.</summary>
    protected Exception? Refusal { get; private set; }

    /// <summary>Something that must finish before it is asked for again.</summary>
    protected bool Busy { get; private set; }

    /// <summary>The box the on-screen keys type into.</summary>
    protected TextEditor? Typing { get; set; }

    /// <summary>Runs what a person asked for. An expected refusal is shown to them; anything else is a fault and is not hidden.</summary>
    protected async Task<bool> TryAsync(Func<Task> work)
    {
        Problem = ProblemCode = null;
        Refusal = null;
        try
        {
            await work();
            return true;
        }
        catch (Exception refused)
            when (refused is RuleException or ServerRefused or ServerUnreachable or LocalStoreException or OverflowException)
        {
            Refusal = refused;
            ProblemCode = (refused as RuleException)?.Code;
            Problem = refused is OverflowException ? "That amount is too large." : refused.Message;
            return false;
        }
    }

    /// <summary>As <see cref="TryAsync"/>, for what must not run twice: a second press while it runs does nothing.</summary>
    protected async Task<bool> OnceAsync(Func<Task> work)
    {
        if (Busy)
            return false;
        Busy = true;
        try
        {
            return await TryAsync(work);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// A box to type in, inside the field called <paramref name="id"/>. It shows clearly when it has the keyboard: at a till
    /// people look from the goods to the screen and back.
    /// </summary>
    protected Element<Command> Entry(TextEditor editor, string id, string? placeholder = null, int height = 48)
    {
        var box = TextField(editor, placeholder)
            .FillWidth()
            .MinHeight(height)
            .FontSize(height > 48 ? 22 : 18)
            .OnFocusChange(FocusMovedCommand);
        return FocusIsIn(id) ? box.Border(2, Colors.Accent) : box;
    }

    /// <summary>Draws again, so the box with the keyboard is the one that shows it.</summary>
    [Command]
    protected void FocusMoved() { }

    protected void Keypad(bool decimals, float height = 48)
    {
        using (Column(role: Role.Group, label: "Keypad").Gap(8))
        {
            foreach (var keys in (string[])["123", "456", "789", decimals ? ".0<" : " 0<"])
                using (Row(id: keys).Gap(8))
                    foreach (var key in keys)
                        Key(key, height);
        }
    }

    private void Key(char key, float height)
    {
        if (key == ' ')
        {
            Box(id: key).Share();
            return;
        }
        var shown = key == '<' ? "⌫" : key.ToString();
        Button(shown, PressCommand(key), id: key, label: key == '<' ? "Delete the last digit" : null)
            .Share()
            .MinHeight(height)
            .FontSize(18)
            .Focusable(false);
    }

    [Command]
    private void Press(char key)
    {
        if (key == '<')
            Typing?.DeleteBackward();
        else
            Typing?.Insert(key.ToString());
    }

    /// <summary>
    /// A large amount. The sign stands by itself: Geist has no cedi sign, and the font that lends one would take the
    /// figures after it as well.
    /// </summary>
    protected void Amount(long amount, float size, string label)
    {
        using (Row(role: Role.Text, label: label).ItemsBaseline().Gap(size / 5))
        {
            Text("GH₵").FontSize(size * 0.62f).Bold().TextColor(Colors.MutedText);
            Text(Money.ToDecimal(amount)).FontSize(size).Bold();
        }
    }

    /// <summary>The chosen row's leading edge: its tint alone is too faint to act on.</summary>
    protected ColorF Edge(bool chosen) => chosen ? Colors.Accent : ColorF.Transparent;

    /// <summary>One choice of a few, all as wide. The chosen one is outlined, as on the web pages: a lighter fill is easily missed.</summary>
    protected Element<Command> Outlined(Element<Command> segment, bool chosen) =>
        segment.Share().MinHeight(44).Center().Border(chosen ? 2 : 0, Colors.Accent);

    protected void ProblemBanner()
    {
        if (Problem is { } problem)
            Banner(NoticeKind.Error, problem, id: "problem");
    }
}
