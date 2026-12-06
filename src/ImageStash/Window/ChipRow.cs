using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ImageStash.Look;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// The window's own drag-out while it is in progress (G9): the items it carries, read when it started, and whether a
/// chip of the window took it. Each drag has its own, so a chip's take never outlives its drag (G10).
/// </summary>
public sealed class OwnDrag(IReadOnlyList<StashItem> items)
{
    public IReadOnlyList<StashItem> Items { get; } = items;

    /// <summary>A tag chip or Favorites took the drag: it landed nowhere outside the window, so it is no use (G10).</summary>
    public bool TakenByChip { get; set; }
}

/// <summary>
/// The chip row (G4, G5): Recent, Hot, Favorites and All, then the listing's tag chips in order, on one line, up to the
/// first that does not fit whole, with Every tag at the right edge when a live tag cannot be clicked in the strip.
/// Tag choices update the search and rerank the chips with lit tags first, matching a typed search.
/// All is lit during a search, beside the tags that are words of it. Tiles dragged out of the window and
/// dropped on a tag chip get the tag, on Favorites the flag (G17); any other drag over a chip is the window's drop, as
/// anywhere else in it (G11). Chips take no focus, so Tab goes from the box to the grid (G7). Only the tag chips that
/// could fit are made, however many tags the stash holds, so the summon stays within its second (G1).
/// </summary>
public sealed class ChipRow : Panel
{
    private const double Spacing = 6;

    /// <summary>A tag chip's padding each side, where the chip is built and where the row measures and counts chips.</summary>
    private const double TagChipPadding = 10;

    /// <summary>A scope chip's width, its glyph centred in it: compact, so the row leaves room for tags.</summary>
    private const double ScopeChipWidth = 36;

    /// <summary>The narrowest a tag chip can be, its padding alone, which bounds how many could ever fit in a width.</summary>
    internal const double NarrowestChip = 2 * TagChipPadding;

    /// <summary>The line between the scopes and the tag chips, and the room it takes each side.</summary>
    private const double SeparatorWidth = 1, SeparatorMargin = 2;

    /// <summary>
    /// Recent, Hot, Favorites and All, shown as a clock, a flame (<see cref="HotFlame"/>: Segoe Fluent Icons has none), the
    /// favorite star outlined as a scope rather than a flag, and a grid (F10), each called by G4's name in its tooltip and to
    /// a screen reader.
    /// </summary>
    private static readonly (Scope Scope, string Name, string? Glyph)[] ScopeFaces =
    [
        (Scope.Recent, "Recent", ""),
        (Scope.Hot, "Hot", null),
        (Scope.Favorites, "Favorites", FavoriteStar.Outlined),
        (Scope.All, "All", ""),
    ];

    private readonly Listing listing;
    private readonly Organising organising;
    private readonly PressOnce? heldKeys;
    private readonly ClipboardPaste? paste;
    private readonly Func<OwnDrag?> ownDrag;
    private readonly (Button Chip, Scope Scope)[] scopes;
    private readonly Border separator;
    private readonly Button untaggedChip;
    private readonly PinnedChipSection pinnedSection = new();
    private readonly PinnedChipDrag pinnedDrag;
    private readonly List<(Button Chip, string Tag)> tagChips = [];

    /// <summary>The chip that lists every tag anchors its popup at the row's right edge.</summary>
    private readonly Button everyTag;
    private readonly TagPicker picker = new();
    private readonly OpenTagList everyTagList = new();

    /// <summary>Every tag the listing's chips hold, in order; the tag chips are made for the first of them.</summary>
    private IReadOnlyList<string> chipTags = [];

    /// <summary>The width the tag chips were made for, and the widest the row has been offered.</summary>
    private double madeFor;
    private double widest;
    private bool makingMore;
    private int fitting;
    private bool everyTagShown;
    private IDisposable? ring;
    private Button? ringedChip;
    private double widthBeforeRing;

    /// <param name="ownDrag">The window's own drag in progress, or null.</param>
    public ChipRow(Listing listing, Organising organising, Func<OwnDrag?> ownDrag, PressOnce? heldKeys = null, ClipboardPaste? paste = null)
    {
        this.listing = listing;
        this.organising = organising;
        this.ownDrag = ownDrag;
        this.heldKeys = heldKeys;
        this.paste = paste;
        picker.ConfigureTagManagement(listing, organising, heldKeys, paste);
        picker.RowRenamed += everyTagList.Renamed;
        // What does not fit is laid beyond the right edge: clipped, it is neither seen nor reached.
        ClipToBounds = true;
        scopes = ScopeFaces.Select(face => (ScopeChip(face.Name, face.Glyph, face.Scope), face.Scope)).ToArray();
        foreach (var (chip, scope) in scopes)
        {
            Children.Add(chip);
            if (scope == Scope.Favorites)
            {
                TakesOwnDrag(chip, tag: null);
            }
        }

        separator = new Border { Width = SeparatorWidth, Height = 20, Margin = new Thickness(SeparatorMargin, 0) };
        separator.Bind(Border.BackgroundProperty, separator.GetResourceObservable(LookKeys.Divider));
        untaggedChip = UntaggedChip.CreateChip(TagChipPadding, () => _ = listing.SetUntaggedOnly(false));

        everyTag = EveryTagChip();
        everyTag.Click += (_, _) => _ = ToggleEveryTag();
        picker.Closed += (_, _) => InvalidateMeasure();
        Children.Add(everyTag);
        LogicalChildren.Add(picker);
        pinnedDrag = new PinnedChipDrag(this, listing, organising, pinnedSection, Spacing, () => picker.Close(), EndRing);
        listing.Changed += Show;
        Show();
    }

    /// <summary>The list of every tag, while open (G4).</summary>
    public TagPicker Picker => picker;

    /// <summary>Cancels an active pinned chip drag without committing; returns whether a drag was cancelled.</summary>
    internal bool CancelPinnedDrag() => pinnedDrag.CancelActive();

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width))
        {
            widest = Math.Max(widest, availableSize.Width);
        }

        // Wider than the chips were made for, with tags left: more are made after this pass, never during it.
        if ((pinnedSection.NeedsMore || tagChips.Count < chipTags.Count) && widest > madeFor && !makingMore)
        {
            makingMore = true;
            Dispatcher.UIThread.Post(() =>
            {
                makingMore = false;
                if ((pinnedSection.NeedsMore || tagChips.Count < chipTags.Count) && Widest() > madeFor)
                {
                    MakeTagChips();
                }
            });
        }

        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
        }

        Fit(availableSize.Width);
        var shown = Children.Where(Shown).ToList();
        return new Size(shown.Sum(child => child.DesiredSize.Width) + Spacing * Math.Max(0, shown.Count - 1), Children.Max(child => child.DesiredSize.Height));
    }

    /// <summary>
    /// The shown chips left to right, but the chip that lists every tag at the row's right edge, so it stays put as the
    /// chips before it come and go (G4); the hidden ones beyond the edge.
    /// </summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        Fit(finalSize.Width);
        var x = 0.0;
        var i = 0;
        while (i < Children.Count)
        {
            var child = Children[i];
            if (pinnedDrag.TryArrange(pinnedSection.Chips, Shown, child, finalSize.Height, ref x, out var consumed))
            {
                i += consumed;
                continue;
            }

            var shown = Shown(child);
            var y = (finalSize.Height - child.DesiredSize.Height) / 2;
            var at = !shown ? finalSize.Width + Spacing : ReferenceEquals(child, everyTag) ? Math.Max(x, finalSize.Width - child.DesiredSize.Width) : x;
            child.Arrange(new Rect(at, y, child.DesiredSize.Width, child.DesiredSize.Height));
            child.IsHitTestVisible = shown;
            x += shown ? child.DesiredSize.Width + Spacing : 0;
            i++;
        }

        return finalSize;
    }

    private bool Shown(Control child) => ReferenceEquals(child, everyTag) ? everyTagShown : Children.IndexOf(child) < fitting;

    /// <summary>
    /// As many whole tag chips as fit, with Every tag when a live tag is hidden or unavailable for filtering.
    /// </summary>
    private void Fit(double width)
    {
        // Reserve the picker even before it first appears, so adding a tag never evicts an existing target.
        var besidePicker = width - Spacing - everyTag.DesiredSize.Width;
        fitting = Fitting(besidePicker);
        var selectable = Children.Take(fitting).OfType<Button>().Count(chip =>
            chip != untaggedChip && chip.Classes.Contains(LookStyles.TagChip)
            && chip.IsEnabled && !chip.Classes.Contains(LookStyles.FilterUnavailable));
        everyTagShown = UntaggedChip.ShouldShowEveryTag(picker.IsOpen, listing, selectable);
    }

    /// <summary>
    /// How many children before the last chip show, in order: the four scopes always, then the separator, Untagged when
    /// on, the pinned section, and the other tag chips up to the first that does not fit whole, so a lesser tag never
    /// shows where a greater one is missing (G4); a divider only beside a chip that follows it.
    /// </summary>
    private int Fitting(double width)
    {
        var count = 0;
        var used = 0.0;
        foreach (var child in Children.Take(Children.Count - 1))
        {
            var next = used + (count > 0 ? Spacing : 0) + child.DesiredSize.Width;
            if (count >= scopes.Length && next > width)
            {
                break;
            }

            used = next;
            count++;
        }

        return count > 0 && (Children[count - 1] == separator || Children[count - 1] == pinnedSection.Divider)
            ? count - 1
            : count;
    }

    /// <summary>Updates the tag places, their availability and the open list of live tags (G4, G17).</summary>
    private void Show()
    {
        foreach (var (chip, scope) in scopes)
        {
            chip.Classes.Set("accent", listing.LitChip == scope);
        }

        var pinnedChanged = pinnedSection.UpdateTags(listing.PinnedChips);
        var tags = listing.Chips.Select(count => count.Tag).ToList();
        SyncUntaggedChip();
        if (pinnedChanged || !tags.SequenceEqual(chipTags))
        {
            chipTags = tags;
            MakeTagChips();
        }

        // The chips can stay the same while the stash's tags change, and with them whether the last chip shows.
        InvalidateMeasure();
        LightTagChips();
        pinnedDrag.OnChipsChanged();
        // An open list keeps its rows as tags lose their last items (G4); it closes on counts it cannot trust (unless Untagged is on), or with no stash.
        if (picker.IsOpen && ((!listing.UntaggedOnly && listing.PickerTagsStale) || listing.Store is null))
        {
            picker.Close();
        }
        else if (picker.IsOpen)
        {
            picker.Show(EveryTag(), UntaggedHeader());
        }
    }

    private void SyncUntaggedChip()
    {
        var show = listing.UntaggedOnly;
        var present = Children.Contains(untaggedChip);
        if (show && !present)
        {
            if (!Children.Contains(separator))
            {
                Children.Insert(scopes.Length, separator);
            }

            Children.Insert(scopes.Length + 1, untaggedChip);
        }
        else if (!show && present)
        {
            Children.Remove(untaggedChip);
            if (pinnedSection.Chips.Count == 0 && tagChips.Count == 0 && Children.Contains(separator))
            {
                Children.Remove(separator);
            }
        }
    }

    private TagPickerHeader UntaggedHeader() =>
        new(UntaggedChip.EntryLabel(listing.UntaggedCount), listing.UntaggedOnly);

    private void PickUntagged() => _ = listing.ToggleUntagged();

    private void LightTagChips()
    {
        var lit = listing.LitTags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var searching = listing.IsSearch;
        LightChips(pinnedSection.Chips, listing.PinnedChips, lit, searching);
        LightChips(tagChips, listing.Chips, lit, searching);
    }

    private void LightChips(IReadOnlyList<(Button Chip, string Tag)> chips, IReadOnlyList<TagCount> places, HashSet<string> lit, bool searching)
    {
        for (var i = 0; i < chips.Count; i++)
        {
            var (chip, tag) = chips[i];
            var live = places[i].Items > 0;
            var marked = lit.Contains(tag);
            var available = listing.CanFilterTag(tag, searching, marked);
            // A live chip keeps receiving drags even while its filter action is unavailable.
            chip.IsEnabled = live;
            chip.Classes.Set(LookStyles.FilterUnavailable, !available);
            chip.Classes.Set("accent", marked);
            UpdateTagOpacity(chip);
            if (!live)
            {
                EndRing(chip);
            }

            if (listing.LiveTag(tag) is { } current)
            {
                ShowTagSpelling(chip, current.Tag);
            }
        }
    }

    private static void UpdateTagOpacity(Button chip) =>
        chip.Opacity = chip.Content is not TagRenameBox && chip.Classes.Contains(LookStyles.FilterUnavailable) ? 0.45 : 1;

    private void ShowTagSpelling(Button chip, string tag)
    {
        var label = "#" + tag;
        if (AutomationProperties.GetName(chip) == label)
        {
            return;
        }

        ((TagManagementMenu)chip.ContextMenu!).CancelRename();
        EndRing(chip);
        if (double.IsNaN(chip.Width))
        {
            // The original label sized this place. Trim the new label if it needs more room.
            chip.Measure(Size.Infinity);
            chip.Width = chip.DesiredSize.Width;
        }

        chip.Content = label;
        AutomationProperties.SetName(chip, label);
    }

    /// <summary>
    /// Every tag, the commonest first as the list opens and held while it is open, whatever the query, the lit ones
    /// marked, a tag that has lost its last item inert as its dead chip place is (G4); made when the list opens, not at
    /// every load (G1).
    /// </summary>
    private IReadOnlyList<TagPickerEntry> EveryTag()
    {
        var lit = listing.LitTags.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return everyTagList.Rows(listing.Tags).Select(row =>
            new TagPickerEntry(row.Tag, row.Items, lit.Contains(row.Tag), Inert: row.Items == 0, Pinned: listing.HasPin(row.Tag))).ToList();
    }

    private async Task ToggleEveryTag()
    {
        if (picker.IsOpen)
        {
            picker.Close();
            return;
        }

        var ready = await ReadEveryTag();
        if ((ready || (listing.UntaggedOnly && listing.Store is not null)) && everyTag.IsEffectivelyVisible && !picker.IsOpen && UntaggedChip.CanOpenEveryTag(listing))
        {
            everyTagList.Close();
            picker.Open(everyTag, EveryTag(), tag => _ = PickEveryTag(tag), UntaggedHeader(), PickUntagged);
        }
    }

    private async Task PickEveryTag(string tag)
    {
        var revision = listing.TagChoiceRevision;
        if (await ReadEveryTag() && revision == listing.TagChoiceRevision)
        {
            await listing.ChooseTag(tag, fromPicker: true);
        }
    }

    private async Task<bool> ReadEveryTag()
    {
        var store = listing.Store;
        if (listing.PickerTagsStale)
        {
            await listing.Refresh();
            await listing.Settle();
        }

        return store == listing.Store && !listing.PickerTagsStale;
    }

    /// <summary>
    /// The tag chips for the first of <see cref="chipTags"/>: one more than the widest the row can be now could hold, at
    /// the narrowest a chip can be, so the first that does not fit is among them and the row shows every one that does.
    /// </summary>
    private void MakeTagChips()
    {
        madeFor = Widest();
        var maxMade = (int)(madeFor / (NarrowestChip + Spacing)) + 1;
        var made = Math.Min(chipTags.Count, maxMade);
        var needSeparator = pinnedSection.HasPlaces || made > 0 || listing.UntaggedOnly;
        if (needSeparator && !Children.Contains(separator))
        {
            Children.Insert(scopes.Length, separator);
        }

        var pinnedStart = scopes.Length + 1 + (listing.UntaggedOnly ? 1 : 0);
        pinnedSection.Sync(Children, pinnedStart, maxMade, hasOtherChips: made > 0, tag => TagChip(tag, pinned: true), chip =>
        {
            EndRing(chip);
            pinnedDrag.OnChipRemoved(chip);
        });

        var tagStart = pinnedStart + pinnedSection.Chips.Count + (Children.Contains(pinnedSection.Divider) ? 1 : 0);
        // Ordinal matches chipTags's sequence equality so a case-only spelling change on rerank gets a fresh menu/closure.
        var keepSet = new HashSet<string>(chipTags.Take(made), StringComparer.Ordinal);
        var existing = new Dictionary<string, Button>(StringComparer.Ordinal);
        foreach (var (chip, tag) in tagChips)
        {
            if (keepSet.Contains(tag))
            {
                existing[tag] = chip;
            }
            else
            {
                EndRing(chip);
                Children.Remove(chip);
            }
        }

        var nextChips = new List<(Button Chip, string Tag)>(made);
        for (var i = 0; i < made; i++)
        {
            var tag = chipTags[i];
            var targetIndex = tagStart + i;
            if (existing.TryGetValue(tag, out var reused))
            {
                var currentIndex = Children.IndexOf(reused);
                if (currentIndex != targetIndex)
                {
                    Children.Move(currentIndex, targetIndex);
                }

                nextChips.Add((reused, tag));
            }
            else
            {
                var chip = TagChip(tag, pinned: false);
                Children.Insert(targetIndex, chip);
                nextChips.Add((chip, tag));
            }
        }

        tagChips.Clear();
        tagChips.AddRange(nextChips);

        if (!needSeparator && Children.Contains(separator))
        {
            Children.Remove(separator);
        }

        LightTagChips();
    }

    /// <summary>The widest the row can be now: the widest it was offered, or the window's, which holds it.</summary>
    private double Widest() => Math.Max(widest, TopLevel.GetTopLevel(this)?.ClientSize.Width ?? 0);

    /// <summary>
    /// A scope chip, its glyph alone on its face and its name in its tooltip and to a screen reader, which is how a check
    /// or a script finds it; its click is the person's choice of the scope (G4, <see cref="Listing.ChooseScope(Scope)"/>). The glyph takes the chip's words
    /// colour, so a lit chip reads as lit in either look as a chip of words does (G5, F10).
    /// </summary>
    private Button ScopeChip(string name, string? glyph, Scope scope)
    {
        Control face = glyph is null ? HotFlame.Of() : IconGlyph.Of(glyph, 16);
        var chip = Chip(face, LookStyles.ScopeChip, padding: 0);
        chip.Width = ScopeChipWidth;
        chip.HorizontalContentAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetName(chip, name);
        ToolTipRule.Set(chip, $"{name} ({StashKeys.ScopeHint(scope)})");
        chip.Click += (_, _) => _ = listing.ChooseScope(scope);
        return chip;
    }

    /// <summary>
    /// The chip that lists every tag: a tag glyph and a chevron, saying it opens the tags, about as wide as the "…" it
    /// replaced so the row keeps its room for tag chips (G4); "Every tag" in its tooltip and to a screen reader.
    /// </summary>
    private static Button EveryTagChip()
    {
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { IconGlyph.Of("", 14), IconGlyph.Of("", 10) } };
        var chip = Chip(face, LookStyles.ScopeChip, padding: 8);
        AutomationProperties.SetName(chip, "Every tag");
        ToolTipRule.Set(chip, "Every tag");
        return chip;
    }

    /// <summary>A tag chip: its click adds the tag as stored to the search, and a lit chip's click takes its word out (G4).</summary>
    private Button TagChip(string tag, bool pinned)
    {
        var chip = Chip("#" + tag, LookStyles.TagChip, TagChipPadding);
        AutomationProperties.SetName(chip, "#" + tag);
        chip.ContentTemplate = pinned
            ? PinnedChipSection.CreateContentTemplate(chip)
            : new FuncDataTemplate<object>((content, _) =>
            {
                // A presenter's explicit template also handles control content, including the focused editor.
                if (content is not string label)
                {
                    return content as Control;
                }

                var words = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTipRule.ShowWhenTrimmed(chip, words, label);
                return words;
            });
        chip.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty)
            {
                UpdateTagOpacity(chip);
            }
        };
        chip.Click += (_, _) =>
        {
            if (chip.Content is not TagRenameBox)
            {
                _ = listing.ChooseTag(tag);
            }
        };
        chip.ContextMenu = new TagManagementMenu(chip, listing, organising, () => listing.LiveTag(tag), heldKeys, paste,
            () => chip.IsEffectivelyVisible && chip.IsHitTestVisible);
        TakesOwnDrag(chip, tag);
        return chip;
    }

    /// <summary>A chip of the row, dressed by the take as its <paramref name="kind"/> of chip (<see cref="LookStyles"/>).</summary>
    private static Button Chip(object content, string kind, double padding)
    {
        var chip = new Button { Content = content, Height = 32, Padding = new Thickness(padding, 0), VerticalContentAlignment = VerticalAlignment.Center, Focusable = false };
        chip.Classes.Add(kind);
        return chip;
    }

    /// <summary>
    /// The chip takes the window's own drag: over it the drag is accepted as a copy and ringed; dropped, its items get
    /// <paramref name="tag"/>, or with none the favorite flag, set rather than toggled (G17). Nothing is imported and no
    /// use is recorded (G10, G11). Any other drag is left unhandled, for the window's drop target.
    /// </summary>
    private void TakesOwnDrag(Button chip, string? tag)
    {
        void Over(object? sender, DragEventArgs e)
        {
            if (ownDrag() is null)
            {
                return;
            }

            e.DragEffects = chip.IsEnabled && DropHits(chip, e) && e.DragEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            if (e.DragEffects != DragDropEffects.Copy)
            {
                EndRing(chip);
                return;
            }

            if (ringedChip != chip)
            {
                if (ringedChip is { } before)
                {
                    EndRing(before);
                }

                // The drag ring must not grow a tag past the space reserved for its target.
                widthBeforeRing = chip.Width;
                if (tag is not null && chip.DesiredSize.Width > 0)
                {
                    chip.Width = chip.DesiredSize.Width;
                }

                chip.BorderThickness = new Thickness(2);
                ring = chip.Bind(Button.BorderBrushProperty, chip.GetResourceObservable(LookKeys.AccentRing));
                ringedChip = chip;
            }
        }

        chip.AddHandler(DragDrop.DragEnterEvent, Over);
        chip.AddHandler(DragDrop.DragOverEvent, Over);
        chip.AddHandler(DragDrop.DragLeaveEvent, (_, _) => EndRing(chip));
        chip.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            EndRing(chip);
            if (ownDrag() is not { } drag)
            {
                return;
            }

            if (!DropHits(chip, e))
            {
                e.DragEffects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            drag.TakenByChip = true;
            e.Handled = true;
            e.DragEffects = chip.IsEnabled ? DragDropEffects.Copy : DragDropEffects.None;
            if (chip.IsEnabled)
            {
                _ = organising.DropOnChip(drag.Items, tag is null ? null : listing.LiveTag(tag)?.Tag ?? tag);
            }
        });
    }

    private static bool DropHits(Button chip, DragEventArgs e)
    {
        if (!chip.IsHitTestVisible)
        {
            return false;
        }

        var size = chip.Bounds.Size;
        return size.Width <= 0 || size.Height <= 0 || new Rect(size).Contains(e.GetPosition(chip));
    }

    private void EndRing(Button chip)
    {
        if (ringedChip != chip)
        {
            return;
        }

        ring?.Dispose();
        ring = null;
        ringedChip = null;
        if (chip.Classes.Contains(LookStyles.TagChip))
        {
            chip.Width = widthBeforeRing;
        }

        chip.ClearValue(Button.BorderBrushProperty);
        chip.ClearValue(Button.BorderThicknessProperty);
    }
}
