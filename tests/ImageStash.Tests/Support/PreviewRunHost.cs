using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;

namespace ImageStash.Tests.Support;

/// <summary>
/// Joins a real <see cref="ChipRow"/>, a real <see cref="Preview"/>, <see cref="PreviewStepping"/>,
/// <see cref="PreviewStepClicks"/>, <see cref="PreviewStepFromField"/>, <see cref="StashKeys"/> and
/// <see cref="Summon.RunEscape"/> over <see cref="ListedStash"/> off screen, so portable checks drive the window's own
/// entry points end to end (real focus and pixels stay in the desktop suite).
/// </summary>
public sealed class PreviewRunHost
{
    private readonly ListedStash listed;
    private readonly ItemMenu itemMenu;
    private KeyPlace place = KeyPlace.Grid;

    public PreviewRunHost(ListedStash listed)
    {
        this.listed = listed;
        itemMenu = new ItemMenu(listed.Listing, listed.Notices, listed.Handoff, listed.Organising, listed.Deletion,
            listed.Editing, listed.OpenWith, listed.Dialogs, TimeSpan.Zero);
        ChipRow = new ChipRow(listed.Listing, listed.Organising, () => null);
        Preview = new Preview(listed.Listing, listed.Handoff, listed.Organising, listed.Deletion, listed.Renaming,
            listed.Editing, itemMenu, listed.Notices, listed.Stash.Clock, listed.PasteTarget, _ => { }, new Border());
        Stepping = new PreviewStepping(listed.Listing, () => Preview.Item, item =>
        {
            Preview.Open(item);
            place = KeyPlace.Preview;
        });
        Preview.Steps = Stepping;
        Preview.Changed += Stepping.Observe;
        StepClicks = new PreviewStepClicks(Stepping, () => Preview.Item, () => Preview.ClosingAfterCommit, listed.Editing);
        StepFromField = new PreviewStepFromField(StepClicks, Preview.CommitDraft, () => ActiveField, RestoreField);
        Preview.StepButtons.Clicked += way => LastStep = StepFromField.Step(way);
        Preview.Changed += () => Preview.StepButtons.Show(StepClicks);
        listed.Listing.Changed += () => Preview.StepButtons.Show(StepClicks);
        NameField = Preview.GetVisualDescendants().OfType<NameField>().Single();
        NameBox = NameField.GetVisualDescendants().OfType<TextBox>().Single();
        TagBox = Preview.TagField.GetVisualDescendants().OfType<TextBox>().Single();
        Preview.TagField.Cancelled += () => place = KeyPlace.Preview;
        NameField.Cancelled += () => place = KeyPlace.Preview;
    }

    public ChipRow ChipRow { get; }

    public Preview Preview { get; }

    public PreviewStepping Stepping { get; }

    public PreviewStepClicks StepClicks { get; }

    public PreviewStepFromField StepFromField { get; }

    public NameField NameField { get; }

    public TextBox NameBox { get; }

    public TextBox TagBox { get; }

    /// <summary>The field currently active in the off-screen preview, tracked alongside <see cref="Place"/>.</summary>
    public PreviewField ActiveField =>
        Preview.EditingName ? PreviewField.Name
        : place == KeyPlace.PreviewTags ? PreviewField.Tags
        : PreviewField.None;

    /// <summary>Where keys are routed now, mirroring <see cref="StashWindow"/>'s focus place.</summary>
    public KeyPlace Place => place;

    /// <summary>The last field/button step started, so checks can await its commit and move.</summary>
    public Task LastStep { get; private set; } = Task.CompletedTask;

    /// <summary>The last <see cref="PreviewField"/> restored by a step.</summary>
    public PreviewField LastRestoredField { get; private set; }

    /// <summary>Whether Esc reached the flyout's hide step.</summary>
    public bool Hid { get; private set; }

    /// <summary>Opens the preview on <paramref name="item"/> and waits for its initial read.</summary>
    public async Task OpenPreview(StashItem item, bool editingName = false)
    {
        Preview.Open(item, editingName);
        place = editingName ? KeyPlace.PreviewName : KeyPlace.Preview;
        await Preview.Refresh();
    }

    /// <summary>Moves focus to the preview's tag box (<c>Ctrl+T</c>).</summary>
    public void FocusTagBox()
    {
        Preview.FocusTags();
        place = KeyPlace.PreviewTags;
    }

    /// <summary>Puts the preview's name in edit (F2).</summary>
    public void FocusNameField()
    {
        Preview.EditName();
        place = KeyPlace.PreviewName;
    }

    /// <summary>Routes <paramref name="key"/> through <see cref="StashKeys"/> and dispatches it as <see cref="StashWindow"/> does.</summary>
    public async Task<KeyAction> Press(Key key, KeyModifiers modifiers = KeyModifiers.None, bool pinned = false, string searchText = "")
    {
        var routed = StashKeys.Route(key, modifiers, place);
        var openPickers = OpenPickers();
        var action = openPickers.Count > 0 ? StashKeys.WithTagListOpen(key, modifiers, routed) : routed;
        switch (action)
        {
            case KeyAction.StepBack:
            case KeyAction.StepOn:
                var way = action == KeyAction.StepBack ? StepWay.Back : StepWay.On;
                var field = PreviewStepFromField.FieldFor(place);
                if (field != PreviewField.None || StepFromField.InFlight)
                {
                    LastStep = StepFromField.Step(way, field != PreviewField.None ? field : null);
                    await LastStep;
                }
                else
                {
                    Stepping.Step(way);
                }

                break;
            case KeyAction.AddTags when Preview.IsOpen:
                FocusTagBox();
                break;
            case KeyAction.Rename when Preview.IsOpen:
                FocusNameField();
                break;
            case KeyAction.Escape:
                RunEscape(pinned, searchText, openPickers);
                await listed.Listing.Settle();
                break;
            case KeyAction.None when place == KeyPlace.PreviewTags:
                TagBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = TagBox });
                break;
            case KeyAction.None when place == KeyPlace.PreviewName:
                NameBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = NameBox });
                break;
        }

        return action;
    }

    /// <summary>Clicks ‹ or › and awaits its turn.</summary>
    public async Task ClickStep(StepWay way)
    {
        LastStep = StepFromField.Step(way);
        await LastStep;
    }

    /// <summary>Disposes the off-screen preview cleanly.</summary>
    public Task LetGo() => Preview.LetGo();

    private void RestoreField(PreviewField field)
    {
        LastRestoredField = field;
        Preview.FocusField(field);
        place = field switch
        {
            PreviewField.Name => KeyPlace.PreviewName,
            PreviewField.Tags => KeyPlace.PreviewTags,
            _ => KeyPlace.Preview,
        };
    }

    private void RunEscape(bool pinned, string searchText, List<TagPicker> openPickers)
    {
        var tagFieldFocused = place == KeyPlace.PreviewTags;
        _ = Summon.RunEscape(
            listed.Listing,
            pinned,
            Preview.IsOpen,
            openPickers.Count > 0,
            () =>
            {
                foreach (var picker in openPickers)
                {
                    picker.Close();
                }
            },
            () =>
            {
                Preview.Dismiss();
                if (!Preview.IsOpen)
                {
                    place = KeyPlace.Grid;
                }
            },
            () => Hid = true,
            tagFieldFocused,
            tagFieldFocused ? Preview.TagField.CancelAsEscape : null,
            searchText);
    }

    private List<TagPicker> OpenPickers()
    {
        var list = new List<TagPicker>();
        if (ChipRow.Picker.IsOpen)
        {
            list.Add(ChipRow.Picker);
        }

        if (Preview.TagField.Picker.IsOpen)
        {
            list.Add(Preview.TagField.Picker);
        }

        return list;
    }
}
