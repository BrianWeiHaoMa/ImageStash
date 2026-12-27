using ImageStash.Editor;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Quit ImageStash in the tray menu (G3, G16, F4): quits at once unless an edit holds unsaved changes (text still being
/// typed counted, a blank new text draft not), a recording has been started and its clip is not yet in the stash, an
/// import is still adding files, or a Move…, Export stash… or Import stash… has begun copying and not ended. Otherwise
/// nothing quits: the stash window comes forward as from the tray with one notice naming each of them (the edit by its
/// picture's name) and offering <see cref="QuitAnywayLabel"/>, which runs the app's one quit at once without asking again
/// unless new guarded work started since the notice was raised. On confirmed Quit, closes transfer admission, cancels
/// waiting or in-progress whole-stash transfers, and flushes any dirty settings before shutdown.
/// </summary>
public sealed class QuitGuard
{
    public const string Action = "Quit ImageStash";
    public const string QuitAnywayLabel = "Quit anyway";
    public const string QuittingReason = Files.HeldFileRetry.CancelledReason;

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
    private readonly Moving? moving;
    private readonly Transferring? transferring;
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
        Listing? listing = null,
        Moving? moving = null,
        Transferring? transferring = null)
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
        this.moving = moving;
        this.transferring = transferring;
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
        import.AddingBatchId,
        moving?.ActiveMoveId,
        transferring?.ActiveExportId,
        transferring?.ActiveImportId);

    private static bool HasNewWork(GuardedWork confirmed, GuardedWork current) =>
        (current.Edit is not null && current.Edit != confirmed.Edit)
        || (current.RecordingId is not null && current.RecordingId != confirmed.RecordingId)
        || (current.ImportBatchId is not null && current.ImportBatchId != confirmed.ImportBatchId)
        || (current.MoveId is not null && current.MoveId != confirmed.MoveId)
        || (current.ExportId is not null && current.ExportId != confirmed.ExportId)
        || (current.StashImportId is not null && current.StashImportId != confirmed.StashImportId);

    private static List<string> Unfinished(GuardedWork work)
    {
        var list = new List<string>(6);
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

        if (work.MoveId is not null)
        {
            list.Add("moving your stash");
        }

        if (work.ExportId is not null)
        {
            list.Add("exporting your stash");
        }

        if (work.StashImportId is not null)
        {
            list.Add("importing your stash");
        }

        return list;
    }

    private sealed record GuardedWork(
        (EditorSession Session, long ItemId, long DirtyGeneration)? Edit,
        long? RecordingId,
        long? ImportBatchId,
        long? MoveId,
        long? ExportId,
        long? StashImportId);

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
        if (listing is not null)
        {
            listing.Quitting = true;
            listing.WholeStashActBegun = true;
        }

        editing.StopAcceptingForQuit();
        recordClip.StopAcceptingForQuit();
        moving?.CancelForQuit();
        transferring?.CancelForQuit();
        if (keeper is null || !keeper.HasPendingWrite)
        {
            quit();
            return;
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
