using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ImageStash.Seams;

namespace ImageStash.Window;

/// <summary>
/// What each activation and deactivation of the stash window means for the paste target and for the flyout's hiding
/// (G2, G8): ImageStash gaining focus from another app sets the target to the window that had focus just before, while
/// the window's own showings (a summon, the pin, the unpin, the return after a capture) are absorbed; the flyout hides
/// once focus has gone to another app, unless a dialog, a drag or an edit of its own keeps it, or focus went to
/// ImageStash's own notification or Settings page, and only once the pointer's primary button is up when it was held as
/// focus went (<see cref="FocusLossHide"/>); Close unpins and hides; and a hide closes an open preview first, as G1
/// says. It owns the window's activation state, which the window changes only through the transitions named for each
/// event, and the hide itself. UI thread only.
/// </summary>
public sealed class WindowActivation
{
    private readonly Avalonia.Controls.Window window;
    private readonly WindowChrome chrome;
    private readonly Editing editing;
    private readonly Preview preview;
    private readonly PasteTargetHolder pasteTarget;
    private readonly ITarget targets;
    private readonly PressOnce heldKeys;
    private readonly Func<bool> dialogUp;
    private readonly Func<bool> dragInProgress;
    private readonly FocusLossHide focusLoss;
    private readonly InactiveFlyoutWatch inactiveWatch;
    private bool notificationHasFocus;
    private SettingsWindow? settingsPage;

    /// <summary>Set when focus went to another app while an edit kept the flyout up; the edit's end then hides it (G2).</summary>
    private bool focusLeftDuringEdit;
    private bool ownActivationExpected;
    private bool ownShowingRuns;
    private int ownShowings;
    private bool activationUnread;
    private bool keepTargetOnRetry;
    private int timesShown;
    private readonly PasteHide forPaste;

    /// <summary>
    /// Raised at the end of the window's one hide, but a capture's, which the capture puts back (G3), and when a summon
    /// meanwhile means a capture will not put the flyout back: true when it hid as a flyout, false for the pinned window's
    /// Close; the next summon's clean start after a use is taken here (G1).
    /// </summary>
    public event Action<bool>? Hidden;

    /// <summary>
    /// Follows <paramref name="window"/>'s activation, deactivation and Close from now on; <paramref name="dialogUp"/> and
    /// <paramref name="dragInProgress"/> say whether a dialog the window opened is up and a drag it started is in progress;
    /// <paramref name="preview"/> is the preview a hide closes (G1); <paramref name="heldKeys"/> are the keys the window
    /// holds down, let go wherever their release would not be seen here; <paramref name="primaryButtonHeld"/> reads the
    /// pointer's primary button wherever it was pressed, and <paramref name="dragOver"/> says whether a drag from outside
    /// is over the window, which the hide for a loss of focus waits on (G2), reading the button on <paramref name="clock"/>.
    /// </summary>
    public WindowActivation(Avalonia.Controls.Window window, WindowChrome chrome, Editing editing, Preview preview, PasteTargetHolder pasteTarget, ITarget targets, PressOnce heldKeys, Func<bool> dialogUp, Func<bool> dragInProgress,
        Func<bool> primaryButtonHeld, Func<PixelPoint?> pointerPosition, Func<bool> bringForwardAndFocus, Func<bool> dragOver, TimeProvider clock)
    {
        this.window = window;
        this.chrome = chrome;
        this.editing = editing;
        this.preview = preview;
        this.pasteTarget = pasteTarget;
        this.targets = targets;
        this.heldKeys = heldKeys;
        forPaste = new PasteHide(HideForPaste, heldKeys)
        {
            RefusalBeforePaste = () => editing.IsOpen ? PasteFallback.EditOpen : null,
            TimesShown = () => timesShown,
        };
        this.dialogUp = dialogUp;
        this.dragInProgress = dragInProgress;
        focusLoss = new FocusLossHide(primaryButtonHeld, dragOver, FocusLeft, () => HideWindow(), clock, action => Dispatcher.UIThread.Post(action));
        inactiveWatch = new InactiveFlyoutWatch(
            () => window.IsVisible && !window.IsActive && window.WindowState != WindowState.Minimized,
            FocusLeft,
            primaryButtonHeld,
            pointerPosition,
            chrome.Outer,
            () =>
            {
                if (!keepTargetOnRetry)
                {
                    return bringForwardAndFocus() || window.IsActive;
                }

                var activated = false;
                // The summon being retried already kept or left the pending late read of the target; the retry drops none.
                WithOwnActivation(() => activated = bringForwardAndFocus(), keepTarget: false);
                if (!activated && !window.IsActive && !ownShowingRuns)
                {
                    // The retry was refused, so no activation from it will arrive; do not swallow a click before Background.
                    ownActivationExpected = false;
                }

                return activated || window.IsActive;
            },
            focusLoss.FocusMayHaveLeft,
            clock,
            action => Dispatcher.UIThread.Post(action));

        // Judged once the events have settled: a change of the window's own frame deactivates it for a moment without
        // focus going to another app, and only that loss hides the flyout (G2).
        window.Deactivated += (_, _) =>
        {
            // A key let go in another app is never seen here.
            heldKeys.Released();
            focusLeftDuringEdit = editing.IsOpen;
            Dispatcher.UIThread.Post(HideIfFocusLeft, DispatcherPriority.Background);
        };
        // G8: ImageStash gaining focus any other way sets the target to the window that had focus just before, read at
        // the next idle for the footer, or sooner by the handoff or the item menu that comes first; the one activation the
        // window's own shortcut summon, pin or unpin causes is not such a gain, and any later one is.
        window.Activated += (_, _) =>
        {
            // Activated, the flyout stands above its Settings page again, whatever caused it.
            chrome.WindowActivated();
            focusLeftDuringEdit = false;
            // Focus is back: a hide waiting on a held button or an inactive-flyout watch has nothing left to wait for (G2).
            focusLoss.Stop();
            inactiveWatch.Stop();
            if (ownShowingRuns)
            {
                ownActivationExpected = false;
                return;
            }

            if (ownActivationExpected)
            {
                ownActivationExpected = false;
                return;
            }

            activationUnread = true;
            Dispatcher.UIThread.Post(ReadActivation, DispatcherPriority.Background);
        };
        // A paste that hid the flyout leaves a window shown again before it ends to the person (G1).
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && window.IsVisible)
            {
                timesShown++;
            }
        };
        window.Closing += (_, e) =>
        {
            // Close, from the title bar or Alt+F4, unpins and hides (G2); only the lifetime's shutdown, Quit's, closes it (G3).
            if (e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
                // Unpinned by it, the window's next summon is a flyout's: its preview closes as at a flyout's hide (G1).
                Hide(pinnedAfter: false, forCapture: false);
                chrome.UnpinForClose();
                // A window closed while minimised would show minimised at the next summon; hidden, this changes nothing on screen.
                window.WindowState = WindowState.Normal;
            }
        };
        window.Closed += (_, _) =>
        {
            focusLoss.Stop();
            inactiveWatch.Stop();
        };
    }

    /// <summary>
    /// Called right after a summon shows or restores the window: retries activation and guards outside clicks if it did
    /// not become active (G1, G2). <paramref name="keepTarget"/> preserves the summon's existing paste target (shortcut,
    /// notification click that kept its target, unpin); otherwise a later activation refreshes the target as G8 says.
    /// </summary>
    public void ShownForSummon(bool keepTarget = false)
    {
        keepTargetOnRetry = keepTarget;
        inactiveWatch.Start();
    }

    /// <summary>A summon from the tray, or the first run's pinned one: the target is the window that had focus just before (G8).</summary>
    public void ReadTargetAtSummon() => pasteTarget.FromActivation(targets);

    /// <summary>
    /// A click on ImageStash's notification has read the target as the notification gained focus, the window about to
    /// come in front from it (G8, G16): a read of an activation before that click, still waiting for the next idle, is
    /// older than the click's, and is dropped.
    /// </summary>
    public void NotificationClickRead() => activationUnread = false;

    /// <summary>A capture starts: its windows are ImageStash's own, so no late report reads the target again across them (G8, G3).</summary>
    public void CaptureStarted() => pasteTarget.Keep();

    /// <summary>
    /// A capture starts: a flyout whose focus the platform says has gone to another app hides now, as it does once the
    /// window has heard (G2), since the window's own flag waits until the UI thread handles that activation; the capture
    /// then has nothing of it to put back (G3).
    /// </summary>
    public void HideIfFocusAlreadyLeft()
    {
        if (window.IsVisible && !targets.Foreground().IsMine && Summon.FlyoutHides(chrome.Pinned, dialogUp(), dragInProgress(), editing.IsOpen))
        {
            HideWindow();
        }
    }

    /// <summary>
    /// The tray menu that ran Open ImageStash has closed: since the window before the stash window was that menu, there
    /// is no paste target, and the activation it caused is not read (G8, G34).
    /// </summary>
    public void TrayMenuClosed()
    {
        activationUnread = false;
        keepTargetOnRetry = true;
        pasteTarget.None();
    }

    /// <summary>The edit ended: when it kept the flyout up after focus went to another app (G2), the flyout goes.</summary>
    public void EditEnded()
    {
        if (focusLeftDuringEdit)
        {
            focusLeftDuringEdit = false;
            Dispatcher.UIThread.Post(HideIfFocusLeft, DispatcherPriority.Background);
        }
    }

    /// <summary>The last dialog the window opened has closed, or the drag it started has ended: the flyout judges at the next idle where focus went, which may be the program it started (G2).</summary>
    public void FocusMayHaveLeft() => Dispatcher.UIThread.Post(HideIfFocusLeft, DispatcherPriority.Background);

    /// <summary>
    /// The Settings page, once opened: focus with it has not gone to another app, so the flyout stays, as it does for a
    /// notification's field, and judges again where focus went when the page loses it (G2); and each time the page is the
    /// active window, the flyout gives way to it, until the flyout is activated or the page closes (<see cref="FlyoutTopmost"/>).
    /// </summary>
    public void SettingsPageOpened(SettingsWindow page)
    {
        settingsPage = page;
        page.Deactivated += (_, _) => Dispatcher.UIThread.Post(HideIfFocusLeft, DispatcherPriority.Background);
        page.Activated += (_, _) => chrome.GiveWayTo(page);
        page.Closed += (_, _) => chrome.PageClosed();
        // Shown and activated before it was handed here, the page's first activation has already passed.
        if (page.IsActive)
        {
            chrome.GiveWayTo(page);
        }
    }

    /// <summary>
    /// The target as it stands once the latest activation has been read: input queued behind the click that activated
    /// the window is handled before the read posted for the next idle, and must use the app activated from (G8).
    /// </summary>
    public PasteTarget? TargetNow()
    {
        ReadActivation();
        return pasteTarget.Current;
    }

    private void ReadActivation()
    {
        if (activationUnread)
        {
            activationUnread = false;
            pasteTarget.FromActivation(targets);
        }
    }

    /// <summary>
    /// The paste's part of the window: Enter let go, then <see cref="HideForPaste"/> (G8, N3); and the display the window
    /// stands on now, read as each handoff is asked, so a paste it cannot make is said there (G16).
    /// </summary>
    public PasteHide ForPaste => forPaste with { StoodOn = StandsOn() };

    /// <summary>The display holding most of the window while it shows, where a paste it cannot make is said (G16); null while it is hidden.</summary>
    private Display? StandsOn() => window.IsVisible
        ? Summon.StandsOn(chrome.Outer(), chrome.Displays())
        : null;

    /// <summary>
    /// Enter's paste hides the flyout before the target is brought to the front, while its write may still run; a pinned
    /// window stays, and so does a flyout whose dialog was opened, or whose drag was started, before the hide (G2). A flyout a
    /// capture hid meanwhile is left to the capture, which puts back what it hid (G3). Answers whether the flyout is hidden
    /// once the paste has hidden it, which starts the next summon clean in the scope it was left on (G1).
    /// </summary>
    private bool HideForPaste()
    {
        if (window.IsVisible && Summon.FlyoutHides(chrome.Pinned, dialogUp(), dragInProgress(), editing.IsOpen))
        {
            HideWindow();
        }

        return !chrome.Pinned && !window.IsVisible;
    }

    /// <summary>
    /// Runs one of the window's own showings whose activation is not ImageStash gaining focus from another app, so it
    /// does not read the target again (G8). Every activation Avalonia raises while the showing runs is absorbed, since a
    /// restore and the activation after it raise two (a pinned window shown again after a capture); a showing that
    /// <paramref name="activates"/> also leaves a mark that absorbs the one activation Windows grants after it, lapsing at
    /// the next idle when none comes. One that does not leaves none, so a click from another app right after it reads the
    /// target as any activation does.
    /// </summary>
    public void WithOwnActivation(Action show, bool activates = true, bool keepTarget = true)
    {
        var showing = ++ownShowings;
        var insideAnother = ownShowingRuns;
        ownActivationExpected = activates;
        ownShowingRuns = true;
        if (keepTarget)
        {
            pasteTarget.Keep();
        }
        try
        {
            show();
        }
        finally
        {
            ownShowingRuns = insideAnother;
            Dispatcher.UIThread.Post(() =>
            {
                if (showing == ownShowings)
                {
                    ownActivationExpected = false;
                }
            }, DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// A click into the field of ImageStash's notification above the tray brought it in front: ImageStash gaining focus
    /// any other way, so the target is the window that had focus just before (G8), and the activation coming back here
    /// once the edit ends is read again too; and focus the window lost to its own notification is not focus lost to
    /// another app, so the flyout stays (G2).
    /// </summary>
    public void NotificationTookFocus()
    {
        notificationHasFocus = true;
        pasteTarget.FromActivation(targets);
    }

    /// <summary>The notification lost the activation: the flyout judges again where focus went (G2).</summary>
    public void NotificationLostFocus()
    {
        notificationHasFocus = false;
        Dispatcher.UIThread.Post(HideIfFocusLeft, DispatcherPriority.Background);
    }

    /// <summary>
    /// A drop from outside has been handed to the import: a flyout whose hide waits on the press that drop ended is judged
    /// now, in the drop's turn, so the import ends in a hidden flyout whatever its speed (G2, G12).
    /// </summary>
    public void DropTaken() => focusLoss.Dropped();

    /// <summary>The flyout hides once focus has gone to another app, and the pointer's primary button is up (<see cref="FocusLossHide"/>).</summary>
    private void HideIfFocusLeft() => focusLoss.FocusMayHaveLeft();

    /// <summary>
    /// Whether the flyout shows while focus has gone to another app and nothing of its own keeps it: a dialog, a drag or
    /// an edit (G2); focus with ImageStash's own notification or Settings page has not gone to another app.
    /// </summary>
    private bool FocusLeft() =>
        window.IsVisible && !window.IsActive && !notificationHasFocus && settingsPage is not { IsActive: true } && Summon.FlyoutHides(chrome.Pinned, dialogUp(), dragInProgress(), editing.IsOpen);

    /// <summary>
    /// The window's one hide, whatever asks for it: no tag list stays up (F4), the notices' hovers ending with the showing
    /// (<see cref="WindowShowing"/>, G16), and an open preview closed first, as <see cref="Summon.HideClosesPreview"/>
    /// says, so the next summon lands in the search box (G1); <paramref name="forCapture"/> for a capture's hide, which
    /// keeps it for the capture to put back (G3).
    /// </summary>
    public void HideWindow(bool forCapture = false) => Hide(chrome.Pinned, forCapture);

    /// <summary>
    /// A capture's hide that nothing will put back, since a summon showed the window meanwhile: the preview it kept closes
    /// as at any other hide, so that summon lands in the search box (G1, G3).
    /// </summary>
    public void CaptureHideForgotten()
    {
        ClosePreviewAtHide(chrome.Pinned, forCapture: false);
        // Not put back, the capture's hide of the flyout was its first hide after any use (G1).
        Hidden?.Invoke(true);
    }

    private void Hide(bool pinnedAfter, bool forCapture)
    {
        ClosePreviewAtHide(pinnedAfter, forCapture);
        focusLoss.Stop();
        inactiveWatch.Stop();
        // A key held as the window hides is let go where it will not see it, so its next press acts at the next summon.
        heldKeys.Released();
        // A window that hides while not the active one keeps its popups: no tag menu or list is left behind (F4).
        foreach (var open in window.OpenedPopups.Where(popup => popup is TagPicker || popup.Child is TagManagementMenu).ToList())
        {
            open.Close();
        }

        var flyout = !chrome.Pinned;
        window.Hide();
        if (!forCapture)
        {
            Hidden?.Invoke(flyout);
        }
    }

    private void ClosePreviewAtHide(bool pinnedAfter, bool forCapture)
    {
        // At once, not after a rename in flight as Esc waits: the summon may come first (G1). The rename still lands.
        if (preview.IsOpen && Summon.HideClosesPreview(pinnedAfter, forCapture, editing.IsOpen, preview.HoldsTypedText))
        {
            preview.Close();
        }
    }
}
