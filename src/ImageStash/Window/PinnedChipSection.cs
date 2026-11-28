using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using ImageStash.Look;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// The pinned tag chips' section in <see cref="ChipRow"/> (G4, G5, G7, G17, F10): laid after the scopes (and after
/// Untagged while it is on) and before the other tag chips, set apart from them by a hairline divider, and present only
/// while the listing holds at least one pinned place.
/// </summary>
internal sealed class PinnedChipSection
{
    private const double DividerWidth = 1;
    private const double DividerHeight = 20;
    private const double DividerMargin = 2;

    /// <summary>Segoe Fluent Icons Pinned glyph (F10), matching <see cref="WindowPin"/>.</summary>
    internal const string PinGlyph = "\uE840";
    internal const double PinGlyphSize = 11;
    internal const double PinGlyphGap = 4;

    private readonly List<(Button Chip, string Tag)> chips = [];
    private IReadOnlyList<string> tags = [];

    public PinnedChipSection()
    {
        Divider = new Border
        {
            Width = DividerWidth,
            Height = DividerHeight,
            Margin = new Thickness(DividerMargin, 0),
            Focusable = false,
        };
        Divider.Bind(Border.BackgroundProperty, Divider.GetResourceObservable(LookKeys.Divider));
    }

    /// <summary>The hairline separating the pinned section from the other tag chips.</summary>
    public Border Divider { get; }

    /// <summary>The pinned chip controls currently built in pin order.</summary>
    public IReadOnlyList<(Button Chip, string Tag)> Chips => chips;

    /// <summary>Whether more pinned places exist than chip controls have been built for.</summary>
    public bool NeedsMore => chips.Count < tags.Count;

    /// <summary>Whether the listing currently holds any pinned place (live or dead).</summary>
    public bool HasPlaces => tags.Count > 0;

    /// <summary>Updates the remembered pinned tag order and returns whether the sequence of tags changed.</summary>
    public bool UpdateTags(IReadOnlyList<TagCount> pinnedPlaces)
    {
        var next = pinnedPlaces.Select(count => count.Tag).ToList();
        if (next.SequenceEqual(tags, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        tags = next;
        return true;
    }

    /// <summary>
    /// Synchronises the pinned chip controls in <paramref name="rowChildren"/> starting at <paramref name="startIndex"/>,
    /// reusing existing <see cref="Button"/> instances for tags remaining in the made slice, and keeps
    /// <see cref="Divider"/> right after them whenever both pinned and unpinned chips exist.
    /// </summary>
    public void Sync(
        Controls rowChildren,
        int startIndex,
        int maxMade,
        bool hasOtherChips,
        Func<string, Button> makeChip,
        Action<Button> onRemove)
    {
        var made = Math.Min(tags.Count, maxMade);
        var keepSet = new HashSet<string>(tags.Take(made), StringComparer.OrdinalIgnoreCase);
        var existing = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);

        foreach (var (chip, tag) in chips)
        {
            if (keepSet.Contains(tag))
            {
                existing[tag] = chip;
            }
            else
            {
                onRemove(chip);
                rowChildren.Remove(chip);
            }
        }

        var nextChips = new List<(Button Chip, string Tag)>(made);
        for (var i = 0; i < made; i++)
        {
            var tag = tags[i];
            var targetIndex = startIndex + i;
            if (existing.TryGetValue(tag, out var reused))
            {
                var currentIndex = rowChildren.IndexOf(reused);
                if (currentIndex != targetIndex)
                {
                    rowChildren.Move(currentIndex, targetIndex);
                }

                nextChips.Add((reused, tag));
            }
            else
            {
                var chip = makeChip(tag);
                rowChildren.Insert(targetIndex, chip);
                nextChips.Add((chip, tag));
            }
        }

        chips.Clear();
        chips.AddRange(nextChips);

        var needDivider = chips.Count > 0 && hasOtherChips;
        var dividerIndex = startIndex + chips.Count;
        var currentDivider = rowChildren.IndexOf(Divider);
        if (!needDivider && currentDivider >= 0)
        {
            rowChildren.RemoveAt(currentDivider);
        }
        else if (needDivider && currentDivider < 0)
        {
            rowChildren.Insert(dividerIndex, Divider);
        }
        else if (needDivider && currentDivider != dividerIndex)
        {
            rowChildren.Move(currentDivider, dividerIndex);
        }
    }

    /// <summary>
    /// Builds the template for a pinned chip: a small pin glyph beside the tag word in a two-column grid so the label
    /// can ellipsize inside a fixed chip width, or the control itself while an in-place <see cref="TagRenameBox"/> is
    /// open, leaving <see cref="ContentControl.Content"/> as <c>#&lt;tag&gt;</c>.
    /// </summary>
    public static IDataTemplate CreateContentTemplate(Button chip) => new FuncDataTemplate<object>((content, _) =>
    {
        if (content is not string label)
        {
            return content as Control;
        }

        var pin = IconGlyph.Of(PinGlyph, PinGlyphSize);
        pin.Margin = new Thickness(0, 0, PinGlyphGap, 0);
        var words = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTipRule.ShowWhenTrimmed(chip, words, label);
        Grid.SetColumn(words, 1);
        return new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(1, GridUnitType.Star)],
            VerticalAlignment = VerticalAlignment.Center,
            Children = { pin, words },
        };
    });
}
