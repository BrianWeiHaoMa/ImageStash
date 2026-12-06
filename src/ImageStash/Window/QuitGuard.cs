using ImageStash.Editor;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Quit ImageStash in the tray menu (G3, G16, F4): quits at once unless an edit holds unsaved changes (text still being
/// typed counted, a blank new text draft not), a recording has been started and its clip is not yet in the stash, or an
/// import is still adding files. Otherwise nothing quits: the stash window comes forward as from the tray with one
/// notice naming each of them (the edit by its picture's name) and offering <see cref="QuitAnywayLabel"/>, which runs
/// the app's one quit at once without asking again. When dirty settings remain, flushes them before shutdown while
/// blocking re-entry and newly started protected acts and delivering any flush failure synchronously on the live UI thread.
/// </summary>
public sealed class QuitGuard
{
    public const string Action = "Quit ImageStash";
    public const string QuitAnywayLabel = "Quit anyway";
    public const string QuittingReason = "ImageStash is quitting";

    private readonly Notices notices;
    private readonly Editing editing;
    private readonly Import import;
    private readonly RecordClip recordClip;
    private readonly Action summon;
    private readonly Action keepForward;
    private readonly Action quit;
    private readonly SettingsKeeper? keeper;
    private readonly Action<Failure>? onFlushFailure;
    private readonly Listing? listing;
    private bool quitting;
    private bool asked;
    private Task? flushing;

    public QuitGuard(
        Notices notices,
        Editing editing,
        Import import,
        RecordClip recordClip,
        Action summon,
        Action quit,
        Action? keepForward = null,
        SettingsKeeper? keeper = null,
        Action<Failure>? onFlushFailure = null,
        Listing? listing = null)
    {
        this.notices = notices;
        this.editing = editing;
        this.import = import;
        this.recordClip = recordClip;
        this.summon = summon;
        this.quit = quit;
        this.keepForward = keepForward ?? (() => { });
        this.keeper = keeper;
        this.onFlushFailure = onFlushFailure;
        this.listing = listing;
    }

    /// <summary>True once Quit has been accepted (either flushing dirty settings or shutting down).</summary>
    public bool Quitting => quitting;

    /// <summary>Completes once any dirty-settings Quit flush has finished and invoked shutdown.</summary>
    public Task Flushing => flushing ?? Task.CompletedTask;

    /// <summary>Handles Quit ImageStash from the tray menu on the UI thread.</summary>
    public void Request()
    {
        if (quitting)
        {
            return;
        }

        var snapshot = CaptureWork();
        var unfinished = Unfinished(snapshot);
        if (unfinished.Count == 0)
        {
            asked = false;
            QuitOnce();
            return;
        }

        asked = true;
        summon();
        RaiseNotice(snapshot, unfinished);
    }

    private void RaiseNotice(GuardedWork snapshot, IReadOnlyList<string> unfinished)
    {
        using var acting = UserAct.Begin(Action);
        notices.Raise(
            Words(unfinished),
            namesAProblem: true,
            button: new NoticeButton(QuitAnywayLabel, () =>
            {
                ConfirmQuit(snapshot);
                return Task.CompletedTask;
            }));
    }

    private void ConfirmQuit(GuardedWork confirmed)
    {
        if (quitting)
        {
            return;
        }

        // Revalidate guarded work so any edit, recording, or file-adding import started or newly dirtied since the
        // sticky notice was raised is named before quitting instead of terminated unwarned (G3).
        var current = CaptureWork();
        if (HasNewWork(confirmed, current))
        {
            RaiseNotice(current, Unfinished(current));
            return;
        }

        QuitOnce();
    }

    /// <summary>Runs once the tray menu has closed after Quit ImageStash: keeps the summoned window in front when Quit asked (G1, G3, G34).</summary>
    public void MenuClosed()
    {
        if (asked && !quitting)
        {
            asked = false;
            keepForward();
        }
    }

    private GuardedWork CaptureWork() => new(
        editing.Session is { WouldLoseChanges: true } session ? (session, session.Item.Id, session.DirtyGeneration) : null,
        recordClip.ActiveRecordingId,
        import.AddingBatchId);

    private static bool HasNewWork(GuardedWork confirmed, GuardedWork current) =>
        (current.Edit is not null && current.Edit != confirmed.Edit)
        || (current.RecordingId is not null && current.RecordingId != confirmed.RecordingId)
        || (current.ImportBatchId is not null && current.ImportBatchId != confirmed.ImportBatchId);

    private static List<string> Unfinished(GuardedWork work)
    {
        var list = new List<string>(3);
        if (work.Edit is { } edit)
        {
            list.Add($"your unsaved edit of {Notices.Describe([edit.Session.Item])}");
        }

        if (work.RecordingId is not null)
        {
            list.Add("a recording in progress");
        }

        if (work.ImportBatchId is not null)
        {
            list.Add("an import in progress");
        }

        return list;
    }

    private sealed record GuardedWork((EditorSession Session, long ItemId, long DirtyGeneration)? Edit, long? RecordingId, long? ImportBatchId);

    private static string Words(IReadOnlyList<string> unfinished)
    {
        var joined = unfinished.Count switch
        {
            1 => unfinished[0],
            _ => string.Join(", ", unfinished.Take(unfinished.Count - 1)) + " and " + unfinished[^1],
        };
        return $"Quitting now would end {joined}.";
    }

    private void QuitOnce()
    {
        if (quitting)
        {
            return;
        }

        quitting = true;
        if (keeper is null || !keeper.HasPendingWrite)
        {
            quit();
            return;
        }

        if (listing is not null)
        {
            listing.Quitting = true;
            listing.WholeStashActBegun = true;
        }

        flushing = FlushAndQuit();
    }

    private async Task FlushAndQuit()
    {
        var outcome = await keeper!.Flush();
        if (!outcome.Succeeded)
        {
            onFlushFailure?.Invoke(outcome.Failure);
        }

        quit();
    }
}
