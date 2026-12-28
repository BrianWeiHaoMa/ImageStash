using Avalonia.Input;
using ImageStash.Capture;
using ImageStash.Editor;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Window;

namespace ImageStash.Tests.Support;

/// <summary>
/// An open test stash as the window shows it: its listing, its notices on the stash's clock, running while the window
/// shows as the window's rule tells them (shown unless the check says it hid), and the window's import,
/// paste (over a clipboard the check presets, on the stash's clock), Delete, organising entry and rename path over them;
/// and the notifications above the tray, on the same clock, with Stash clipboard image over that clipboard raising its
/// capture notification there; and Take a screenshot and Record a clip over a screen, a region selection and a frame
/// the check presets, a window whose hiding and showing are recorded, settings held in memory at their defaults, the
/// window's handoff over the same clipboard and, for a recording, the stages it told the tray recorded; the window's
/// editing, rendering its Saves with the renderer the check gives; the window's Open with…, over dialogs the check
/// answers, its once-a-second asking on a clock the check steps, and the item menu over all of it; Move…, over the
/// settings file beside the stash, the folder picker the check answers and turns of the UI thread the check may hold,
/// waiting for all of it; Export stash… and Import stash… beside it, over the same seams, the imported settings put in
/// effect as the app puts them, through four global shortcuts registered over a recording seam, a recording Start with
/// Windows seam and the themes given kept; with every failure the listing and the settings were told of kept.
/// </summary>
public sealed class ListedStash : IDisposable
{
    private readonly List<RecordingStage> trayRecording = [];
    private bool handedOn;
    private StashItem? previewItem;

    /// <param name="tray">The tray menu following these shortcuts, told what becomes unavailable, as the app wires it; none when null.</param>
    /// <param name="told">The notifications that a shortcut became unavailable, told and following as the app wires them; none when null.</param>
    /// <param name="held">Combinations another program already holds when the shortcuts start.</param>
    private ListedStash(TestStash stash, TimeProvider captureClock, ClipOpener? opener, TimeSpan? editRetry = null, TimeSpan? saveACopyRetry = null,
        Func<ListedStash, TrayMenu>? tray = null, Func<ListedStash, ShortcutNotifications>? told = null, IReadOnlyList<Shortcut>? held = null)
    {
        Stash = stash;
        Notices = Notices.InWindow(stash.Clock);
        // The window's rule telling its notices whether it shows; these checks stand for a window that shows, until told otherwise.
        WindowShowing = new WindowShowing(Notices);
        WindowShowing.Seen(visible: true, minimised: false);
        Settings = MovingStash.Keeper(stash, Failures);
        // Where a search looks is read from the settings the checks keep, as the app reads it (G32).
        Listing = new Listing(Failures.Add, () => Settings.Current.SearchLooksIn);
        Clipboard = new RecordingClipboard(stash.Clock);
        Notifications = new Notices(stash.Clock);
        Stacks = new NotificationStacks(Notifications);
        Handoff = new Handoff(Listing, Notices, Stacks, Clipboard, Target, stash.Clock, TestStash.ShortRetry, TestStash.ShortRetry);
        Import = new Import(Listing, Notices, Handoff, TestStash.ShortRetry);
        Paste = new ClipboardPaste(Listing, Notices, Import, Clipboard, stash.Clock, TestStash.ShortRetry);
        Deletion = new Deletion(Listing, Notices, Handoff);
        Organising = new Organising(Listing, Notices);
        FooterHints = new FooterHints(Listing, PasteTarget, Handoff, stash.Clock);
        Editing = new Editing(Listing, Notices, Handoff, (original, name, layers, format, work, retry) => Renderer(original, name, layers, format, work, retry), new ColorChoices(), editRetry ?? TestStash.ShortRetry);
        Renaming = new Renaming(Listing, Notices, Handoff, Editing.TrackItemChange);
        SelectionKeys = new PendingQueryKeys(Listing,
            () => (JustifiedRows.Of(Listing, GridViewport.Width, 96).Rows, GridViewport.Height), Editing,
            handleOutsideGrid: MoveOutsideGrid,
            fieldOwnsSelection: () => FieldOwnsSelection, importRunning: () => Import.Busy is not null);
        Import.FollowScopeChoices(SelectionKeys);
        // As the window: an import's result, at its end or its Show, closes the preview unless an edit covers it (G12, G26).
        Import.Finishing += () => PreviewOpen &= Editing.IsOpen;
        // As the window: a batch shown selected moves focus to the grid or opens a pasted image's name in edit (G12, G13, G7).
        Import.BatchShown += end =>
        {
            var place = StashKeys.PlaceOf(FocusedAt == KeyPlace.SearchBox, FocusedAt == KeyPlace.Field, PreviewOpen, onPreviewButton: false, Editing.IsOpen);
            ImportEnd.ApplyBatchShown(end, place,
                () =>
                {
                    FocusedAt = KeyPlace.Grid;
                    GridFocusRequests++;
                },
                item =>
                {
                    if (RenamePastedImage is { } open)
                    {
                        open(item);
                    }
                    else
                    {
                        PreviewItem = item;
                        PreviewOpen = true;
                        FocusedAt = KeyPlace.PreviewName;
                    }
                });
        };
        OpenWith = new OpenWith(Listing, Notifications, Editing, Handoff, Dialogs, OpenWithClock, action => action());
        ItemMenu = new ItemMenu(Listing, Notices, Handoff, Organising, Deletion, Editing, OpenWith, Dialogs, saveACopyRetry ?? TestStash.ShortRetry, Settings);
        PasteKey = new PasteKey(Paste, Editing);
        // The window's controls are not here: the preview and the "Tags of …" field are what a check says they are.
        TagKey = new TagKey(Listing, () => PreviewOpen, () =>
        {
            PreviewTagsFocused++;
            FocusedAt = KeyPlace.PreviewTags;
        }, () => TagFieldItems.Count > 0, items => TagFieldItems = items);
        PreviewStepping = new PreviewStepping(Listing, () => PreviewOpen ? PreviewItem : null, item =>
        {
            steppingPreview = true;
            try
            {
                PreviewItem = item;
            }
            finally
            {
                steppingPreview = false;
            }
        });
        PreviewStepClicks = new PreviewStepClicks(
            PreviewStepping,
            () => PreviewOpen ? PreviewItem : null,
            () => PreviewClosing,
            Editing,
            () => PreviewPendingCommit is { IsCompleted: false } pending ? pending : null,
            () => previewSession,
            () => (WindowShowing.IsShowing, WindowShowing.HideEpoch));
        CaptureNotification = new CaptureNotification(Stacks, Listing, Handoff, new NoWindowShown(), TestStash.ShortRetry, Editing.CloseRemovedItem, Editing.TrackItemChange, Target);
        ClosePreview = () => PreviewOpen = false;
        // The summon as the window's activation treats the target: its own showing keeps it, the tray's reads the window it gained focus from.
        _ = new NotificationOpening(CaptureNotification, PasteTarget, Target, (keepsTarget, stoodOn) =>
        {
            SummonedFromNotification?.Invoke(keepsTarget, stoodOn);
            if (keepsTarget)
            {
                PasteTarget.Keep();
            }
            else
            {
                PasteTarget.FromActivation(Target);
            }

            _ = Summon();
        }, Editing, () => ClosePreview(), follows => SettlePreviewDraft(follows));
        StashClipboardImage = new StashClipboardImage(Listing, Notifications, CaptureNotification, Clipboard, stash.Clock, TestStash.ShortRetry, TestStash.ShortRetry);
        Capture = new CaptureSession(Screen, Selection, Frame, opener ?? GifEncoder.Opener(TestStash.ShortRetry), captureClock, failure => Notifications.Raise(failure));
        ThumbnailSizing = new ThumbnailSizing(Settings);
        Hiding = new CaptureHiding(
            () =>
            {
                WindowSteps.Add("hide");
                return HidesAs;
            },
            hidden => WindowSteps.Add($"restore {hidden}"));
        // The window passes itself as the clipboard's owner; the recording seam has no use for one.
        Screenshot = new Screenshot(Listing, Notifications, CaptureNotification, Handoff, Capture, Settings, Hiding, null!, TestStash.ShortRetry);
        RecordClip = new RecordClip(Listing, Notifications, CaptureNotification, Handoff, Capture, Settings, Hiding, null!,
            recording =>
            {
                lock (trayRecording)
                {
                    trayRecording.Add(recording);
                }
            },
            TestStash.ShortRetry);
        Moving = new Moving(Listing, Notices, Settings, Dialogs, Handoff, folder =>
        {
            BeforeMovedStashOpens?.Invoke(folder);
            return Stash.OpenAt(folder);
        }, Turns.Next);
        Moving.WaitForWindow(Paste, Import, Handoff, Deletion, Renaming, Organising, Editing, ItemMenu, Notices);
        Listing.LetGoWhenWithdrawn(Editing.LetGo);
        Moving.WaitForTray(Screenshot, RecordClip, StashClipboardImage, CaptureNotification, OpenWith, Stacks);
        Transferring = new Transferring(Listing, Notices, Settings, Dialogs, stash.RecycleBin, Handoff, OpenWith, Moving, ApplyTravelling, stash.Clock, TestStash.ShortRetry);
        var menu = tray?.Invoke(this);
        var notifications = told?.Invoke(this);
        Shortcuts = new GlobalShortcuts(Settings,
            GlobalShortcuts.Bindings(() => ShortcutActsRun.Add(ShortcutAct.Open), () => ShortcutActsRun.Add(ShortcutAct.Screenshot), () => ShortcutActsRun.Add(ShortcutAct.Record), () => ShortcutActsRun.Add(ShortcutAct.StashClipboardImage)),
            ShortcutsSeam, problem =>
            {
                Unavailable.Add(problem);
                menu?.NameUnavailableShortcut(problem);
                notifications?.Tell(problem);
            }, action => action());
        menu?.Show(Shortcuts);
        notifications?.Follow(Shortcuts);
        foreach (var shortcut in held ?? [])
        {
            ShortcutsSeam.Refuse(shortcut, ShortcutRefusal.HeldByAnotherProgram);
        }

        Shortcuts.Start();
        RecordClip.FollowShortcuts(Shortcuts);
        WaysIn = new WaysInActs(
            () => WayInRunning = Paste.Paste(),
            () => WayInRunning = Screenshot.Take(),
            () => WayInRunning = RecordClip.StartOrStop(),
            () => WayInRunning = StashClipboardImage.Stash(),
            () => WayInRunning = Import.Pick(title => Dialogs.OpenFiles(null!, title, Import.PickerFilters), _ => { }));
    }

    /// <summary>The acts the empty stash's rows run, as the window and the app hand them: the paste, the captures, Stash clipboard image, the picker.</summary>
    public WaysInActs WaysIn { get; }

    /// <summary>The act the last click on one of the empty stash's rows started, for a check to await.</summary>
    public Task WayInRunning { get; private set; } = Task.CompletedTask;

    /// <summary>Export stash… and Import stash… over the same seams as Move…, the imported settings put in effect as the app puts them.</summary>
    public Transferring Transferring { get; }

    /// <summary>The four global shortcuts over <see cref="ShortcutsSeam"/>, registered from the settings at the start.</summary>
    public GlobalShortcuts Shortcuts { get; }

    public RecordingShortcuts ShortcutsSeam { get; } = new();

    /// <summary>Every shortcut told unavailable, as the tray's tooltip is told (G33).</summary>
    public List<ShortcutProblem> Unavailable { get; } = [];

    /// <summary>The acts a press of their global shortcut ran, in order.</summary>
    public List<ShortcutAct> ShortcutActsRun { get; } = [];

    /// <summary>The Run entry's seam, which the imported Start with Windows sets or clears.</summary>
    public RecordingStartWithWindows StartWithWindows { get; } = new();

    /// <summary>Every theme the app was given, in order.</summary>
    public List<Theme> Themes { get; } = [];

    /// <summary>What the Run entry is set to.</summary>
    public const string Executable = @"C:\Apps\ImageStash\ImageStash.Windows.exe";

    /// <summary>The Settings page over this window's settings, shortcuts, dialogs, Move… and transfers.</summary>
    public SettingsPage Page() =>
        new(Settings, new SettingsLoad(Settings.Current, null, AsSaved: true), Shortcuts, new TestLocations(Stash.Folder.Root, Stash.Outside("settings")),
            StartWithWindows, Dialogs, Moving, Transferring, ThumbnailSizing, Listing, Themes.Add, Executable, Notices);

    /// <summary>The Settings page with <paramref name="archive"/> chosen for Import stash… and offered for confirmation.</summary>
    public async Task<SettingsPage> Offered(string archive)
    {
        Dialogs.OpenFileAnswer = () => Task.FromResult<string?>(archive);
        var page = Page();
        var chosen = await page.Import(null!);
        Assert.IsTrue(chosen.Succeeded, chosen.Failure?.Sentence);
        Assert.IsNotNull(page.ImportOffer);
        return page;
    }

    /// <summary>Import stash… of <paramref name="archive"/>, offered and confirmed.</summary>
    public async Task<Outcome> ImportStash(string archive) => await (await Offered(archive)).ConfirmImport();

    private Outcome ApplyTravelling(Settings settings) => App.ApplyTravelling(settings, Themes.Add, Shortcuts, StartWithWindows, Executable);

    public TestStash Stash { get; }

    /// <summary>Move…, as the Settings page asks it, waiting for every part here as the window and the start register them.</summary>
    public Moving Moving { get; }

    /// <summary>What the check does to the folder a Move switched to before it is opened there, as another program might.</summary>
    public Action<string>? BeforeMovedStashOpens { get; set; }

    /// <summary>The UI thread's later turns, on which Move reads what it waits for: taken at once unless the check holds them.</summary>
    public UiTurns Turns { get; } = new();

    public List<Failure> Failures { get; } = [];

    public Notices Notices { get; }

    /// <summary>The window's rule telling <see cref="Notices"/> whether it shows, which a check tells when the window hid or showed.</summary>
    public WindowShowing WindowShowing { get; }

    /// <summary>The notifications above the tray, which Stash clipboard image raises.</summary>
    public Notices Notifications { get; }

    /// <summary>Which stack a notification stands in, the handoff's, the capture cards' and Move's wait's, as the app wires it.</summary>
    public NotificationStacks Stacks { get; }

    /// <summary>The capture notification's entry over those notifications; its card is drawn only by a window, which these checks never show.</summary>
    public CaptureNotification CaptureNotification { get; }

    public StashClipboardImage StashClipboardImage { get; }

    public Listing Listing { get; }

    public Import Import { get; }

    public RecordingClipboard Clipboard { get; }

    public ClipboardPaste Paste { get; }

    public Deletion Deletion { get; }

    public Organising Organising { get; }

    public Renaming Renaming { get; }

    public Editing Editing { get; }

    /// <summary>The dialogs the window opens: the Open-with dialog's answer is the check's.</summary>
    public RecordingDialogs Dialogs { get; } = new();

    /// <summary>The clock Open with…'s once-a-second asking runs on, which moves only when the check steps it.</summary>
    public SteppedClock OpenWithClock { get; } = new();

    /// <summary>The window's Open with…, watching every copy it opened the dialog on until the check ends.</summary>
    public OpenWith OpenWith { get; }

    /// <summary>The item menu, whose entries and the preview's ⋯ share one path for each action.</summary>
    public ItemMenu ItemMenu { get; }

    /// <summary>What the editor's Saves render with: the product's renderer, unless the check sets another.</summary>
    public FinishedPictureRenderer Renderer { get; set; } = FinishedPicture.Render;

    /// <summary>The window's handoff, whose copies a capture's copy waits behind.</summary>
    public Handoff Handoff { get; }

    /// <summary>The paste target's seam the handoff confirms, activates and pastes into.</summary>
    public RecordingTarget Target { get; } = new();

    /// <summary>Whether the paste's hide leaves the flyout hidden, as the window answers it: so, unless a check says the window stayed (pinned, or a dialog or a drag of its own up, G2).</summary>
    public bool PasteHidesFlyout { get; set; } = true;

    /// <summary>The paste target the footer names, set by a check as a press or an activation sets it; none until then.</summary>
    public PasteTargetHolder PasteTarget { get; } = new();

    /// <summary>The footer's words as the window draws them, over the listing, <see cref="PasteTarget"/> and the handoff's copies, on the stash's clock.</summary>
    public FooterHints FooterHints { get; }

    /// <summary>Enter with a paste target, as the window hands over: <paramref name="items"/> pasted into <see cref="RecordingTarget.Relay"/>.</summary>
    public Task<Outcome> PasteIntoTarget(IReadOnlyList<StashItem> items) => Handoff.Paste(null!, items, RecordingTarget.Relay, new PasteHide(() => PasteHidesFlyout, Keys));

    /// <summary>The keys the window holds down, as its key-downs and key-ups tell them; the paste waits for a held Enter.</summary>
    public PressOnce Keys { get; } = new();
    public PendingQueryKeys SelectionKeys { get; }
    internal (double Width, double Height) GridViewport { get; set; } = (100, 96);

    public Task<Outcome> DeleteSelection() => SelectionKeys.DeleteOnSelection(Deletion,
        selection => PreviewOpen && PreviewItem is { } shown ? DeletePreviewed(shown) : Deletion.Delete(selection.Items));

    /// <summary>As the preview's own Delete, which closes, as on any item gone from the stash, once nothing took its place.</summary>
    private async Task<Outcome> DeletePreviewed(StashItem deleted)
    {
        var outcome = await PreviewStepping.DeleteShown(deleted, item => Deletion.Delete([item]));
        PreviewOpen &= PreviewItem?.Id != deleted.Id || await Stash.Store!.Item(deleted.Id) is not { Succeeded: true, Value: null };
        return outcome;
    }

    /// <summary>Whether the "Tags of …" field, or the open preview's name or tag box, has the keys.</summary>
    private bool FieldOwnsSelection => TagFieldItems.Count > 0 || PreviewOpen && FocusedAt is KeyPlace.PreviewName or KeyPlace.PreviewTags;

    /// <summary>The window's movement behind a key that opened an overlay, <see cref="FocusedAt"/> and <see cref="TagFieldItems"/> in place of its fields.</summary>
    private bool MoveOutsideGrid(Direction direction, long input, bool extendSelection) =>
        QueuedPreviewStep.Take(direction, extendSelection, PreviewOpen, PreviewOpen || Editing.IsOpen || TagFieldItems.Count > 0,
            () => Editing.IsOpen || PreviewItem is { } shown && Editing.Occupies(shown.Id) || FieldOwnsSelection,
            PreviewStepping, item =>
            {
                PreviewItem = item;
                Listing.FocusForPreview(item.Id, input: input);
            });

    public Task<Outcome> ToggleFavoriteOfSelection() =>
        SelectionKeys.ToggleFavoriteOnSelection(Organising, selection => Organising.ToggleFavorite(selection.Items));

    /// <summary>Waits for an organising gesture raised on a control to finish, including its listing refresh.</summary>
    public async Task WaitForOrganising(Action gesture)
    {
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed()
        {
            if (!Organising.Changing)
            {
                answered.TrySetResult();
            }
        }

        Organising.Changed += Changed;
        try
        {
            gesture();
            await answered.Task;
        }
        finally
        {
            Organising.Changed -= Changed;
        }
    }

    public Task<Outcome> OpenSelectionForEdit() =>
        SelectionKeys.ActOnSelection(selection => Editing.OpenOnSelection(selection.Items));

    /// <summary><c>Ctrl+T</c>'s act, over <see cref="PreviewOpen"/> and <see cref="TagFieldItems"/> in place of the window's controls.</summary>
    public TagKey TagKey { get; }

    /// <summary>Whether the preview is open, as a check says; none of its controls is here.</summary>
    public bool PreviewOpen
    {
        get => previewOpen;
        set
        {
            if (previewOpen != value)
            {
                previewOpen = value;
                previewSession++;
            }
        }
    }

    /// <summary>
    /// The item the open preview shows, as a check opens it and as <see cref="PreviewStepping"/> moves it; setting it is
    /// the preview's change, which the window tells the steps.
    /// </summary>
    public StashItem? PreviewItem
    {
        get => previewItem;
        set
        {
            previewItem = value;
            if (!steppingPreview)
            {
                previewSession++;
            }

            PreviewStepping.Observe();
        }
    }

    /// <summary>A capture card's click closing the preview: <see cref="PreviewOpen"/> alone, or a real preview's own close (<see cref="PreviewRunHost"/>).</summary>
    public Action ClosePreview { get; set; }

    /// <summary>What a capture card's click commits of the preview first: nothing without a real preview (<see cref="PreviewRunHost"/>).</summary>
    public Func<Func<bool>, Task<Outcome>> SettlePreviewDraft { get; set; } = _ => Task.FromResult(Outcome.Done);

    /// <summary>An already-submitted name or tag commit still in flight, as a check sets it, which a step click waits for.</summary>
    public Task<Outcome>? PreviewPendingCommit { get; set; }

    private bool previewOpen;
    private long previewSession;
    private bool steppingPreview;

    /// <summary>The arrows' act in the preview, over <see cref="PreviewOpen"/> and <see cref="PreviewItem"/> in place of the preview control.</summary>
    public PreviewStepping PreviewStepping { get; }

    /// <summary><c>Ctrl+V</c>'s act, over <see cref="LayerTextCaret"/> in place of the window's focus.</summary>
    public PasteKey PasteKey { get; }

    /// <summary>The layer's open text the caret is in, as a check says, in place of the window's focus; null: the caret is elsewhere.</summary>
    public IOpenLayerText? LayerTextCaret { get; set; }

    /// <summary>The ‹ and › clicks' act, over <see cref="PreviewItem"/> and <see cref="PreviewClosing"/> in place of the preview control.</summary>
    public PreviewStepClicks PreviewStepClicks { get; }

    /// <summary>Whether a close asked while the preview's commit is in flight waits for its answer, as a check says (Esc then).</summary>
    public bool PreviewClosing { get; set; }

    /// <summary>How many times focus was sent to the preview's tag box.</summary>
    public int PreviewTagsFocused { get; private set; }

    /// <summary>The items the "Tags of …" field is open on, none while closed: opened by <see cref="TagKey"/>, closed by the check as Esc or focus leaving closes it.</summary>
    public IReadOnlyList<StashItem> TagFieldItems { get; set; } = [];

    /// <summary>Where keyboard focus stands among the box, the grid and another field, for an act that moves it; the box, as after a summon (G1).</summary>
    public KeyPlace FocusedAt { get; set; } = KeyPlace.SearchBox;

    /// <summary>How often the window was asked to move focus to the grid, as Tab would (G12).</summary>
    public int GridFocusRequests { get; private set; }

    /// <summary>Opens a real preview with the pasted image's name in edit when attached (<see cref="PreviewRunHost"/>).</summary>
    public Action<StashItem>? RenamePastedImage { get; set; }

    /// <summary>
    /// A key pressed at <paramref name="place"/> as the window takes it: routed by <see cref="StashKeys.Route"/>, held to
    /// one act per press by <see cref="Keys"/>, and its action's act run as the window's case runs it (Enter's handoff
    /// into the target <see cref="PasteTarget"/> names as it is pressed, the preview's item while it is open, else the
    /// selection once the matches have arrived, the paste waiting for Enter to be let go; Del and
    /// <c>Ctrl+D</c> as they run with no preview open, the arrows' steps over <see cref="PreviewItem"/>, <c>Ctrl+E</c> on the
    /// preview's item while it is open, Space opening <see cref="PreviewOpen"/> on the focused item or closing it,
    /// <c>Ctrl+V</c> into <see cref="LayerTextCaret"/> or, without one, as from a place
    /// with no field taking words); the action is returned. Let go with <see cref="PressOnce.Released"/> on <see cref="Keys"/>.
    /// </summary>
    public async Task<KeyAction> Press(Key key, KeyModifiers modifiers, KeyPlace place)
    {
        place = PendingQueryKeys.PlaceWhileFollowing(key, modifiers, place, Listing);
        var action = Keys.Acting(key, StashKeys.Route(key, modifiers, place, boxHasText: Listing.Query.Length > 0));
        if (StashKeys.ScopeChoice(action) is { } scope)
        {
            await SelectionKeys.ChooseScope(scope, () => !PreviewOpen && !Editing.IsOpen && TagFieldItems.Count == 0);
            return action;
        }

        if (StashKeys.Direction(action) is { } direction)
        {
            await SelectionKeys.Move(direction, extendSelection: StashKeys.ExtendsRange(action));
            return action;
        }

        var routeThroughQueue = place is KeyPlace.Grid or KeyPlace.SearchBox
            || PendingQueryKeys.RoutesOverlayThroughQueue(action, place, Listing);

        switch (action)
        {
            case KeyAction.Handoff:
                var target = PasteTarget.Current;
                var hide = new PasteHide(() => PasteHidesFlyout, Keys).ForEnterPress();
                if (!routeThroughQueue && PreviewOpen && PreviewItem is { } shown)
                {
                    await Handoff.HandOver(null!, [shown], target, hide);
                    break;
                }

                await SelectionKeys.HandOverOnSelection(Handoff, target,
                    selection => PreviewOpen && PreviewItem is { } current
                        ? Handoff.HandOver(null!, [current], target, hide)
                        : Handoff.HandOver(null!, selection.Items, target, hide));
                break;
            case KeyAction.Copy:
                if (!routeThroughQueue && PreviewOpen && PreviewItem is { } previewCopy)
                {
                    await Handoff.Copy(null!, [previewCopy]);
                    break;
                }

                await SelectionKeys.CopyOnSelection(Handoff,
                    selection => PreviewOpen && PreviewItem is { } current
                        ? Handoff.Copy(null!, [current])
                        : Handoff.Copy(null!, selection.Items));
                break;
            case KeyAction.Edit:
                if (PreviewOpen && PreviewItem is { } previewItem)
                {
                    await Editing.Open(previewItem, EditOrigin.Preview);
                }
                else
                {
                    await OpenSelectionForEdit();
                }

                break;
            case KeyAction.Paste:
                await PasteKey.Press(LayerTextCaret, intoField: null);
                break;
            case KeyAction.UndoNotice:
                await Notices.UndoNewest();
                break;
            case KeyAction.Delete when !PreviewOpen || PendingQueryKeys.RoutesOverlayThroughQueue(action, place, Listing):
                await DeleteSelection();
                break;
            case KeyAction.Delete when PreviewItem is { } deleted:
                await DeletePreviewed(deleted);
                break;
            case KeyAction.ToggleFavorite when !PreviewOpen:
                await ToggleFavoriteOfSelection();
                break;
            case KeyAction.AddTags:
                if (PreviewOpen)
                {
                    TagKey.Press();
                }
                else
                {
                    await SelectionKeys.WithSelection(selection => TagKey.PressOnSelection(selection.Items));
                }

                break;
            case KeyAction.StepBack:
            case KeyAction.StepOn:
                var stepWay = action == KeyAction.StepBack ? StepWay.Back : StepWay.On;
                if (!PreviewStepClicks.Idle)
                {
                    await PreviewStepClicks.Click(stepWay, () => null);
                }
                else
                {
                    PreviewStepping.Step(stepWay);
                }

                break;
            case KeyAction.TogglePreview when PreviewOpen:
                PreviewOpen = false;
                break;
            case KeyAction.TogglePreview:
            case KeyAction.Rename:
                await SelectionKeys.WithSelection(selection =>
                {
                    if (selection.Focused is { } focused)
                    {
                        PreviewOpen = true;
                        PreviewItem = focused;
                        FocusedAt = action == KeyAction.Rename ? KeyPlace.PreviewName : KeyPlace.Preview;
                        Listing.FocusForPreview(focused.Id, input: selection.Input);
                    }
                });
                break;
        }

        return action;
    }

    /// <summary>A summon as the window makes it, the hidden flyout shown afresh, or with <paramref name="pinned"/> the pinned window brought forward (G1).</summary>
    public Task Summon(bool pinned = false)
    {
        var summoned = Listing.Summoned(flyout: !pinned);
        OpenWith.CheckOnSummon();
        return summoned;
    }

    /// <summary>A card's opening summoned the window: whether it keeps the target, and the display the card stood on (<see cref="PlacedNotifications"/>).</summary>
    public event Action<bool, Display?>? SummonedFromNotification;

    public RecordingScreen Screen { get; } = new();

    /// <summary>The overlay's stand-in: the region the user drags, or a cancel.</summary>
    public PresetRegionSelection Selection { get; } = new();

    /// <summary>The recording's frame and bar, which these checks never show.</summary>
    public PresetRecordingFrame Frame { get; } = new();

    public CaptureSession Capture { get; }

    /// <summary>The settings in effect, over a settings file beside the stash (<see cref="MovingStash.Keeper"/>).</summary>
    public SettingsKeeper Settings { get; }

    /// <summary>The grid's thumbnail size over <see cref="Settings"/>, as the stash window holds it.</summary>
    public ThumbnailSizing ThumbnailSizing { get; }

    /// <summary>What the window's hide answers it did: the flyout hidden, unless a check says otherwise.</summary>
    public CaptureHide HidesAs { get; set; } = CaptureHide.Flyout;

    /// <summary>The window's hides and restores, in order: "hide", then "restore Flyout" or "restore Pinned".</summary>
    public List<string> WindowSteps { get; } = [];

    public CaptureHiding Hiding { get; }

    public Screenshot Screenshot { get; }

    public RecordClip RecordClip { get; }

    /// <summary>The clock the captures run on when the check steps it (<see cref="OpenRecording"/>); null otherwise.</summary>
    public SteppedClock? Stepped { get; private init; }

    /// <summary>What the act told the tray at each change of the recording's stage, in order: Start recording while waiting, the red dot and Stop recording while sampling.</summary>
    public List<RecordingStage> TrayRecording
    {
        get
        {
            lock (trayRecording)
            {
                return trayRecording.ToList();
            }
        }
    }

    /// <param name="storeRetry">How long the store retries a held file: <see cref="TestStash.ShortRetry"/> unless a check outlasts a hold of its own.</param>
    /// <param name="editRetry">How long Edit's open retries a held original: <see cref="TestStash.ShortRetry"/> unless a check holds one open for longer.</param>
    /// <param name="saveACopyRetry">How long Save a copy… retries a held file, as <paramref name="editRetry"/>.</param>
    public static async Task<ListedStash> Open(TimeSpan? storeRetry = null, TimeSpan? editRetry = null, TimeSpan? saveACopyRetry = null)
    {
        var stash = new TestStash { Retry = storeRetry ?? TestStash.ShortRetry };
        var listed = new ListedStash(stash, stash.Clock, opener: null, editRetry, saveACopyRetry);
        await listed.OpenStash();
        return listed;
    }

    /// <summary>
    /// Opens it as <see cref="Open(TimeSpan?, TimeSpan?)"/> does, both clocks reading local time five and a half hours ahead, with the
    /// captures on a clock the check steps, from 2026-10-20 12:00 UTC, so a recording runs with exact times; the clip
    /// written by Media's GIF encoder unless <paramref name="opener"/> gives another; the store retrying a held file for
    /// <paramref name="storeRetry"/>, <see cref="TestStash.ShortRetry"/> unless a check outlasts a hold of its own.
    /// </summary>
    public static async Task<ListedStash> OpenRecording(ClipOpener? opener = null, TimeSpan? storeRetry = null)
    {
        var stash = new TestStash { Retry = storeRetry ?? TestStash.ShortRetry };
        stash.Clock.Zone = SetClock.Ahead;
        var clock = new SteppedClock { Zone = SetClock.Ahead };
        var listed = new ListedStash(stash, clock, opener) { Stepped = clock };
        await listed.OpenStash();
        return listed;
    }

    /// <summary>Until the frame shows the released region waiting to be recorded.</summary>
    public Task WhileWaiting() => Handing.Eventually(() => Frame.Calls.Contains("show") && Capture.RecordingWaiting);

    /// <summary>Until the frame shows its recording look and the recording samples.</summary>
    public Task WhileSampling() => Handing.Eventually(() => Frame.Calls.Contains("record") && Capture.RecordingSampling);

    /// <summary>Until the region waits, then Record pressed on the bar, then until the recording samples.</summary>
    public async Task RecordFromTheWait()
    {
        await WhileWaiting();
        Frame.PressRecord();
        await WhileSampling();
    }

    /// <summary>Each tick of the recording the frame was given the readings of, up to <paramref name="untilMs"/>, the first at once, each frame written before the next.</summary>
    public void StepRecording(long untilMs) => SteppedRecorder.StepKeepingUp(Stepped!, (Recorder)Frame.Readings!, untilMs);

    private async Task OpenStash()
    {
        await Stash.OpenCleanly();
        await Listing.StashOpened(Stash.Store!);
    }

    /// <summary>
    /// Opens it as <see cref="Open(TimeSpan?, TimeSpan?, TimeSpan?)"/> does, with the tray menu <paramref name="tray"/> makes
    /// and the notifications <paramref name="told"/> makes following its shortcuts, and <paramref name="held"/> another
    /// program's from before the shortcuts start.
    /// </summary>
    public static async Task<ListedStash> OpenWithTray(Func<ListedStash, TrayMenu> tray, Func<ListedStash, ShortcutNotifications> told, IReadOnlyList<Shortcut> held,
        ClipOpener? opener = null, SteppedClock? captureClock = null)
    {
        var stash = new TestStash { Retry = TestStash.ShortRetry };
        var listed = new ListedStash(stash, (TimeProvider?)captureClock ?? stash.Clock, opener: opener, tray: tray, told: told, held: held) { Stepped = captureClock };
        await listed.OpenStash();
        return listed;
    }

    /// <summary>Opens it as <see cref="Open(TimeSpan?, TimeSpan?)"/> does, its clock reading local time in <paramref name="zone"/>.</summary>
    public static async Task<ListedStash> Open(TimeZoneInfo zone)
    {
        var listed = await Open();
        listed.Stash.Clock.Zone = zone;
        return listed;
    }

    /// <summary>
    /// Ends this window as the process ending ends it (its Open with… let go, the store closed), does
    /// <paramref name="whileClosed"/> to the folder as another program would, and starts again over the same folder as
    /// the app starts: a fresh window over the settings file as it reads then, an import's record finished first, the
    /// settings it brought put in effect, and, unless the record still stands, its listing told of the store the start
    /// opened, after <paramref name="beforeListed"/>; while it stands, the listing names the import unfinished and
    /// nothing opens. With <paramref name="mustOpen"/>, the stash must open. The new one owns the folder from then on;
    /// disposing this one leaves it.
    /// </summary>
    public async Task<ListedStash> Restart(Action<TestStash>? whileClosed = null, Action<TestStash>? beforeListed = null, bool mustOpen = true)
    {
        OpenWith.Dispose();
        Settings.Flush().GetAwaiter().GetResult();
        Stash.Close();
        handedOn = true;
        whileClosed?.Invoke(Stash);
        var started = new ListedStash(Stash, Stash.Clock, opener: null);
        var applied = TravellingSettings.Of(started.Settings.Current);
        started.StartFailures.AddRange(await StashImport.FinishAtStart(started.Settings, Stash.RecycleBin, Stash.Folder.Root, Stash.Retry, Stash.OpenWithRoot));
        StartOpening.ApplyFinishedImport(applied, started.Settings.Current, started.ApplyTravelling);
        if (started.Settings.Current.ImportPending is not null)
        {
            Assert.IsFalse(mustOpen, "an import's record still stands: " + string.Join("; ", started.StartFailures));
            started.Listing.StashFailed(new Failure(StashImport.FinishAction, System.IO.Path.GetFileName(Stash.Folder.Root), TransferReasons.Unfinished));
            return started;
        }

        var opening = await Stash.Open();
        if (opening.Store is null)
        {
            Assert.IsFalse(mustOpen, string.Join("; ", opening.Failures));
            started.Listing.StashFailed(opening.Failures[0]);
            return started;
        }

        beforeListed?.Invoke(Stash);
        await started.Listing.StashOpened(opening.Store);
        return started;
    }

    /// <summary>What finishing an import's record at the last <see cref="Restart"/> named.</summary>
    public List<Failure> StartFailures { get; } = [];

    /// <summary>The uses the stash has recorded, read between the store's calls.</summary>
    public long Uses() => Stash.SqlQueryWhileOpen("SELECT COUNT(*) FROM uses", row => row.GetInt64(0)).Single();

    /// <summary>The chips <paramref name="listing"/> shows, each as its tag and the items carrying it, in the row's order.</summary>
    public static List<(string, int)> Chips(Listing listing) => listing.Chips.Select(chip => (chip.Tag, chip.Items)).ToList();

    /// <summary>
    /// Closes the stash, does <paramref name="whileClosed"/> to its folder as a second program or a kill would, and
    /// opens it again as start does, the listing showing it; returns what the opening named.
    /// </summary>
    public async Task<StoreOpening> Reopen(Action<TestStash>? whileClosed = null)
    {
        Stash.Close();
        whileClosed?.Invoke(Stash);
        var opening = await Stash.Open();
        Assert.IsNotNull(opening.Store, string.Join("; ", opening.Failures));
        await Listing.StashOpened(opening.Store);
        return opening;
    }

    public static DroppedItem File(string path) => new(System.IO.Path.GetFileName(path), path, null, IsFolder: false);

    public static DropContents Contents(IReadOnlyList<string> paths) => new(paths.Select(File).ToList(), false, false, []);

    public void Dispose()
    {
        OpenWith.Dispose();
        // A change a check made just before it ended is still being written beside the stash, which would hold the file the
        // scratch folder's deletion meets.
        Settings.Flush().GetAwaiter().GetResult();
        if (!handedOn)
        {
            Stash.Dispose();
        }
    }
}

/// <summary>Quiet windows for the portable checks, which show no window: asked to show or activate one, they fail the check.</summary>
public sealed class NoWindowShown : IQuietWindows
{
    public void ShowWithoutActivating(Avalonia.Controls.Window window) => throw new NotSupportedException("The portable checks show no window.");

    public Outcome ShowOnly(Avalonia.Controls.Window window, IReadOnlyList<Avalonia.PixelRect> parts) => throw new NotSupportedException("The portable checks show no window.");

    public Outcome<IDisposable> TakeActivation(Avalonia.Controls.Window window) => throw new NotSupportedException("The portable checks show no window.");

    public bool BringToFront(Avalonia.Controls.Window window) => throw new NotSupportedException("The portable checks show no window.");

    public void RoundCorners(Avalonia.Controls.Window window) => throw new NotSupportedException("The portable checks show no window.");

    public Avalonia.PixelRect? TrayIconRectangle() => null;

    public Avalonia.PixelPoint? PointerPosition() => null;

    public bool PrimaryButtonHeld() => false;

    public bool AnimationEffectsShown() => true;

    public Avalonia.PixelRect? FrontWindowRectangle() => null;
}

/// <summary>
/// The UI thread's later turns for the portable checks, which have no UI thread: each is taken a moment later, as a
/// posting runs after the stretch that posted it, and what runs on it until its first wait runs under one lock with what
/// the check does through <see cref="Act{T}"/>, so the two never interleave, as on a UI thread; while the check holds the
/// turns, none is taken until it lets them go.
/// </summary>
public sealed class UiTurns
{
    private readonly object gate = new();
    private readonly object turn = new();
    private TaskCompletionSource? held;

    public Task Next()
    {
        Task? waitFor;
        lock (gate)
        {
            waitFor = held?.Task;
        }

        // Its continuation runs inline as it completes, inside the turn's lock.
        var taken = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            await Task.Delay(1);
            if (waitFor is not null)
            {
                await waitFor;
            }

            lock (turn)
            {
                taken.SetResult();
            }
        });
        return taken.Task;
    }

    /// <summary>Does <paramref name="act"/>'s synchronous stretch as one turn of the UI thread would, never beside a turn Move takes.</summary>
    public T Act<T>(Func<T> act)
    {
        lock (turn)
        {
            return act();
        }
    }

    /// <summary>Does <paramref name="act"/> as one turn of the UI thread would, never beside a turn Move takes.</summary>
    public void Act(Action act)
    {
        lock (turn)
        {
            act();
        }
    }

    public void Hold()
    {
        lock (gate)
        {
            held ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public void Release()
    {
        TaskCompletionSource? letGo;
        lock (gate)
        {
            (letGo, held) = (held, null);
        }

        letGo?.TrySetResult();
    }
}
