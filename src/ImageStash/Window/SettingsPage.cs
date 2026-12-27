using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// The Settings page's model, F4's one separate page (G32): G32's rows, the shortcuts first and the whole stash's export
/// and import last, with the running build at its foot (<see cref="VersionLine"/>), each value read from the settings
/// in effect whenever it is asked, so a page opened again later shows what holds then; the four shortcuts as
/// press-to-record fields (<see cref="ShortcutRecording"/>), one recording at a time, each remap registered and written
/// by the shortcuts (G33) and each row off F5's default offering Reset, which sets the default as a remap would; each
/// other change taking effect at once and written through the one settings keeper (State:
/// Settings): Also copy, the cap and the pointer, which the next capture reads; Theme and Look, applied to every window
/// now (F10, G32); the thumbnail size, which the grid takes at once and whose steps in the grid the page shows while open
/// (G6, G32); where a search looks, which a search showing in the stash window takes at once (G4, G32); Start with
/// Windows, set or cleared through its seam now (F1); Open folder, which asks the platform's file
/// browser for the stash folder; and Move…, which carries the stash to a chosen empty folder (G30), the row showing the
/// Move's busy state and the folder it started from until it has ended, and every other row taking no change meanwhile
/// (R9); Export stash… and Import stash…, which carry the whole stash and the settings that travel into one file and
/// back (G36), each row showing its busy state and what it did, the import's offer inside its row (F4), and every row
/// taking no change while either runs. A row's act that fails is shown under that row as the failure's sentence, unchanged,
/// until that row's next outcome; a write of the settings still refused after its retry is shown at the top until the
/// next change, which writes them again (G35). It builds no control: <see cref="SettingsWindow"/> draws it, and the
/// portable checks drive it.
/// </summary>
public sealed class SettingsPage
{
    // The shortcut rows are named as the tray menu names their acts.
    public const string OpenTitle = TrayMenu.OpenHeader;
    public const string TakeScreenshotTitle = TrayMenu.TakeScreenshotHeader;
    public const string RecordClipTitle = TrayMenu.RecordClipHeader;
    public const string StashClipboardImageTitle = TrayMenu.StashClipboardImageHeader;
    public const string AlsoCopyTitle = "Also copy it to the clipboard";
    public const string MaximumLengthTitle = "Maximum length";
    public const string RecordPointerTitle = "Record the mouse pointer";
    public const string StashFolderTitle = "Where your stash is stored";
    public const string ExportTitle = "Export your stash";
    public const string ImportTitle = "Import a stash";
    public const string StartWithWindowsTitle = "Start with Windows";
    public const string HardwareAccelerationTitle = "Hardware acceleration";
    public const string ThemeTitle = "Theme";
    public const string ThumbnailSizeTitle = "Thumbnail size";
    public const string SearchLooksInTitle = "Search looks in";

    /// <summary>The stash location row's second button, beside Open folder, and its automation name (G32).</summary>
    public const string MoveWords = "Move…";

    /// <summary>The Export row's button and its automation name, G32's title, so it never reads as Import files… (G12).</summary>
    public const string ExportWords = "Export stash…";

    /// <summary>The Import row's button and its automation name, G32's title (G12, G36).</summary>
    public const string ImportWords = "Import stash…";

    /// <summary>The offer's first button, which runs Export stash… and comes back to the offer, and its automation name (G36).</summary>
    public const string ExportFirstWords = "Export current stash first…";

    /// <summary>The offer's confirming button, inside the Import row, and its automation name (G36, F4); never the invited choice.</summary>
    public const string ConfirmImportWords = "Replace";

    /// <summary>The offer's cancelling button, inside the Import row, and its automation name.</summary>
    public const string CancelImportWords = "Cancel";

    /// <summary>What the page says beside the start's read failure: the keeper writes nothing then, so nothing here is kept.</summary>
    public const string NotKept = "Changes made here last until ImageStash quits; the settings file is left as it is.";

    /// <summary>The quiet line under Hardware acceleration while the chosen value differs from the mode this run started with (G32).</summary>
    public const string HardwareAccelerationRestartWords = "Restart ImageStash for this change to take effect.";

    /// <summary>Row warning while a Hardware acceleration change failed to save and differs from what settings.json will use next start (G32, G35).</summary>
    public static string HardwareAccelerationUnsavedWords(bool savedOn) => savedOn
        ? "This change is not saved yet; ImageStash will still start with hardware acceleration on until settings.json is saved."
        : "This change is not saved yet; ImageStash will still start with hardware acceleration off until settings.json is saved.";

    /// <summary>The short list of recording lengths offered, in seconds (L2), 30 among them as G32's default.</summary>
    public static readonly IReadOnlyList<int> Lengths = [10, 15, 30, 60];

    /// <summary>Theme's three choices (G32, F10).</summary>
    public static readonly IReadOnlyList<(Theme Theme, string Words)> Themes = [(Theme.System, "Use system setting"), (Theme.Light, "Light"), (Theme.Dark, "Dark")];

    /// <summary>Where a search looks: its two choices, the default first (G4, G32).</summary>
    public static readonly IReadOnlyList<(SearchLooksIn Choice, string Words)> SearchLooksInChoices =
        [(SearchLooksIn.ChosenScopeFirst, "The chosen scope first"), (SearchLooksIn.WholeStash, "Your whole stash")];

    /// <summary>The grid's five thumbnail sizes, smallest first (G6, G32).</summary>
    public static readonly IReadOnlyList<(ThumbnailSize Size, string Words)> ThumbnailSizes =
        [(ThumbnailSize.Small, "Small"), (ThumbnailSize.Medium, "Medium"), (ThumbnailSize.Large, "Large"), (ThumbnailSize.ExtraLarge, "Extra large"), (ThumbnailSize.Huge, "Huge")];

    // G32 lists what the page holds and no order: the everyday rows first, where a search looks in a group of its own after
    // the shortcuts, one group for what a capture does, and the act that replaces the whole stash last, away from them.
    private static readonly IReadOnlyList<SettingRow> OptionRows =
    [
        new("Shortcuts", OpenTitle, "From any app. Opens at your text cursor."),
        new("Shortcuts", TakeScreenshotTitle, "Drag over a region; it is saved to the stash when you release"),
        new("Shortcuts", RecordClipTitle, "Drag over a region, then Record; the same shortcut starts and stops it"),
        new("Shortcuts", StashClipboardImageTitle, "Save the image you just copied, without opening anything"),
        new("Search", SearchLooksInTitle, "Whether a search lists the scope you are in first, then the rest of your stash, or everything as one list"),
        new("Screenshots and recordings", AlsoCopyTitle, "So you can paste it right away with Ctrl+V"),
        new("Screenshots and recordings", MaximumLengthTitle, "Recording stops on its own after this"),
        new("Screenshots and recordings", RecordPointerTitle, null),
        new("Appearance and startup", ThemeTitle, null),
        new("Appearance and startup", ThumbnailSizeTitle, "Ctrl and the mouse wheel, or Ctrl with + or -, change it over the pictures too"),
        new("Appearance and startup", StartWithWindowsTitle, "Start ImageStash when you sign in, so its shortcuts always work"),
        new("Appearance and startup", HardwareAccelerationTitle, "Use your GPU to draw ImageStash's windows. Turn off to use the CPU if windows appear blank or transparent."),
        new("Your stash", StashFolderTitle, "A plain folder you can open. If it sits in a folder synced between PCs, use it from one PC at a time."),
        new("Move to another PC", ExportTitle, "One file with every item and the settings that travel, to take your stash to another PC"),
        new("Move to another PC", ImportTitle, "Replaces your stash and those settings with an export's. " + Window.ImportOffer.ReplacedFilesWords),
    ];

    private readonly SettingsKeeper keeper;
    private readonly SettingsLoad load;
    private readonly ILocations locations;
    private readonly IStartWithWindows startWithWindows;
    private readonly IDialogsAndExplorer dialogs;
    private readonly Action<Theme> applyTheme;
    private readonly string executablePath;
    private readonly GlobalShortcuts shortcuts;
    private readonly Moving moving;
    private readonly Transferring transferring;
    private readonly ThumbnailSizing thumbnails;
    private readonly Listing listing;
    private readonly Notices? closedNotices;
    private readonly Dictionary<string, Failure> warnings = [];
    private Failure? writeFailure;
    private string? moved;

    /// <param name="load">The start's read of the settings file, whose failure the page names while nothing is written.</param>
    /// <param name="shortcuts">The global shortcuts, which the shortcut fields remap and whose changes the page follows until <see cref="Close"/>.</param>
    /// <param name="moving">Move…, whose state the page follows until <see cref="Close"/>; a Move goes on when the page closes.</param>
    /// <param name="transferring">Export stash… and Import stash…, whose state the page follows until <see cref="Close"/>; either goes on when the page closes.</param>
    /// <param name="thumbnails">The grid's thumbnail size, which the page chooses through and follows until <see cref="Close"/>.</param>
    /// <param name="listing">The stash window's listing, which a change of where a search looks lists its search again at once.</param>
    /// <param name="applyTheme">Gives every window the theme at once (F10).</param>
    /// <param name="executablePath">What Start with Windows registers: the running executable (F1).</param>
    public SettingsPage(SettingsKeeper keeper, SettingsLoad load, GlobalShortcuts shortcuts, ILocations locations, IStartWithWindows startWithWindows, IDialogsAndExplorer dialogs,
        Moving moving, Transferring transferring, ThumbnailSizing thumbnails, Listing listing, Action<Theme> applyTheme, string executablePath, Notices? closedNotices = null)
    {
        this.listing = listing;
        this.moving = moving;
        this.transferring = transferring;
        this.thumbnails = thumbnails;
        this.keeper = keeper;
        this.load = load;
        this.shortcuts = shortcuts;
        this.locations = locations;
        this.startWithWindows = startWithWindows;
        this.dialogs = dialogs;
        this.applyTheme = applyTheme;
        this.executablePath = executablePath;
        this.closedNotices = closedNotices;
        ShortcutFields =
        [
            new(ShortcutAct.Open, OpenTitle, shortcuts, EndOtherRecordings, RaiseChanged),
            new(ShortcutAct.Screenshot, TakeScreenshotTitle, shortcuts, EndOtherRecordings, RaiseChanged),
            new(ShortcutAct.Record, RecordClipTitle, shortcuts, EndOtherRecordings, RaiseChanged),
            new(ShortcutAct.StashClipboardImage, StashClipboardImageTitle, shortcuts, EndOtherRecordings, RaiseChanged),
        ];
        shortcuts.Changed += ShortcutsChanged;
        moving.Changed += RaiseChanged;
        transferring.Changed += RaiseChanged;
        thumbnails.Changed += ThumbnailSizeChanged;
        keeper.StartWithWindowsCompleted += OnStartWithWindowsCompleted;
        keeper.WriteSettled += OnKeeperWriteSettled;
        if (keeper.DetachedStartWithWindowsFailure is { } detachedFailure)
        {
            warnings[StartWithWindowsTitle] = detachedFailure;
        }
    }

    /// <summary>Raised after a row's value or warning changed, on the thread that changed it, the UI thread.</summary>
    public event Action? Changed;

    /// <summary>G32's rows in the page's order, each with its group; a row's title is its control's automation name.</summary>
    public IReadOnlyList<SettingRow> Rows => OptionRows;

    /// <summary>The quiet line at the page's foot naming the running build, as its release is named, and nothing else (N2, N8).</summary>
    public static string VersionLine => $"ImageStash {RunningBuild.Version}";

    /// <summary>The four shortcut fields, in F5's order, each named by its row's title.</summary>
    public IReadOnlyList<ShortcutRecording> ShortcutFields { get; }

    internal bool ShortcutsPaused => shortcuts.Paused;

    internal void ResumeShortcuts() => shortcuts.ResumePaused();

    /// <summary>The field of the row titled <paramref name="title"/>, or null for a row of another kind.</summary>
    public ShortcutRecording? ShortcutField(string title) => ShortcutFields.FirstOrDefault(field => field.Title == title);

    /// <summary>The field of <paramref name="act"/>'s shortcut, on whose row Settings opens while it is unavailable (G33).</summary>
    public ShortcutRecording ShortcutField(ShortcutAct act) => ShortcutFields.Single(field => field.Act == act);

    /// <summary>
    /// Why the settings file could not be read at start, while that holds: the defaults stand in, and the keeper writes
    /// nothing, so a change here takes effect for this run only (G35). Null when the file was read.
    /// </summary>
    public Failure? ReadFailure => load.AsSaved ? null : load.Failure;

    /// <summary>The last write of the settings that was still refused after its retry, until the next change writes them again (G35).</summary>
    public Failure? WriteFailure => writeFailure ?? keeper.LastWriteFailure;

    public bool AlsoCopyCapture => keeper.Current.AlsoCopyCapture;

    public int RecordingMaxSeconds => keeper.Current.RecordingMaxSeconds;

    /// <summary>
    /// The lengths offered, shortest first: <see cref="Lengths"/>, and the value in effect when the list lacks it, so a
    /// length another build or a hand wrote is shown as it is and rewritten only when the user picks another.
    /// </summary>
    public IReadOnlyList<int> RecordingLengths =>
        Lengths.Contains(RecordingMaxSeconds) ? Lengths : Lengths.Append(RecordingMaxSeconds).Order().ToList();

    public bool RecordPointer => keeper.Current.RecordPointer;

    /// <summary>
    /// Where the stash is: the folder Settings names, else the default location (F6); while a Move is asked, the folder it
    /// started from, since the settings take the new one the moment the switch is written, before the old folder is
    /// removed (R9).
    /// </summary>
    public string StashFolder => moving.Asked ? moving.From! : keeper.Current.StashFolder ?? locations.DefaultStashFolder;

    /// <summary>A Move is asked.</summary>
    public bool MoveAsked => moving.Asked;

    /// <summary>A Move, an export or an import is asked: every control of the page but its window's Close takes no change until it has ended.</summary>
    public bool WholeStashActAsked => moving.Asked || transferring.Asked;

    /// <summary>The line under the stash folder's path: the Move's busy state while one is asked, else what the last one said on success, or null.</summary>
    public string? MoveLine => moving.Asked ? moving.Busy : moved;

    /// <summary>The line under the Export row: the export's busy state while one is asked, else where the last one wrote its file, or null (G36).</summary>
    public string? ExportLine => transferring.ExportLine;

    /// <summary>The line under the Import row: the import's busy state while one is asked, else what the last one said on success, or null (G36).</summary>
    public string? ImportLine => transferring.ImportLine;

    /// <summary>The offer's words inside the Import row, with Export current stash first…, Replace and Cancel under them, while a chosen file waits for confirmation; else null (G36, F4).</summary>
    public string? ImportOffer => transferring.Offer?.Words;

    public bool StartWithWindows => keeper.Current.StartWithWindows;

    public bool HardwareAcceleration => keeper.Current.HardwareAcceleration;

    /// <summary>The Hardware acceleration mode currently persisted on disk for the next start (G32).</summary>
    public bool SavedHardwareAcceleration => keeper.Saved.HardwareAcceleration;

    private bool HardwareAccelerationUnsaved =>
        load.AsSaved && keeper.HasUnsavedWriteFailure && HardwareAcceleration != keeper.Saved.HardwareAcceleration;

    /// <summary>The quiet line under Hardware acceleration while the chosen or persisted next-start mode differs from the mode this run started with; else null (G32).</summary>
    public string? HardwareAccelerationLine =>
        // While the start could not read settings.json nothing is saved across a restart, so promising one would mislead (G35).
        load.AsSaved && (HardwareAcceleration != load.Settings.HardwareAcceleration || (keeper.HasUnsavedWriteFailure && keeper.Saved.HardwareAcceleration != load.Settings.HardwareAcceleration))
            ? HardwareAccelerationRestartWords
            : null;

    public Theme Theme => keeper.Current.Theme;

    public ThumbnailSize ThumbnailSize => thumbnails.Current;

    public SearchLooksIn SearchLooksIn => keeper.Current.SearchLooksIn;

    /// <summary>A length in the words the list shows it in.</summary>
    public static string LengthWords(int seconds) => seconds == 1 ? "1 second" : $"{seconds} seconds";

    /// <summary>The words under the row: a shortcut field's warning as guidance, else an unsaved Hardware acceleration notice, else the failure of the row's last act, or null.</summary>
    public string? WarningOf(string title) =>
        ShortcutField(title) is { } field ? field.WarningWords
        : title == HardwareAccelerationTitle && HardwareAccelerationUnsaved ? HardwareAccelerationUnsavedWords(keeper.Saved.HardwareAcceleration)
        : warnings.GetValueOrDefault(title)?.Sentence;

    /// <summary>Ends the recording in progress, if any, with nothing changed: the window lost the user's attention.</summary>
    public void CancelRecording()
    {
        foreach (var field in ShortcutFields)
        {
            field.Cancel();
        }
    }

    /// <summary>The page's window closed: a recording in progress ends unchanged, and the page stops following the shortcuts.</summary>
    public void Close()
    {
        CancelRecording();
        shortcuts.Changed -= ShortcutsChanged;
        moving.Changed -= RaiseChanged;
        transferring.Changed -= RaiseChanged;
        thumbnails.Changed -= ThumbnailSizeChanged;
        keeper.StartWithWindowsCompleted -= OnStartWithWindowsCompleted;
        keeper.WriteSettled -= OnKeeperWriteSettled;
    }

    /// <summary>Whether the next screenshot and recording are also put on the clipboard (G14, G15).</summary>
    public void SetAlsoCopyCapture(bool on)
    {
        Change(s => s with { AlsoCopyCapture = on });
        Changed?.Invoke();
    }

    /// <summary>The next recording's cap, one of <see cref="RecordingLengths"/> (G15).</summary>
    public void SetRecordingMaxSeconds(int seconds)
    {
        if (!RecordingLengths.Contains(seconds))
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The page offers no such length.");
        }

        Change(s => s with { RecordingMaxSeconds = seconds });
        Changed?.Invoke();
    }

    /// <summary>Whether the next recording draws the pointer (G15).</summary>
    public void SetRecordPointer(bool on)
    {
        Change(s => s with { RecordPointer = on });
        Changed?.Invoke();
    }

    /// <summary>Whether ImageStash uses GPU hardware acceleration from its next start (G32).</summary>
    public void SetHardwareAcceleration(bool on)
    {
        Change(s => s with { HardwareAcceleration = on });
        Changed?.Invoke();
    }

    /// <summary>Every window takes the theme now, and it is written (F10).</summary>
    public void SetTheme(Theme theme)
    {
        applyTheme(theme);
        Change(s => s with { Theme = theme });
        Changed?.Invoke();
    }

    /// <summary>The grid's thumbnail size, taken by the grid at once, through the one place that changes it (G32, G6).</summary>
    public void SetThumbnailSize(ThumbnailSize size) => thumbnails.Choose(size);

    /// <summary>
    /// Where a search looks, kept at once and taken at once by a search showing in the stash window (G32); the task ends
    /// once that search is listed again. Choosing the choice in effect changes nothing.
    /// </summary>
    public Task SetSearchLooksIn(SearchLooksIn choice)
    {
        if (!Enum.IsDefined(choice))
        {
            throw new ArgumentOutOfRangeException(nameof(choice), choice, "The page offers no such choice.");
        }

        if (choice == SearchLooksIn)
        {
            return Task.CompletedTask;
        }

        Change(s => s with { SearchLooksIn = choice });
        var listed = listing.SearchLooksInChanged();
        Changed?.Invoke();
        return listed;
    }

    /// <summary>
    /// Persists the choice in <c>settings.json</c> via <see cref="SettingsKeeper.ChangeNow"/> and updates the Run entry
    /// (F1, G28), serialized on the shared keeper across rapid toggles and window reopen: disabling writes <c>false</c>
    /// before calling <c>Clear</c> (leaving <c>Clear</c> uncalled if persistence fails); enabling sets the Run entry
    /// before persisting <c>true</c> so no crash window leaves the setting on without a Run entry. The outcome is drawn
    /// under the row once that write has landed (G35). While the start could not read the file the keeper writes
    /// nothing: the Run entry follows the choice at once, the choice holds until ImageStash quits (<see cref="NotKept"/>),
    /// and the row shows what the Run entry answered.
    /// </summary>
    public Task<Outcome> SetStartWithWindows(bool on)
    {
        using var acting = UserAct.Begin(StartWithWindowsTitle);
        var act = UserAct.Current;
        return keeper.RunStartWithWindows(() => ApplyStartWithWindowsAsync(on, act));
    }

    private async Task<Outcome> ApplyStartWithWindowsAsync(bool on, UserAct? act)
    {
        // No write to order the Run entry against: the keeper would only answer the read failure, which is not this row's.
        if (!load.AsSaved)
        {
            var applied = StartWithWindowsRule.Apply(on, startWithWindows, executablePath);
            Change(s => s with { StartWithWindows = on });
            ReportStartWithWindows(applied, writeSucceeded: false, act);
            return applied;
        }

        if (!on)
        {
            var written = await keeper.ChangeNow(s => s with { StartWithWindows = false });
            if (!written.Succeeded)
            {
                ReportStartWithWindows(written, writeSucceeded: false, act);
                return written;
            }

            var cleared = StartWithWindowsRule.Apply(false, startWithWindows, executablePath);
            ReportStartWithWindows(cleared, writeSucceeded: true, act);
            return cleared;
        }

        var wasOn = keeper.Current.StartWithWindows;
        var set = StartWithWindowsRule.Apply(true, startWithWindows, executablePath);
        var saved = await keeper.ChangeNow(s => s with { StartWithWindows = true });
        if (!saved.Succeeded)
        {
            Outcome outcome;
            if (!wasOn && set.Succeeded && !keeper.Current.StartWithWindows)
            {
                // Roll back the Run entry when Off -> On failed to save so sign-in matches settings.json (F1, G32).
                var rolledBack = StartWithWindowsRule.Apply(false, startWithWindows, executablePath);
                outcome = rolledBack.Succeeded ? saved : StartWithWindowsRule.RollbackFailed(saved.Failure, rolledBack.Failure);
            }
            else
            {
                outcome = !set.Succeeded ? set : saved;
            }

            ReportStartWithWindows(outcome, writeSucceeded: false, act);
            return outcome;
        }

        ReportStartWithWindows(set, writeSucceeded: true, act);
        return set;
    }

    private void ReportStartWithWindows(Outcome outcome, bool writeSucceeded, UserAct? act)
    {
        if (keeper.PublishStartWithWindowsOutcome(outcome, writeSucceeded) || outcome.Succeeded)
        {
            return;
        }

        if (closedNotices is not null)
        {
            using var acting = act is not null ? UserAct.Within(act) : UserAct.Begin(StartWithWindowsTitle);
            closedNotices.Raise(outcome.Failure);
        }
        else
        {
            keeper.NotifyDetachedFailure(outcome.Failure);
        }
    }

    private void OnStartWithWindowsCompleted(Outcome outcome, bool writeSucceeded)
    {
        if (writeSucceeded)
        {
            writeFailure = null;
        }

        Show(StartWithWindowsTitle, outcome);
    }

    private void OnKeeperWriteSettled()
    {
        if (!keeper.HasUnsavedWriteFailure)
        {
            writeFailure = null;
        }

        Changed?.Invoke();
    }

    /// <summary>Opens the stash folder in the platform's file browser, whether or not the stash opened (G32).</summary>
    public Outcome OpenFolder()
    {
        var outcome = dialogs.OpenFolder(StashFolder);
        Show(StashFolderTitle, outcome);
        return outcome;
    }

    /// <summary>
    /// Move… (G30, G32): a shortcut recording ended first, then the picker owned by <paramref name="owner"/>, the wait and
    /// the Move; its success said under the path, its refusal or failure on the row as every row's is (G35).
    /// </summary>
    public async Task<Outcome> Move(Avalonia.Controls.TopLevel owner)
    {
        CancelRecording();
        moved = null;
        var outcome = await moving.MoveTo(owner);
        moved = outcome.Succeeded && moving.MovedTo is { } folder ? Moving.MovedWords(folder) : null;

        Show(StashFolderTitle, outcome);
        return outcome;
    }

    /// <summary>
    /// Export stash… (G36): a shortcut recording ended first, then the save picker owned by <paramref name="owner"/>, the
    /// wait and the export; where the file is said under the row once written, a refusal or failure on the row (G35).
    /// </summary>
    public async Task<Outcome> Export(Avalonia.Controls.TopLevel owner)
    {
        CancelRecording();
        var outcome = await transferring.Export(owner);
        Show(ExportTitle, outcome);
        return outcome;
    }

    /// <summary>
    /// Import stash… (G36): a shortcut recording ended first, then the one-file picker owned by <paramref name="owner"/>
    /// and the file's summary; the offer shown inside the row (<see cref="ImportOffer"/>), a refusal on the row (G35).
    /// </summary>
    public async Task<Outcome> Import(Avalonia.Controls.TopLevel owner)
    {
        CancelRecording();
        var outcome = await transferring.ChooseArchive(owner);
        Show(ImportTitle, outcome);
        return outcome;
    }

    /// <summary>The offer's Replace: the replacement, its success said under the row, a failure on the row (G36, G35).</summary>
    public async Task<Outcome> ConfirmImport()
    {
        var outcome = await transferring.ConfirmImport();
        Show(ImportTitle, outcome);
        return outcome;
    }

    /// <summary>The offer's Cancel: the row at rest, nothing changed.</summary>
    public void CancelImport() => transferring.CancelImport();

    /// <summary>A write of the settings refused after its retry, which the keeper names (G35): shown at the top of the page.</summary>
    public void WriteFailed(Failure failure)
    {
        if (keeper.IsStaleWriteFailure(failure))
        {
            return;
        }

        writeFailure = failure;
        Changed?.Invoke();
    }

    /// <summary>A change through the one keeper, which writes every setting again, so an earlier refused write is no longer the last.</summary>
    private void Change(Func<Settings, Settings> change)
    {
        keeper.Change(change);
        writeFailure = null;
    }

    /// <summary>The page holds one recording at a time: a field beginning ends any other's first.</summary>
    private void EndOtherRecordings(ShortcutRecording beginning)
    {
        foreach (var field in ShortcutFields.Where(field => field != beginning))
        {
            field.Cancel();
        }
    }

    private void RaiseChanged() => Changed?.Invoke();

    /// <summary>The shortcuts changed, here or elsewhere: each field forgets what a Reset said of them as they were.</summary>
    private void ShortcutsChanged()
    {
        foreach (var field in ShortcutFields)
        {
            field.ShortcutsChanged();
        }

        Changed?.Invoke();
    }

    /// <summary>The size changed, here or by a step in the grid: written with every other setting again, so an earlier refused write is no longer the last.</summary>
    private void ThumbnailSizeChanged()
    {
        writeFailure = null;
        Changed?.Invoke();
    }

    private void Show(string title, Outcome outcome)
    {
        if (outcome.Succeeded)
        {
            warnings.Remove(title);
        }
        else
        {
            warnings[title] = outcome.Failure;
        }

        Changed?.Invoke();
    }
}

/// <summary>One row of the Settings page: its group's heading, its title, which names its control, and the line under the title.</summary>
public sealed record SettingRow(string Group, string Title, string? Description);
