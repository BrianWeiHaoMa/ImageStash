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

    public PreviewRunHost(ListedStash listed)
    {
        this.listed = listed;
        itemMenu = new ItemMenu(listed.Listing, listed.Notices, listed.Handoff, listed.Organising, listed.Deletion,
            listed.Editing, listed.OpenWith, listed.Dialogs, TimeSpan.Zero, listed.Settings);
        ChipRow = new ChipRow(listed.Listing, listed.Organising, () => null);
        Preview = new Preview(listed.Listing, listed.Handoff, listed.Organising, listed.Deletion, listed.Renaming,
            listed.Editing, itemMenu, listed.Notices, listed.Stash.Clock, listed.PasteTarget, _ => { }, new Border());
        Stepping = new PreviewStepping(listed.Listing, () => Preview.Item, item =>
        {
            Preview.OpenFromStep(item);
            SetPlace(KeyPlace.Preview);
        });
        Preview.Steps = Stepping;
        Preview.Changed += Stepping.Observe;
        Preview.Changed += () =>
        {
            listed.PreviewOpen = Preview.IsOpen;
            listed.PreviewItem = Preview.Item;
            if (!Preview.IsOpen && Place is KeyPlace.Preview or KeyPlace.PreviewName or KeyPlace.PreviewTags)
            {
                SetPlace(KeyPlace.Grid);
            }
        };
        listed.Import.FinishPreview = () => listed.Editing.IsOpen ? Task.CompletedTask : Preview.DismissWhenCommitted(commitDraft: true);
        listed.ClosePreview = Preview.Close;
        listed.SettlePreviewDraft = async followed =>
        {
            var settled = await Preview.SettleDraft(followed);
            // A refused draft back in its field has focus there.
            if (!settled.Succeeded && Preview.HoldsTypedText)
            {
                SetPlace(Preview.EditingName ? KeyPlace.PreviewName : KeyPlace.PreviewTags);
            }

            return settled;
        };
        listed.RenamePastedImage = item =>
        {
            Preview.Open(item, editingName: true, byPerson: false);
            SetPlace(KeyPlace.PreviewName);
        };
        StepClicks = new PreviewStepClicks(Stepping, () => Preview.Item, () => Preview.ClosingAfterCommit, listed.Editing,
            () => Preview.PendingCommit, () => Preview.StepSession, () => (listed.WindowShowing.IsShowing, listed.WindowShowing.HideEpoch));
        StepFromField = new PreviewStepFromField(StepClicks, Preview.CommitDraft, () => ActiveField, RestoreField);
        Preview.StepButtons.Clicked += way => LastStep = StepFromField.Step(way);
        Preview.Changed += () => Preview.StepButtons.Show(StepClicks);
        listed.Listing.Changed += () => Preview.StepButtons.Show(StepClicks);
        NameField = Preview.GetVisualDescendants().OfType<NameField>().Single();
        NameBox = NameField.GetVisualDescendants().OfType<TextBox>().Single();
        TagBox = Preview.TagField.GetVisualDescendants().OfType<TextBox>().Single();
        Preview.TagField.Cancelled += () => SetPlace(KeyPlace.Preview);
        NameField.Committed += _ => SetPlace(KeyPlace.Preview);
        NameField.Cancelled += () => SetPlace(KeyPlace.Preview);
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
        : Place == KeyPlace.PreviewTags ? PreviewField.Tags
        : PreviewField.None;

    /// <summary>Where keys are routed now, mirroring <see cref="StashWindow"/>'s focus place.</summary>
    public KeyPlace Place => listed.FocusedAt;

    /// <summary>Moves focus to <paramref name="next"/> on the shared <see cref="ListedStash.FocusedAt"/>.</summary>
    public void SetPlace(KeyPlace next) => listed.FocusedAt = next;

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
        SetPlace(editingName ? KeyPlace.PreviewName : KeyPlace.Preview);
        await Preview.Refresh();
    }

    /// <summary>Moves focus to the preview's tag box (<c>Ctrl+T</c>).</summary>
    public void FocusTagBox()
    {
        Preview.FocusTags();
        SetPlace(KeyPlace.PreviewTags);
    }

    /// <summary>Puts the preview's name in edit (F2).</summary>
    public void FocusNameField()
    {
        Preview.EditName();
        SetPlace(KeyPlace.PreviewName);
    }

    /// <summary>Routes <paramref name="key"/> through <see cref="StashKeys"/> and dispatches it as <see cref="StashWindow"/> does.</summary>
    public async Task<KeyAction> Press(Key key, KeyModifiers modifiers = KeyModifiers.None, bool pinned = false, string searchText = "")
    {
        var place = PendingQueryKeys.PlaceWhileFollowing(key, modifiers, Place, listed.Listing);
        var routed = StashKeys.Route(key, modifiers, place);
        if (PendingQueryKeys.RoutesOverlayThroughQueue(routed, place, listed.Listing))
        {
            return await listed.Press(key, modifiers, place);
        }

        var openPickers = OpenPickers();
        var action = openPickers.Count > 0 ? StashKeys.WithTagListOpen(key, modifiers, routed) : routed;
        switch (action)
        {
            case KeyAction.StepBack:
            case KeyAction.StepOn:
                var way = action == KeyAction.StepBack ? StepWay.Back : StepWay.On;
                var field = PreviewStepFromField.FieldFor(Place);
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
            case KeyAction.Paste:
                await listed.Paste.Paste();
                break;
            case KeyAction.UndoNotice:
                await listed.Notices.UndoNewest();
                break;
            case KeyAction.Handoff when Preview.IsOpen:
                await Preview.HandOver(null!, listed.PasteTarget.Current, new PasteHide(() => listed.PasteHidesFlyout, listed.Keys).ForEnterPress());
                break;
            case KeyAction.Escape:
                RunEscape(pinned, searchText, openPickers);
                await listed.Listing.Settle();
                break;
            case KeyAction.None when Place == KeyPlace.PreviewTags:
                TagBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = TagBox });
                break;
            case KeyAction.None when Place == KeyPlace.PreviewName:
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
        SetPlace(field switch
        {
            PreviewField.Name => KeyPlace.PreviewName,
            PreviewField.Tags => KeyPlace.PreviewTags,
            _ => KeyPlace.Preview,
        });
    }

    private void RunEscape(bool pinned, string searchText, List<TagPicker> openPickers)
    {
        var tagFieldFocused = Place == KeyPlace.PreviewTags;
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
                    SetPlace(KeyPlace.Grid);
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
