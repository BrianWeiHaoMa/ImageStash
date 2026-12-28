using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ImageStash.Editor;
using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>
/// The one stash window (F4) in its two states: the flyout, with no title bar, which hides on Esc with nothing to clear
/// and on losing focus to another app; and the pinned window, with a title bar, resizing and a taskbar button, which
/// stays. Both show the same content and answer the same keys (G2): pinning changes the chrome, the hide rules and the
/// size, nothing else. It is created at start and kept hidden, never closed, and shown and placed only by its summon,
/// so a summon only shows it (G1); Close unpins and hides it and never exits ImageStash (G2, G3). The preview and the
/// editor are overlays inside it (F4).
/// </summary>
public sealed partial class StashWindow : Avalonia.Controls.Window
{
    private const long ThumbnailBytes = 96L * 1024 * 1024;

    private readonly Listing listing;
    private readonly Notices notices;
    private readonly SettingsKeeper settings;
    // Whether an act's shortcut is unavailable, as the shortcuts followed judge it; none until they are.
    private Func<ShortcutAct, bool> unavailable = _ => false;
    private readonly IQuietWindows quietWindows;
    private readonly ITarget targets;
    private readonly IDialogsAndExplorer dialogs;
    private readonly IClipboardAndDrops drops;
    private readonly PasteTargetHolder pasteTarget = new();
    private readonly Import import;
    private readonly Handoff handoff;
    private readonly Deletion deletion;
    private readonly Renaming renaming;
    private readonly Organising organising;
    private readonly ClipboardPaste paste;
    private readonly PasteKey pasteKey;
    private readonly PressOnce heldKeys = new();
    private readonly SummonSelection summonSelection = new();
    private readonly ItemMenu itemMenu;
    private readonly TagFieldOverlay tagField;
    private readonly Preview preview;
    private readonly Editing editing;
    private readonly OpenWith openWith;
    private readonly WindowBusy busy;
    private readonly EditorOverlay editor;
    private readonly Thumbnails<Bitmap> thumbnails;
    private readonly TextBox search;
    private readonly WindowPin pin = new();
    private readonly Decorator headPinSlot = new();
    private readonly Grid head;
    private readonly WindowChrome chrome;
    private readonly ChipRow scopes;
    private readonly ScrollViewer scroller;
    private readonly ThumbnailGrid grid;
    private readonly PendingQueryKeys keys;
    private readonly TagKey tagKey;
    private readonly PreviewStepping previewSteps;
    private readonly PreviewStepFromField previewStepFromField;
    private readonly WindowShowing windowShowing;
    private readonly WindowStatus status;
    private readonly FooterHints footerHints;
    private readonly SizeWheel sizeWheel = new();

    /// <summary>The drag out of the window in progress, or null; a chip it is dropped on takes it (G17).</summary>
    private OwnDrag? ownDrag;
    // Set when a quiet sign-in start loaded a remembered pinned state so the run's first summon opens pinned (G2, G3).
    private bool pinnedAtNextSummon;
    private bool rememberedPinnedConsumed;
    private bool summoned;
    private readonly WindowActivation activation;

    public StashWindow(Listing listing, Notices notices, SettingsKeeper settings, Import import, Handoff handoff, Editing editing, OpenWith openWith, Moving moving, Transferring transferring, PlatformSeams seams)
    {
        this.listing = listing;
        this.editing = editing;
        this.openWith = openWith;
        this.notices = notices;
        this.settings = settings;
        this.import = import;
        this.handoff = handoff;
        quietWindows = seams.QuietWindows;
        targets = seams.Target;
        dialogs = seams.DialogsAndExplorer;
        drops = seams.ClipboardAndDrops;
        deletion = new Deletion(listing, notices, handoff);
        renaming = new Renaming(listing, notices, handoff, editing.TrackItemChange);
        organising = new Organising(listing, notices);
        paste = new ClipboardPaste(listing, notices, import, drops, notices.Clock, HeldClipboard.Retry);
        pasteKey = new PasteKey(paste, editing);
        itemMenu = new ItemMenu(listing, notices, handoff, organising, deletion, editing, openWith, dialogs, HeldFileRetry.Duration, settings);
        busy = new WindowBusy(paste, import, handoff, deletion, renaming, editing, moving, transferring);
        // What a Move waits for in this window (State: Move); the wait itself is Moving's.
        moving.WaitForWindow(paste, import, handoff, deletion, renaming, organising, editing, itemMenu, notices);
        Title = "ImageStash";
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        search = WindowLayout.SearchBox();
        pin.MoveTo(headPinSlot);
        chrome = new WindowChrome(this, settings, pin, quietWindows, seams.Screen.Displays);
        seams.BorderDrag.StopAtMinimum(this);
        head = WindowLayout.Head(search, WindowLayout.SettingsButton(() => SettingsRequested?.Invoke()), AddMenu.Button(settings, act => unavailable(act), paste, ImportFiles, () => ScreenshotRequested?.Invoke(), () => RecordRequested?.Invoke(), heldKeys), headPinSlot);

        scopes = new ChipRow(listing, organising, () => ownDrag, heldKeys, paste)
        { Margin = new Thickness(10, 4, 10, 8) };

        thumbnails = new Thumbnails<Bitmap>(
            ThumbnailBytes,
            Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            HeldFileRetry.Duration,
            FrameBitmap.Of,
            action => Dispatcher.UIThread.Post(action),
            bitmap => bitmap.Dispose(),
            failure => notices.Raise(failure));
        ThumbnailSizing = new ThumbnailSizing(settings);
        grid = new ThumbnailGrid(listing, thumbnails, () => ThumbnailSizing.Current) { Margin = new Thickness(10, 4, 10, 10) };
        // A size stepped here or chosen on the Settings page: the grid lays its rows out again at it (G6, G32).
        ThumbnailSizing.Changed += () =>
        {
            thumbnails.UseSize(ThumbnailSizing.Current);
            grid.StopPlayback();
            grid.InvalidateMeasure();
            grid.InvalidateVisual();
        };
        scroller = WindowLayout.GridScroller(grid);
        var dropTarget = new DropTarget(this, drops, import, () => DragInProgress, () => listing.ImportTags);
        tagField = new TagFieldOverlay(listing, organising, notices, heldKeys, paste);
        preview = new Preview(listing, handoff, organising, deletion, renaming, editing, itemMenu, notices, notices.Clock, pasteTarget, DialogShown, grid, heldKeys, paste);
        keys = new PendingQueryKeys(listing, grid.ReadNavigationLayout, editing, HandleMovementOutsideGrid,
            () => TagFieldTakingKeys is not null || preview.EditingName, () => import.Busy is not null);
        import.FollowScopeChoices(keys);
        // Esc in the field gives focus back to where Ctrl+T was pressed, the box or the grid (G7).
        tagKey = new TagKey(listing, () => preview.IsOpen, preview.FocusTags, () => tagField.IsVisible, items => tagField.Open(items, FocusManager?.GetFocusedElement() ?? grid));
        previewSteps = new PreviewStepping(listing, () => preview.Item, preview.OpenFromStep);
        preview.Steps = previewSteps;
        editor = new EditorOverlay(failure => notices.Raise(failure), seams.Fonts);
        footerHints = new FooterHints(listing, pasteTarget, handoff, notices.Clock);
        // The empty stash's rows run the acts its keys, the + menu and the tray menu run (G2, G12 to G15).
        var waysIn = new WaysInActs(() => _ = paste.Paste(), () => ScreenshotRequested?.Invoke(), () => RecordRequested?.Invoke(), () => StashClipboardImageRequested?.Invoke(), ImportFiles);
        status = new WindowStatus(listing, notices, settings, footerHints, scroller, () => preview.IsOpen || editing.IsOpen, clearSearch: null, waysIn,
            quietWindows.AnimationEffectsShown);
        // A row's height bounds how tall the notices over the grid may stand, whether or not the rows' bounds change.
        ThumbnailSizing.Changed += status.GridRoom.Follow;
        var body = new Panel { Children = { scroller, status.StateView } };
        // Above the preview too, so a failure is still named and a drop still taken while it is open (G35, G11); the drop
        // card above the notices, so an earlier batch's notices never hide what the next drop will add.
        var overBody = new Panel { Children = { status.NoticeArea, tagField, dropTarget.Card } };
        Content = WindowLayout.Rows(head, scopes, body, status.Footer, preview, editor, overBody, chrome.Edge);
        preview.Changed += Cover;
        preview.Changed += previewSteps.Observe;
        // The notices' clock and queued preview steps follow window visibility and minimise transitions (G16, G19).
        windowShowing = new WindowShowing(notices, status.NoticesShowing);
        // The preview's ‹ and › and PageUp/PageDown from inside its fields commit first and keep focus in the field (G19).
        var stepClicks = new PreviewStepClicks(previewSteps, () => preview.Item, () => preview.ClosingAfterCommit, editing,
            () => preview.PendingCommit, () => preview.StepSession, () => (windowShowing.IsShowing, windowShowing.HideEpoch));
        previewStepFromField = new PreviewStepFromField(stepClicks, preview.CommitDraft, () => preview.ActiveField, preview.FocusField);
        preview.StepButtons.Clicked += way => _ = previewStepFromField.Step(way);
        preview.Changed += () => preview.StepButtons.Show(stepClicks);
        listing.Changed += () => preview.StepButtons.Show(stepClicks);

        // Before Wire: its handlers of the window's activation, deactivation and Close come first.
        activation = new WindowActivation(this, chrome, editing, preview, pasteTarget, seams.Target, heldKeys, () => DialogUp, () => DragInProgress,
            quietWindows.PrimaryButtonHeld, quietWindows.PointerPosition, BringForwardAndFocus, () => dropTarget.DragOver, LocalClock.Instance);
        dropTarget.Dropped += activation.DropTaken;
        activation.Hidden += flyout => _ = handoff.WindowHidden(flyout);
        CaptureHiding = new CaptureReturn(this, chrome, activation, seams.Target, seams.WindowOrder, () => DialogUp, () => DragInProgress, FocusContent).Hiding;
        chrome.Apply(pinnedNow: false);
        Wire();
        WireEditor(Cover);
        status.ShowHints();
        status.ShowListing();
    }

    /// <summary>Set while a dialog the window opened is up, so losing focus to it does not hide the flyout (G2).</summary>
    public bool DialogUp { get; set; }

    // Two can be up at once (Open with… asked again while its first copy is still being made): the flag stays until the last closes (G2).
    private int dialogsUp;

    /// <summary>A dialog the window opened up, or closed: once the last has closed, the flyout judges again where focus went, which may be the program it started (G2).</summary>
    private void DialogShown(bool up)
    {
        dialogsUp += up ? 1 : -1;
        DialogUp = dialogsUp > 0;
        if (!DialogUp)
        {
            activation.FocusMayHaveLeft();
        }
    }

    /// <summary>Set while a drag the window started is in progress, so losing focus meanwhile does not hide the flyout (G2).</summary>
    public bool DragInProgress => ownDrag is not null;

    /// <summary>The paste target the footer and the item menu name and Enter pastes into (G8).</summary>
    public PasteTargetHolder PasteTarget => pasteTarget;

    /// <summary>The window's notices as cards, whose motion the desktop checks step.</summary>
    internal NoticeStack NoticeCards => status.NoticeCards;

    /// <summary>The window out of the way while a capture is in progress and back as it was afterwards (G3).</summary>
    public CaptureHiding CaptureHiding { get; }

    /// <summary>The grid's thumbnail size, which its keys and wheel step and the Settings page chooses (G6, G32).</summary>
    public ThumbnailSizing ThumbnailSizing { get; }

    /// <summary>Take a screenshot chosen from the <c>+</c> menu, raised once the menu has closed, or from the empty stash; the act is the shortcut's (G14).</summary>
    public event Action? ScreenshotRequested;

    /// <summary>Record a clip chosen from the <c>+</c> menu, raised once the menu has closed, or from the empty stash; the act is the shortcut's (G15).</summary>
    public event Action? RecordRequested;

    /// <summary>Stash the clipboard image chosen from the empty stash; the act is the tray menu's and the shortcut's (G13).</summary>
    public event Action? StashClipboardImageRequested;

    /// <summary>The Settings button clicked; the page is the app's, one whichever way it is asked for (F4, G32).</summary>
    public event Action? SettingsRequested;

    /// <summary>The whole window, frame included, in physical pixels while it shows, which a page it asks for opens beside; null while hidden.</summary>
    public PixelRect? Outer => IsVisible ? chrome.Outer() : null;

    /// <summary>
    /// The summon from the tray, Open ImageStash and a second launch (G1, G3, G34): the paste target read as the window
    /// that had focus just before, which after a click on the tray icon is the taskbar, so none (G8); the content as the
    /// last hide left it, the search box focused with its text selected; the flyout above the tray icon, or the pinned
    /// window brought forward where it is.
    /// </summary>
    public void SummonFromTray()
    {
        summoned = true;
        CaptureHiding.Forget();
        activation.ReadTargetAtSummon();
        SummonFlyoutAt(AboveTrayIcon);
    }

    /// <summary>The flyout's place above the tray icon, at its remembered size (G1).</summary>
    private PixelRect AboveTrayIcon() => Summon.AboveTrayIcon(quietWindows.TrayIconRectangle(), chrome.Displays(), settings.Current.FlyoutSize.UsableOr(WindowSize.FlyoutDefault));

    /// <summary>
    /// Once the tray menu that ran Open ImageStash has closed, a window of its own whose going, or the shell's hidden icons
    /// closing under it, may have put another app in front: the window comes forward again, and since the window before it
    /// was that menu, there is no paste target, whichever app the summon read in front (G1, G8, G34, In use).
    /// </summary>
    public void KeepForward()
    {
        activation.TrayMenuClosed();
        if (IsVisible && !IsActive)
        {
            activation.WithOwnActivation(() =>
            {
                BringForward();
                FocusContent();
            });
            activation.ShownForSummon(keepTarget: true);
        }
    }

    /// <summary>
    /// The open shortcut, which opens or hides the window (F5), with <paramref name="inFront"/> what was in front at the
    /// press, the paste target unless that was ImageStash itself (G8): a showing flyout hides, unless a dialog it opened
    /// is up or a drag it started is in progress (G2); otherwise the summon as from the tray, the flyout placed at the
    /// anchor (G1), and the activation it causes leaves the press's target standing.
    /// </summary>
    public void SummonFromShortcut(ForegroundReading inFront, SummonAnchor anchor)
    {
        pasteTarget.FromPress(inFront);
        SummonFromShortcut(anchor);
    }

    /// <summary>The open shortcut's summon once its anchor is known, the press's reading having set the target at the press.</summary>
    public void SummonFromShortcut(SummonAnchor anchor)
    {
        summoned = true;
        CaptureHiding.Forget();
        if (IsVisible && !chrome.Pinned)
        {
            if (Summon.FlyoutHides(chrome.Pinned, DialogUp, DragInProgress, editing.IsOpen))
            {
                activation.HideWindow();
            }
            else if (editing.IsOpen)
            {
                // G2: during an edit the shortcut brings the flyout forward instead of hiding it.
                // FromPress already updated or preserved pending late-target resolution for this press.
                ReadForSummon(flyout: false);
                activation.WithOwnActivation(() =>
                {
                    BringForward();
                    FocusContent();
                }, keepTarget: false);
                activation.ShownForSummon(keepTarget: true);
            }

            return;
        }

        // FromPress already cleared or preserved pending late-target resolution for this press, so the showing drops none
        // (the outer keepTarget); an activation retry after it still leaves the press's target standing (the inner one).
        activation.WithOwnActivation(() => SummonFlyoutAt(() => Summon.AtAnchor(anchor, chrome.Displays(), settings.Current.FlyoutSize.UsableOr(WindowSize.FlyoutDefault)), keepTarget: true), keepTarget: false);
    }

    /// <summary>Marks a quiet sign-in start whose previous run ended pinned so the first summon opens pinned (G2, G3).</summary>
    public void OpenPinnedOnNextSummon()
    {
        pinnedAtNextSummon = true;
        rememberedPinnedConsumed = false;
    }

    /// <summary>
    /// Shows the window for the app's start unless an earlier summon has already opened it or a capture is currently
    /// hiding it (G2, G3, G8): prevents a queued startup show from clobbering an early shortcut's paste target or
    /// interrupting a screenshot, while still pinning an early first-run flyout over an empty stash.
    /// </summary>
    public void SummonAtStart(bool pinned)
    {
        if (CaptureHiding.IsHidden)
        {
            return;
        }

        if (pinned)
        {
            if (!summoned)
            {
                SummonPinned();
            }
            else if (IsVisible && !chrome.Pinned && !rememberedPinnedConsumed)
            {
                Pin();
            }

            return;
        }

        if (!summoned)
        {
            SummonFromTray();
        }
    }

    /// <summary>Opens the window pinned, at its remembered place and size: on first run with an empty stash or when the previous run ended pinned (G2, G3).</summary>
    public void SummonPinned()
    {
        summoned = true;
        if (pinnedAtNextSummon)
        {
            pinnedAtNextSummon = false;
            rememberedPinnedConsumed = true;
        }

        CaptureHiding.Forget();
        activation.ReadTargetAtSummon();
        ReadForSummon(flyout: false);
        thumbnails.RetryFailed();
        chrome.Apply(pinnedNow: true);
        chrome.RememberPinned(true);
        ShowAt(chrome.PinnedPlace());
    }

    /// <summary>
    /// Every summon's one path (G1): the content as the last hide left it, the search box focused with its text selected
    /// unless an open edit, or a preview the hide kept, takes the focus; the pinned window brought forward where it is,
    /// else opened pinned when a quiet sign-in start kept a remembered pinned state, else the flyout shown at <paramref name="flyoutPlace"/>.
    /// </summary>
    private void SummonFlyoutAt(Func<PixelRect> flyoutPlace, bool keepTarget = false)
    {
        // Only a flyout shown again after a hide; one still showing, or the pinned window, keeps its selection whole (G1).
        ReadForSummon(flyout: !IsVisible && !pinnedAtNextSummon);
        thumbnails.RetryFailed();
        if (chrome.Pinned && IsVisible)
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            BringForward();
            FocusAtSummon();
            activation.ShownForSummon(keepTarget);
            return;
        }

        if (pinnedAtNextSummon)
        {
            pinnedAtNextSummon = false;
            rememberedPinnedConsumed = true;
            chrome.Apply(pinnedNow: true);
            chrome.RememberPinned(true);
            ShowAt(chrome.PinnedPlace(), keepTarget);
            return;
        }

        chrome.Apply(pinnedNow: false);
        ShowAt(flyoutPlace(), keepTarget);
    }

    /// <summary>
    /// A summon takes the latest listing order (G4) and reads an open preview's item again (G19). The hidden
    /// <paramref name="flyout"/>'s summon also keeps only the first of several items an import selected (G1, G12).
    /// </summary>
    private void ReadForSummon(bool flyout)
    {
        _ = listing.Summoned(flyout);
        openWith.CheckOnSummon();
        if (preview.IsOpen)
        {
            _ = preview.Refresh();
        }
    }

    /// <summary>
    /// While the preview or the editor is open it is the window's content (F4, G19, G20): the head, the chips and the
    /// footer's hints are out of sight and reach, and the grid it covers plays nothing (G6), nor a preview the editor covers.
    /// </summary>
    private void Cover()
    {
        head.IsVisible = scopes.IsVisible = !preview.IsOpen && !editing.IsOpen;
        // One pin, in the head in sight, so it stays in reach while the preview or the editor is open (G2).
        pin.MoveTo(editing.IsOpen ? editor.PinSlot : preview.IsOpen ? preview.PinSlot : headPinSlot);
        // Keep the notice viewport clear of the editor's footer buttons above its paste line.
        status.NoticeArea.Margin = editing.IsOpen ? WindowLayout.NoticeMargin(EditorOverlay.PasteProgressHeight) : WindowLayout.NoticeMargin();
        if (!scopes.IsVisible)
        {
            scopes.Picker.Close();
        }

        grid.Covered = preview.IsOpen || editing.IsOpen;
        preview.Covered = editing.IsOpen;
        status.ShowListing();
    }

    /// <summary>The window's handlers: what it shows as the listing, the notices, the busy states and the target change, and what its grid and preview ask for.</summary>
    private void Wire()
    {
        listing.Changed += status.ShowListing;
        // An import renames the stash folder, which a file this window holds open would stop (G36).
        listing.LetGoWhenWithdrawn(() => Task.WhenAll(grid.LetGo(), preview.LetGo(), editing.LetGo()));
        notices.Changed += status.ShowNotices;
        // The notices' clock runs only while the window shows, a hide of any kind or a minimise stopping it (G16).
        windowShowing.Follow(this);
        busy.Follow(ShowBusy);
        paste.Changed += () => editor.ShowPasteProgress(paste.Busy);
        pasteTarget.Changed += status.ShowHints;
        footerHints.Changed += status.ShowHints;
        grid.TileDoubleClicked += HandOverSelection;
        grid.TilePreviewRequested += () => OpenPreview(editingName: false);
        grid.DragStarted += DragOut;
        // Add tags… gives focus back to the grid, which the right-click focused; it, Preview and Rename
        // open once the menu has closed, whose own focus would otherwise end the field's and leave the preview's on the grid beneath it.
        grid.ItemMenuRequested += anchor => itemMenu.Show(grid, anchor, this, activation.TargetNow(), activation.ForPaste, DialogShown,
            items => OpenAfterMenu(() => tagField.Open(items, grid)),
            item => OpenAfterMenu(() => preview.Open(item)),
            item => OpenAfterMenu(() => preview.Open(item, editingName: true)),
            item => OpenAfterMenu(() => _ = editing.Open(item, EditOrigin.Grid)));
        // An import's end shows All with the new items selected, which the preview would hide (G12), a name or tags typed
        // in it committed first, as focus leaving for the grid commits them (G19), and the preview closed once that commit
        // has been answered, as Esc closes it, so nothing on the grid acts before it (G20, G8); one an edit covers stays,
        // for the edit to return to (G26).
        import.FinishPreview = () => editing.IsOpen ? Task.CompletedTask : preview.DismissWhenCommitted(commitDraft: true);
        // Read where focus is once the batch shows: anything but the box or the grid itself counts as another field.
        import.BatchShown += end =>
        {
            var place = StashKeys.PlaceOf(search.IsFocused, inOtherField: !search.IsFocused && !grid.IsFocused, preview.IsOpen, preview.ButtonFocused, editing.IsOpen);
            ImportEnd.ApplyBatchShown(end, place, () => grid.Focus(NavigationMethod.Tab), item => preview.Open(item, editingName: true, byPerson: false));
        };
        // The preview's buttons are Enter's and Ctrl+C's own path on its item (G19, G8, G9).
        preview.HandOverRequested += () => _ = preview.HandOver(this, activation.TargetNow(), activation.ForPaste);
        preview.CopyRequested += () => _ = preview.Copy(this);
        new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
        {
            notices.Sweep();
            footerHints.Sweep();
            preview.Sweep();
        }).Start();
        WireSearchBox();
        WireKeys();
        WirePin();
    }

    /// <summary>
    /// The editor shown as the edit opens, closes or goes on (<paramref name="cover"/> hiding what it covers), its asks, and
    /// where the window shows the item when an edit closes or goes on with a new item (G20, G26, G2).
    /// </summary>
    private void WireEditor(Action cover)
    {
        editing.Changed += () =>
        {
            var opened = editing.Session is not null && !ReferenceEquals(editor.Session, editing.Session);
            editor.Show(editing.Session);
            cover();
            if (opened)
            {
                listing.SupersedeSelectionKeys();
                editor.FocusAsLeft();
            }
            else if (!editing.IsOpen)
            {
                activation.EditEnded();
            }
        };
        editor.SaveRequested += () => _ = editing.Save();
        editor.SaveAsNewItemRequested += () => _ = editing.SaveAsNewItem();
        editor.CancelRequested += () => editing.Cancel();
        editing.Returned += back =>
        {
            if (back is { Origin: EditOrigin.Preview, Item: { } item })
            {
                preview.Open(item, byPerson: false);
            }
            else
            {
                // The grid, even when a preview of another item was opened since Edit was started (its Undo reopened it).
                preview.Close();
                grid.Focus(NavigationMethod.Tab);
            }
        };
        editing.Continued += item =>
        {
            if (preview.IsOpen)
            {
                preview.Open(item, byPerson: false);
                editor.FocusAsLeft();
            }
        };
    }

    /// <summary>The search box: no paste of its own, the window's <c>Ctrl+V</c> alone reading the clipboard, and every change of its text searched at once (G5, G13, N9).</summary>
    private void WireSearchBox()
    {
        // The text box's own Paste (Ctrl+V, Shift+Insert, its menu) would read the clipboard a second time; ImageStash reads
        // the clipboard only for Paste image, Ctrl+V's one read and Stash clipboard image (N9, R5).
        search.PastingFromClipboard += (_, e) => e.Handled = true;
        // Its own menu would then offer a Paste that does nothing (G35); Cut and Copy of its text stay on their keys.
        search.ContextFlyout = null;
        new SearchBoxClipboard(search, handoff, notices).Wire();
        SearchBoxQuery.Wire(search, listing, summonSelection);
    }

    /// <summary>The window's keys, the wheel's size steps and typing in the grid (G6, G7).</summary>
    private void WireKeys()
    {
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => heldKeys.Released(e.Key), RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyReleases.IgnoreUnpressed(this);
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            // Ctrl+wheel steps the thumbnail size instead of scrolling; the wheel alone scrolls (G6).
            if (e.KeyModifiers == KeyModifiers.Control)
            {
                ThumbnailSizing.Step(sizeWheel.Turn(e.Delta.Y));
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        grid.AddHandler(TextInputEvent, OnGridTextInput, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
    }

    /// <summary>The pin button: pins the flyout, or unpins the pinned window (G2).</summary>
    private void WirePin()
    {
        pin.Button.Click += (_, _) =>
        {
            if (chrome.Pinned)
            {
                Unpin();
            }
            else
            {
                Pin();
            }
        };
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Key, e.KeyModifiers) == (Key.Escape, KeyModifiers.None) && scopes.CancelPinnedDrag())
        {
            e.Handled = true;
            return;
        }

        if (e.Source is TagRenameBox || TagManagementMenu.InTagMenu(e.Source))
        {
            return;
        }

        // Another text field's keys are its own (the tag field's); only those it leaves unused reach the window (G7).
        var focused = FocusManager?.GetFocusedElement();
        var focusedTagField = TagFieldAt(focused);
        var place = StashKeys.PlaceOf(search.IsFocused, focusedTagField is not null || focused is TextBox && !ReferenceEquals(focused, search),
            preview.IsOpen, preview.ButtonFocused, editing.IsOpen, preview.NameFocused, ReferenceEquals(focusedTagField, preview.TagField));
        place = PendingQueryKeys.PlaceWhileFollowing(e.Key, e.KeyModifiers, place, listing);
        // A picker clicked open can leave focus on the preview's picture.
        var routed = heldKeys.Acting(e.Key, StashKeys.Route(e.Key, e.KeyModifiers, place,
            summonSelection.PersonSelected(search.SelectedText), boxHasText: !string.IsNullOrEmpty(search.Text)), tagFieldFocused: focusedTagField is not null);
        var action = OpenTagLists().Count > 0 ? StashKeys.WithTagListOpen(e.Key, e.KeyModifiers, routed) : routed;
        var handled = StashKeys.Direction(action) is { } direction
            ? RunMovementKey(direction, StashKeys.ExtendsRange(action)) : RunKeyAction(action, place);
        if (handled)
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// Does what a routed key's action does (G7); false for a key routed to no action, which is left unhandled for the
    /// focused control, so the search box keeps every typed character and Del deletes one there. The acts on the selection
    /// go after any arrow still waiting for what was typed, in the order pressed (G5).
    /// </summary>
    private bool RunKeyAction(KeyAction action, KeyPlace place)
    {
        switch (action)
        {
            case KeyAction.FocusGrid:
                grid.Focus(NavigationMethod.Tab);
                break;
            case KeyAction.ShowHot or KeyAction.ShowRecent or KeyAction.ShowFavorites or KeyAction.ShowAll or KeyAction.Settings:
                return RunBrowsingKey(action);
            case KeyAction.ImportFiles:
                AfterScopeChoice(place, ImportFiles);
                break;
            case KeyAction.Paste:
                var focused = FocusManager?.GetFocusedElement();
                // Whether a pasted image's name opens is judged at the batch's end (BatchShown), not here: from the preview,
                // which the import's end closes onto the grid, it opens on the pasted item (G13, ClipboardPasteTests).
                AfterScopeChoice(place, () => _ = pasteKey.Press(editor.OpenTextAt(focused),
                    place == KeyPlace.SearchBox ? words => search.SelectedText = words : TagFieldAt(focused)?.PasteNow(),
                    editor.HexPasteAt(focused)));
                break;
            case KeyAction.Held:
                break;
            case KeyAction.UndoNotice:
                _ = notices.UndoNewest();
                break;
            case KeyAction.StepBack:
            case KeyAction.StepOn:
                var stepWay = action == KeyAction.StepBack ? StepWay.Back : StepWay.On;
                var field = PreviewStepFromField.FieldFor(place);
                // An Enter commit alone in flight does not hold the key: it steps at once from the list as it stands, the commit staying on its item (G19, E3).
                if (field != PreviewField.None || previewStepFromField.InFlight)
                {
                    // When queued behind an in-flight field step, read ActiveField once that step restores it.
                    _ = previewStepFromField.Step(stepWay, field != PreviewField.None ? field : null);
                }
                else
                {
                    previewSteps.Step(stepWay);
                }

                break;
            case KeyAction.LargerThumbnails or KeyAction.SmallerThumbnails:
                ThumbnailSizing.Step(action == KeyAction.LargerThumbnails ? 1 : -1);
                break;
            case KeyAction.Escape:
                // Stay in press order with a queued Space or Ctrl+T that can open a preview or tag field.
                keys.Then(Escape);
                break;
            default:
                return RunSelectionKey(action, place);
        }

        return true;
    }

    /// <summary>Esc closes an open tag list, cancels a tag edit, dismisses the preview, clears search or hides the flyout, in that order (G2, G5, G17).</summary>
    private void Escape()
    {
        var openLists = OpenTagLists();
        var field = TagFieldTakingKeys;
        _ = Summon.RunEscape(
            listing,
            chrome.Pinned,
            preview.IsOpen,
            openLists.Count > 0,
            () =>
            {
                foreach (var list in openLists)
                {
                    list.Close();
                }
            },
            preview.Dismiss,
            () => activation.HideWindow(),
            field is not null,
            field is not null ? field.CancelAsEscape : null,
            search.Text ?? "");
    }

    /// <summary>The window's tag lists open now: the chip row's, or a tag field's in the overlay or the preview (G4, G17).</summary>
    private List<TagPicker> OpenTagLists() => OpenedPopups.OfType<TagPicker>().Where(list => list.IsOpen).ToList();

    /// <summary>Typing while the grid has focus returns focus to the search box with what was typed (G7).</summary>
    private void OnGridTextInput(object? sender, TextInputEventArgs e)
    {
        if (!StashKeys.TypesIntoSearch(e.Text))
        {
            return;
        }

        search.Focus();
        search.Text = (search.Text ?? "") + e.Text;
        search.CaretIndex = search.Text.Length;
        e.Handled = true;
    }

    /// <summary><c>Ctrl+O</c> and Import files…: the window's own picker, which leaves the flyout up while it is open (G2, F4).</summary>
    private void ImportFiles() =>
        _ = import.Pick(title => dialogs.OpenFiles(this, title, Import.PickerFilters), DialogShown);

    /// <summary>A double-click: the handoff on the tile it landed on, which its first click selected (G8).</summary>
    private void HandOverSelection() => _ = handoff.HandOver(this, listing.SelectedItems, activation.TargetNow(), activation.ForPaste);

    /// <summary>
    /// Space in the grid and a <c>Ctrl</c>+double-click: the preview on the focused item, the one with the ring (G19);
    /// F2, with its name in edit (G17).
    /// </summary>
    private void OpenPreview(bool editingName)
    {
        if (listing.Items.FirstOrDefault(item => item.Id == listing.Focused) is { } item)
        {
            preview.Open(item, editingName);
        }
    }

    /// <summary>Focus at a summon: <see cref="FocusContent"/>, the box's text selected, so that typing replaces it (G1).</summary>
    private void FocusAtSummon()
    {
        FocusContent();
        if (!editing.IsOpen && !preview.IsOpen)
        {
            search.SelectAll();
            summonSelection.Made();
        }
    }

    /// <summary>Focus where a summon puts it: the search box, or the editor or the preview as it was left while it covers the box (G7, G1).</summary>
    private void FocusContent()
    {
        if (editing.IsOpen)
        {
            editor.FocusAsLeft();
        }
        else if (preview.IsOpen)
        {
            preview.FocusAsLeft();
        }
        else
        {
            search.Focus();
        }
    }

    /// <summary>
    /// The selection dragged out as files from the grid's press, the flyout staying while the drag is in progress; a
    /// focus lost to another app meanwhile hides it once the drag has ended (G2, G9), and a drop that landed hides it as
    /// a paste does (G2). Dropped on the window's own tag chip or Favorites, it landed nowhere outside, whatever the drag
    /// reports, so it records no use and hides nothing (G10).
    /// </summary>
    private void DragOut(GridDrag started)
    {
        var drag = new OwnDrag(started.Items);
        _ = handoff.DragOut(drag.Items, async paths =>
            {
                var ended = await drops.StartDrag(this, started.Press, paths);
                return ended.Succeeded && drag.TakenByChip ? Outcome<bool>.Of(false) : ended;
            },
            dragging => ownDrag = dragging ? drag : null,
            activation.FocusMayHaveLeft,
            activation.ForPaste);
    }

    /// <summary>
    /// ImageStash's notifications above the tray, whose focus the window's hide rule and paste target follow: a click on
    /// one takes no focus, and a click into a card's field takes it as the user's act (G2, G8, G16); a card's Edit, Trim
    /// or click elsewhere opens the window on the card's item as <see cref="NotificationOpening"/> says, while the click's
    /// activation is still held, and the card goes at each of these clicks (G16).
    /// </summary>
    public void Follow(Notification notification, CaptureNotification captured)
    {
        FollowNotification(notification);
        captured.FieldTookFocus += activation.NotificationTookFocus;
        _ = new NotificationOpening(captured, pasteTarget, targets, SummonFromNotification, editing, preview.Close, preview.SettleDraft);
    }

    /// <summary>
    /// A window of ImageStash's notifications, above the tray or on another display (G8, G16): a click on it takes no focus
    /// from the window's hide rule and paste target, and it stays above this window.
    /// </summary>
    public void FollowNotification(Notification notification)
    {
        notification.Deactivated += activation.NotificationLostFocus;
        notification.StayAbove(this);
    }

    /// <summary>Detaches a retired secondary notifications window from this window's focus tracking.</summary>
    public void UnfollowNotification(Notification notification) =>
        notification.Deactivated -= activation.NotificationLostFocus;

    /// <summary>
    /// The summon a click on a notification makes (G16): as from the tray, the flyout above the tray icon, or, for a card
    /// that stood on <paramref name="stoodOn"/> another display, above that display's bottom-right corner (G1); when that
    /// click brought the notification in front, the window comes in front from it as its own showing, keeping the target
    /// the click read (G8).
    /// </summary>
    private void SummonFromNotification(bool keepsTarget, Display? stoodOn)
    {
        summoned = true;
        // One place for both paths, so a click Windows refused the front opens where an accepted one does.
        PixelRect Place() => Summon.FromNotification(quietWindows.TrayIconRectangle(), chrome.Displays(), settings.Current.FlyoutSize.UsableOr(WindowSize.FlyoutDefault), stoodOn);
        CaptureHiding.Forget();
        if (!keepsTarget)
        {
            activation.ReadTargetAtSummon();
            SummonFlyoutAt(Place);
            return;
        }

        activation.NotificationClickRead();
        activation.WithOwnActivation(() => SummonFlyoutAt(Place, keepTarget: true));
    }

    /// <summary>
    /// The Settings page, once opened: focus with it has not gone to another app, so the flyout stays, as it does for a
    /// notification's field, and judges again where focus went when the page loses it (G2).
    /// </summary>
    public void Follow(SettingsWindow page) => activation.SettingsPageOpened(page);

    private void ShowBusy() => status.ShowBusy(busy.Current());

    private void Pin()
    {
        handoff.WindowPinChanged();
        activation.WithOwnActivation(chrome.Pin);
    }

    /// <summary>The pin button again: the window stays showing, as a flyout where it is, at the flyout's size, with focus.</summary>
    private void Unpin() => activation.WithOwnActivation(() =>
    {
        handoff.WindowPinChanged();
        chrome.Unpin();
        BringForward();
        FocusContent();
        activation.ShownForSummon(keepTarget: true);
    });

    /// <summary>Shows the window placed on <paramref name="place"/>, activated, with focus where a summon puts it (G1).</summary>
    private void ShowAt(PixelRect place, bool keepTarget = false)
    {
        chrome.ShowAt(place);
        BringForward();
        FocusAtSummon();
        activation.ShownForSummon(keepTarget);
    }

    /// <summary>Brings the window to the foreground, falling back through the platform seam if plain activation was refused (G1, G2).</summary>
    private bool BringForward()
    {
        Activate();
        if (IsActive)
        {
            return true;
        }

        return quietWindows.BringToFront(this) || IsActive;
    }

    private bool BringForwardAndFocus()
    {
        if (!BringForward())
        {
            return false;
        }

        FocusAtSummon();
        return true;
    }

    /// <summary>
    /// From now on the empty stash and the <c>+</c> menu show each shortcut as <paramref name="shortcuts"/> bind it, one
    /// unavailable marked so, following each change of them (G2, G33, G34).
    /// </summary>
    public void FollowShortcuts(GlobalShortcuts shortcuts)
    {
        unavailable = act => shortcuts.UnavailableReason(act) is not null;
        status.FollowShortcuts(shortcuts);
        shortcuts.Changed += ShortcutsChanged;
    }

    /// <summary>A shortcut remapped in Settings, or one unavailable or working again: the empty stash says so from now on (G2).</summary>
    public void ShortcutsChanged() => status.ShortcutsChanged();
}
