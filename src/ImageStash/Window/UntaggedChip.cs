using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>
/// The pinned header entry at the top of a <see cref="TagPicker"/>, set apart from the tag rows by a separator (G4, G5).
/// </summary>
public sealed record TagPickerHeader(string Label, bool Marked, bool Inert = false);

/// <summary>
/// The Untagged filter's chip-row and every-tag-list pieces (G4, G5): its wording, its chip at the head of the tag
/// chips, and when the right-edge chip shows and opens its list.
/// </summary>
public static class UntaggedChip
{
    /// <summary>The tooltip on the lit Untagged chip in the chip row (G5).</summary>
    public const string ToolTipText = "Pictures with no tags";

    /// <summary>The entry at the head of the chip row's list of every tag, built from <see cref="Listing.UntaggedLabel"/> (G4).</summary>
    public static string EntryLabel(int count) => $"{Listing.UntaggedLabel} · {TagCountText.Of(count)}";

    /// <summary>
    /// Whether the chip row's right-edge chip ("Every tag") shows (G4): while its list is open, while its tags need a
    /// retry, while Untagged is on, while at least one picture carries no tag and another carries one, or while any live
    /// tag cannot be clicked in the row.
    /// </summary>
    internal static bool ShouldShowEveryTag(bool pickerOpen, Listing listing, int selectableTagChips) =>
        pickerOpen
        || listing.PickerTagsNeedRetry
        || listing.UntaggedOnly
        || (listing.UntaggedCount > 0 && listing.Tags.Count > 0)
        || selectableTagChips < listing.Tags.Count;

    /// <summary>Whether the chip row's list of every tag can open: while a tag exists or Untagged is on (G4).</summary>
    internal static bool CanOpenEveryTag(Listing listing) => listing.Tags.Count > 0 || listing.UntaggedOnly;

    /// <summary>The Untagged chip: not a tag, so no tag menu and no drop target (G5, G17).</summary>
    internal static Button CreateChip(double padding, Action onClick)
    {
        var chip = new Button
        {
            Content = Listing.UntaggedLabel,
            Height = 32,
            Padding = new Thickness(padding, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        chip.Classes.Add(LookStyles.TagChip);
        AutomationProperties.SetName(chip, Listing.UntaggedLabel);
        ToolTipRule.Set(chip, ToolTipText);
        chip.Click += (_, _) => onClick();
        return chip;
    }

    /// <summary>Lights the chip while Untagged is on, and dims and disables its held place once clicked off (G4, G5).</summary>
    internal static void ApplyState(Button chip, bool lit)
    {
        chip.IsEnabled = lit;
        chip.Classes.Set(LookStyles.Lit, lit);
        chip.Classes.Set(LookStyles.FilterUnavailable, !lit);
        chip.Opacity = lit ? 1 : 0.45;
    }
}

/// <summary>
/// Holds the Untagged chip's slot in place after a click turns Untagged off, until the chip row next takes its order
/// (summon, scope choice, search edit, clear or stash replacement), so the first tag chip never slides under the pointer (G4, G5).
/// </summary>
internal sealed class UntaggedChipSlot
{
    private bool wasUntagged;
    private bool holdingSlot;
    private (object? Owner, int Revision) orderKey;

    public bool Shown => wasUntagged || holdingSlot;

    public bool Sync(Listing listing)
    {
        var currentOrder = listing.ChipOrderKey;
        var reordered = currentOrder != orderKey;
        if (reordered)
        {
            orderKey = currentOrder;
            holdingSlot = false;
        }

        if (listing.UntaggedOnly)
        {
            holdingSlot = false;
            wasUntagged = true;
        }
        else
        {
            if (wasUntagged && !reordered)
            {
                holdingSlot = true;
            }

            wasUntagged = false;
        }

        return Shown;
    }
}

/// <summary>
/// The pinned header row and separator above a <see cref="TagPicker"/>'s scrolling tag list, carrying no tag menu and
/// taking no drop (G4, G5, G17).
/// </summary>
internal sealed class UntaggedPickerHeader
{
    private const double ButtonHeight = 30;
    private const double SeparatorHeight = 1;
    private const double SeparatorMarginY = 4;

    /// <summary>The vertical room the header row and its separator take above the scrolling tag list.</summary>
    public const double ReservedHeight = ButtonHeight + SeparatorHeight + 2 * SeparatorMarginY;

    private readonly TextBlock mark = IconGlyph.Of("", 12);
    private readonly TextBlock words = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button button;
    private readonly Border separator;
    private readonly DockPanel container;
    private Action onPick = () => { };

    public UntaggedPickerHeader(double markColumn, double entryLeft, double entryRight)
    {
        Grid.SetColumn(words, 1);
        button = new Button
        {
            Content = new Grid
            {
                ColumnDefinitions = [new ColumnDefinition(markColumn, GridUnitType.Pixel), new ColumnDefinition(1, GridUnitType.Star)],
                Children = { mark, words },
            },
            Focusable = false,
            IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = default,
            Height = ButtonHeight,
            Padding = new Thickness(entryLeft, 0, entryRight, 0),
        };
        button.Click += (_, _) => onPick();

        separator = new Border { Height = SeparatorHeight, Margin = new Thickness(entryLeft, SeparatorMarginY) };
        separator.Bind(Border.BackgroundProperty, separator.GetResourceObservable(LookKeys.Divider));

        DockPanel.SetDock(button, Dock.Top);
        DockPanel.SetDock(separator, Dock.Top);
        container = new DockPanel();
    }

    public Button Button => button;

    public void Attach(Border card, ScrollViewer list)
    {
        if (ReferenceEquals(card.Child, container))
        {
            return;
        }

        card.Child = null;
        container.Children.Clear();
        container.Children.Add(button);
        container.Children.Add(separator);
        container.Children.Add(list);
        card.Child = container;
    }

    public void Detach(Border card, ScrollViewer list)
    {
        if (!ReferenceEquals(card.Child, container))
        {
            return;
        }

        container.Children.Clear();
        card.Child = list;
    }

    public void Update(TagPickerHeader header, bool hasEntries, Action? pick)
    {
        if (pick is not null)
        {
            onPick = pick;
        }

        words.Text = header.Label;
        AutomationProperties.SetName(button, header.Label);
        mark.Opacity = header.Marked ? 1 : 0;
        button.IsEnabled = !header.Inert;
        separator.IsVisible = hasEntries;
    }
}
