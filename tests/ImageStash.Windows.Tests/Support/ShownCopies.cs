using Avalonia.Input;
using ImageStash.Store;
using SkiaSharp;

namespace ImageStash.Windows.Tests.Support;

/// <summary>
/// Flat pictures told apart by their colour, copied in the shown window as a person copies them, for the checks reading
/// what the real clipboard then gives.
/// </summary>
public static class ShownCopies
{
    /// <summary>A flat 8 × 6 picture of <paramref name="colour"/>, to put in the stash as <paramref name="name"/>.</summary>
    public static string Flat(ShownWindow shown, string name, SKColor colour) => shown.Picture(name, 8, 6, (_, _) => colour);

    /// <summary>The colour of the picture <paramref name="read"/> found as PNG bytes.</summary>
    public static SKColor Colour(ClipboardRead read)
    {
        using var picture = SKBitmap.Decode(read.Png!);
        return picture.GetPixel(4, 3);
    }

    /// <summary><c>Ctrl+C</c> in the grid with <paramref name="items"/> selected, its uses recorded.</summary>
    public static async Task Copy(ShownWindow shown, params StashItem[] items)
    {
        var uses = shown.Uses();
        TrayDesktop.Run(() =>
        {
            shown.Listing.Select(items.Select(item => item.Id).ToList(), items[0].Id);
            shown.Grid.Focus();
            ShownWindow.Tap(shown.Grid, Key.C, KeyModifiers.Control);
        });
        await ShownWindow.Eventually(() => shown.Uses() == uses + items.Length && TrayDesktop.Get(() => shown.Handoff.Busy is null));
    }
}
