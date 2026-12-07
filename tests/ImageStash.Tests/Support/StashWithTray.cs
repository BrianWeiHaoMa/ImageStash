using ImageStash.Capture;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Window;

namespace ImageStash.Tests.Support;

/// <summary>
/// The stash window's parts (<see cref="ListedStash"/>) with the tray menu on a <see cref="RecordingTray"/>, the
/// notifications that a shortcut became unavailable, raised on the parts' notifications above the tray, the
/// Settings page, the window's one footer busy list (<see cref="WindowBusy"/>) and Quit composed through
/// <see cref="QuitGuard"/> as the app composes them: the tray menu and the notifications told what becomes unavailable
/// and following before the shortcuts start, some combinations already another program's then; over a real store that
/// begins empty.
/// </summary>
public sealed class StashWithTray : IDisposable
{
    private StashWithTray(ListedStash listed, RecordingTray tray, QuitGuard quitGuard)
    {
        Listed = listed;
        Tray = tray;
        QuitGuard = quitGuard;
        FooterBusy = BusyOf(listed);
    }

    public ListedStash Listed { get; }

    public RecordingTray Tray { get; }

    public QuitGuard QuitGuard { get; }

    /// <summary>The window's one footer busy list, shared with <see cref="StashWindow"/> (G35, G36).</summary>
    public WindowBusy FooterBusy { get; }

    /// <summary>How many times the tray (Open ImageStash, a left-click, or an asking Quit) summoned the window.</summary>
    public int Summons { get; private set; }

    /// <summary>How many times the tray menu's closing kept the summoned window in front after an asking Quit.</summary>
    public int QuitKeepForwards { get; private set; }

    /// <summary>How many times the app's one quit ran (G3).</summary>
    public int Quits { get; private set; }

    /// <summary>
    /// Each ask for Settings, by the tray menu's Settings or a notification's Choose another, with the row it asked the
    /// page to open on, as the app's one ask takes it: the tray's, the first unavailable shortcut's (G33).
    /// </summary>
    public List<ShortcutAct?> SettingsAskedOn { get; } = [];

    /// <summary>Builds the window's one footer busy list over <paramref name="listed"/>.</summary>
    public static WindowBusy BusyOf(ListedStash listed) =>
        new(listed.Paste, listed.Import, listed.Handoff, listed.Deletion, listed.Renaming, listed.Editing, listed.Moving, listed.Transferring);

    /// <param name="held">Combinations another program holds from before the shortcuts start.</param>
    public static Task<StashWithTray> Open(params Shortcut[] held) => Open(held, opener: null, captureClock: null);

    /// <summary>Opens it as <see cref="Open(Shortcut[])"/> does, with a custom capture clock and clip opener for recording checks.</summary>
    public static async Task<StashWithTray> Open(IReadOnlyList<Shortcut> held, ClipOpener? opener, SteppedClock? captureClock)
    {
        var tray = new RecordingTray(toolTipLength: 127);
        StashWithTray? walked = null;
        QuitGuard? walkedQuit = null;
        var listed = await ListedStash.OpenWithTray(parts =>
            {
                void SummonFromTray()
                {
                    walked!.Summons++;
                    parts.WindowShowing.Seen(visible: true, minimised: false);
                    _ = parts.Summon();
                }

                var quit = new QuitGuard(
                    parts.Notices,
                    parts.Editing,
                    parts.Import,
                    parts.RecordClip,
                    SummonFromTray,
                    () => walked!.Quits++,
                    () => walked!.QuitKeepForwards++,
                    parts.Settings,
                    failure => App.SettingsWriteFailed(failure, parts.Notices, openPage: null),
                    parts.Listing,
                    parts.Moving,
                    parts.Transferring);
                walkedQuit = quit;
                return new TrayMenu(tray,
                    SummonFromTray,
                    () => _ = parts.Screenshot.Take(),
                    () => _ = parts.RecordClip.StartOrStop(),
                    () => _ = parts.StashClipboardImage.Stash(),
                    () => walked!.SettingsAskedOn.Add(walked.Listed.Shortcuts.FirstUnavailable),
                    quit.Request)
                {
                    QuitMenuClosed = quit.MenuClosed,
                };
            },
            parts => new ShortcutNotifications(parts.Notifications, act => walked!.SettingsAskedOn.Add(act)),
            held,
            opener,
            captureClock);
        walked = new StashWithTray(listed, tray, walkedQuit!);
        return walked;
    }

    /// <summary>Chooses Quit ImageStash from the tray menu and runs its menu-closed callback, as the tray seam does (G3, G34).</summary>
    public void ChooseQuit()
    {
        var entry = Tray.Entries.Single(entry => entry.Header == TrayMenu.QuitHeader);
        entry.Chosen();
        entry.MenuClosed?.Invoke();
    }

    /// <summary>The Settings page over the same shortcuts and settings.</summary>
    public SettingsPage Page() => Listed.Page();

    public void Dispose() => Listed.Dispose();
}
