using Avalonia.Controls;
using Avalonia.Input;
using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// The paste into the target, in its order (G8, G10, N3): the flyout hides as soon as the handoff is not refused and the
/// Enter that asked for it has come up, while the clipboard write runs on behind it; the target is brought to the front
/// and sent its one keystroke only once that write has completed; the use is recorded after the keystroke.
/// </summary>
public sealed partial class Handoff
{
    private readonly object activePasteGate = new();
    private readonly List<(HashSet<long> Ids, TaskCompletionSource Done)> activePastes = [];
    private readonly Dictionary<long, List<TaskCompletionSource>> activeItemMutations = [];

    /// <summary>
    /// Runs a same-item store file mutation (<see cref="CaptureNotification"/> Undo, <see cref="Renaming"/>) serialized
    /// against any active <see cref="Paste"/> on <paramref name="itemId"/> without blocking <c>StoreThread</c> or
    /// acquiring <c>oneWriteAtATime</c> (G8, G10, G16).
    /// </summary>
    internal async Task<T> DuringItemMutation<T>(long itemId, Func<Task<T>> mutation)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        while (true)
        {
            Task? paste;
            lock (activePasteGate)
            {
                paste = activePastes.FirstOrDefault(entry => entry.Ids.Contains(itemId)).Done?.Task;
                if (paste is null)
                {
                    if (!activeItemMutations.TryGetValue(itemId, out var list))
                    {
                        activeItemMutations[itemId] = list = [];
                    }

                    list.Add(done);
                    break;
                }
            }

            await paste;
        }

        try
        {
            return await mutation();
        }
        finally
        {
            lock (activePasteGate)
            {
                if (activeItemMutations.TryGetValue(itemId, out var list))
                {
                    list.Remove(done);
                    if (list.Count == 0)
                    {
                        activeItemMutations.Remove(itemId);
                    }
                }
            }

            done.TrySetResult();
        }
    }

    internal async Task DuringItemMutation(long itemId, Func<Task> mutation) =>
        await DuringItemMutation(itemId, async () => { await mutation(); return true; });

    private async Task<IDisposable> BeginActivePaste(IReadOnlyList<StashItem> items)
    {
        var ids = items.Select(item => item.Id).ToHashSet();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entry = (ids, done);
        while (true)
        {
            List<Task>? mutations = null;
            lock (activePasteGate)
            {
                foreach (var id in ids)
                {
                    if (activeItemMutations.TryGetValue(id, out var list))
                    {
                        mutations ??= [];
                        mutations.AddRange(list.Select(tcs => tcs.Task));
                    }
                }

                if (mutations is null)
                {
                    activePastes.Add(entry);
                    return new ActivePasteRelease(this, entry);
                }
            }

            await Task.WhenAll(mutations);
        }
    }

    private sealed class ActivePasteRelease(Handoff handoff, (HashSet<long> Ids, TaskCompletionSource Done) entry) : IDisposable
    {
        private bool released;

        public void Dispose()
        {
            lock (handoff.activePasteGate)
            {
                if (released)
                {
                    return;
                }

                released = true;
                handoff.activePastes.Remove(entry);
            }

            entry.Done.TrySetResult();
        }
    }
    /// <summary>
    /// The paste into <paramref name="target"/>. Refused by name, in the flyout, which stays: while the listing holds no
    /// store or a whole-stash act copies, and for the items the store's confirmation refuses (G8, G35). Otherwise the write
    /// starts, and, while the Enter that asked for it is still held, the paste waits within <see cref="PasteBound"/> for its
    /// release, so no other app is given the front while its repeats would reach it as Send (N3). Enter held past the
    /// bound, or an edit open (G2), hides nothing, activates nothing and sends nothing: the copy completes, and
    /// <see cref="Fallback"/>'s notification says so and why. Else <paramref name="hide"/>'s hide, without waiting for the
    /// write, which answers whether the flyout is hidden after it. Once the write has completed, Enter, the edit and the
    /// target are asked again, since the person may have pressed Enter, opened an edit or closed the app meanwhile; then the
    /// target is brought to the front and sent one paste keystroke. A window that is gone or cannot be sent input gets the
    /// copy that is made, then that notification, never a second write. A write that fails sends nothing and records
    /// nothing: behind a hidden flyout its failure is a notification where the fallback's would stand, since a notice in
    /// the window would wait for the next summon (G8, G35). One use is recorded after the keystroke, or once the copy alone is made (G10).
    /// The notification stands on the display <paramref name="hide"/> says the stash window stood on as the paste was
    /// asked (G16). A paste that hid the flyout starts the next summon clean in the scope it was left on once its use is
    /// recorded, unless the window was shown again meanwhile, whose search and selection are the person's; one the flyout
    /// stayed up through leaves that start to its next hide (G1, <c>HandoffEnding.cs</c>). The one-at-a-time gate is held
    /// from the write through the keystroke, so nothing else ImageStash writes lands on the clipboard before the target
    /// pastes it, and so are the items' file names, so no other item comes under them before then.
    /// </summary>
    public async Task<Outcome> Paste(TopLevel owner, IReadOnlyList<StashItem> items, PasteTarget target, PasteHide hide)
    {
        using var acting = UserAct.Begin(HandOverAct);
        // An Enter lost from sight while this paste runs may still be down; one lost before it began keeps nothing (N3, G8).
        using var watchingEnter = hide.HeldKeys?.Watching(Key.Enter);
        if (items.Count == 0)
        {
            return Outcome.Done;
        }

        var stoodOn = hide.StoodOn;
        var replacements = listing.Replacements;
        using var newWrite = TrackNewWrite();
        await oneWriteAtATime.WaitAsync();
        try
        {
            if (Refusal(items, Action, replacements) is { } refused)
            {
                return Named(refused);
            }

            // Serialize against same-item CaptureNotification.Undo and Renaming off StoreThread so ActivateAndPaste
            // never pastes a deleted or moved file path (G8, G10, G16).
            using var activePaste = await BeginActivePaste(items);
            if (Refusal(items, Action, replacements) is { } refusedAfterWait)
            {
                return Named(refusedAfterWait);
            }

            var store = listing.Store!;
            SetBusy($"Copying {Subject(items)} to the clipboard…");
            // Held through the keystroke: the target reads the files once it pastes.
            using var confirmed = await store.Confirm(items, Action);
            var current = Confirmed(items, confirmed);
            if (!current.Succeeded)
            {
                return Named(current.Failure);
            }

            // Decoding and encoding a large still takes a moment, which the flyout does not wait out.
            var writing = WriteCurrent(owner, current.Value!);
            if (await Kept(hide) is { } kept)
            {
                // The flyout stays, so a held Enter's repeats stay with ImageStash; its next hide starts the next summon clean, as a copy's does (G1).
                var copied = await writing;
                if (!copied.Succeeded)
                {
                    return Named(copied.Failure);
                }

                if (!clipboard.StillHolds())
                {
                    return ClipboardReplaced(target, hidden: false, stoodOn);
                }

                fallback.Raise(kept, target.AppName, stoodOn);
                if (replacements == listing.Replacements && ReferenceEquals(listing.Store, store))
                {
                    CleanStartAtNextHide();
                }

                await Record(items, store, replacements);
                return NotPasted(kept, target);
            }

            var reachable = targets.Confirm(target);
            var shownBefore = hide.TimesShown();
            var hidden = hide.Hide();
            var written = await writing;
            if (!written.Succeeded)
            {
                if (hidden)
                {
                    fallback.RaiseFailure(written.Failure, stoodOn);
                    return written.Failure;
                }

                return Named(written.Failure);
            }

            if (await Kept(hide) is { } since)
            {
                if (!clipboard.StillHolds())
                {
                    return ClipboardReplaced(target, hidden, stoodOn);
                }

                fallback.Raise(since, target.AppName, stoodOn);
                await Recorded(items, hidden, shownBefore, hide, store, replacements);
                return NotPasted(since, target);
            }

            if (reachable.Succeeded)
            {
                reachable = targets.Confirm(target);
            }

            if (!reachable.Succeeded)
            {
                if (!clipboard.StillHolds())
                {
                    return ClipboardReplaced(target, hidden, stoodOn);
                }

                fallback.Raise(reachable.Failure!.Reason, target.AppName, stoodOn);
                await Recorded(items, hidden, shownBefore, hide, store, replacements);
                return reachable;
            }

            SetBusy($"Bringing {target.AppName} to the front…");
            var pasted = await targets.ActivateAndPaste(target, PasteBound, clipboard.StillHolds);
            if (!pasted.Succeeded)
            {
                if (pasted.Failure!.Reason == PasteTargetReasons.ClipboardReplaced || !clipboard.StillHolds())
                {
                    return ClipboardReplaced(target, hidden, stoodOn);
                }

                fallback.Raise(pasted.Failure!.Reason, target.AppName, stoodOn);
            }

            await Recorded(items, hidden, shownBefore, hide, store, replacements);
            return pasted;
        }
        finally
        {
            SetBusy(null);
            oneWriteAtATime.Release();
        }
    }

    /// <summary>
    /// Why the window keeps the paste from the target now, or null: Enter still held past <see cref="PasteBound"/>, its
    /// release waited for meanwhile (N3), or an edit open (G2).
    /// </summary>
    private async Task<string?> Kept(PasteHide hide) =>
        !await LetGoInTime(Task.WhenAll(hide.OriginatingRelease, hide.CurrentRelease)) || !hide.CurrentRelease.IsCompleted
            ? PasteFallback.EnterHeld
            : hide.RefusalBeforePaste?.Invoke();

    /// <summary>Another program replaced the clipboard before the paste ran: never claim "Copied" or record a G10 use.</summary>
    private Outcome ClipboardReplaced(PasteTarget target, bool hidden, Display? stoodOn)
    {
        var failure = new Failure(PasteTargetReasons.Action, target.AppName, PasteTargetReasons.ClipboardReplaced);
        if (hidden)
        {
            fallback.RaiseFailure(failure, stoodOn);
            return failure;
        }

        return Named(failure);
    }

    /// <summary>The paste's outcome when <see cref="Kept"/> kept it: Enter held is said by the notification alone; an open edit declines it in the window too (G35).</summary>
    private Outcome NotPasted(string reason, PasteTarget target) => reason == PasteFallback.EnterHeld
        ? new Failure(PasteTargetReasons.Action, target.AppName, reason)
        : Named(Failure.Refusal(PasteTargetReasons.Action, target.AppName, reason));

    /// <summary>Whether <paramref name="letGo"/> completes within <see cref="PasteBound"/> on the handoff's clock: at once when it already has.</summary>
    private async Task<bool> LetGoInTime(Task letGo)
    {
        if (letGo.IsCompleted)
        {
            return true;
        }

        using var bound = new CancellationTokenSource();
        var first = await Task.WhenAny(letGo, Task.Delay(PasteBound, clock, bound.Token));
        await bound.CancelAsync();
        return first == letGo;
    }
}

/// <summary>
/// The window's part in a paste into a target (G8), and in a drag-out whose drop landed (G2): <see cref="Hide"/> hides the
/// flyout as the paste hides it and answers whether it is hidden after (G1, G2); <see cref="HeldKeys"/> are the keys the window holds down, an Enter among which the
/// paste waits to be let go before any other app is given the front (N3); with none, nothing is held.
/// </summary>
public sealed record PasteHide(Func<bool> Hide, PressOnce? HeldKeys = null)
{
    internal Task OriginatingRelease { get; init; } = Task.CompletedTask;
    internal Func<string?>? RefusalBeforePaste { get; init; }

    /// <summary>How many times the stash window has been shown; a change after the hide is a summon the person made (G1).</summary>
    internal Func<int> TimesShown { get; init; } = () => 0;

    /// <summary>The display the stash window stood on as the paste was asked; null when it is not known (G16).</summary>
    internal Display? StoodOn { get; init; }

    internal Task CurrentRelease => HeldKeys?.LetGo(Key.Enter) ?? Task.CompletedTask;

    // A release from a later press cannot validate the press whose release was never seen.
    internal PasteHide ForEnterPress() => this with { OriginatingRelease = CurrentRelease };
}
