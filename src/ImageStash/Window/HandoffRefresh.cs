using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// Clipboard refresh after a published Save, Revert, Rename, or Move (G17, G26, G27, G35): resolves and confirms all
/// remembered <c>LastWritten</c> identities in one Store call after <c>RunningAdoptions</c> clears, recovering stopped
/// unlisted Open with… adoptions/Undos or failing named while preserving <c>LastWritten</c>, and omitting only items
/// genuinely deleted or missing from the stash.
/// </summary>
public sealed partial class Handoff
{
    /// <summary>The refresh after a Save or a Rename of <paramref name="saved"/>, or after a Move when it is null: every item of the latest write.</summary>
    private async Task<Outcome> RefreshWritten(StashItem? saved)
    {
        await oneWriteAtATime.WaitAsync();
        try
        {
            // Read inside the gate: a copy that ran before it may have put other items there since the Save was asked for.
            var written = clipboard.LastWritten;
            if ((saved is null ? written.Count == 0 : !written.Contains(saved.Id)) || listing.Store is not { } store || !clipboard.StillHolds())
            {
                return Outcome.Done;
            }

            var subject = saved is null ? "the clipboard" : Subject([saved]);
            SetBusy(saved is null ? "Updating the clipboard…" : $"Updating {subject} on the clipboard…");
            var distinctIds = written.Distinct().ToList();
            // Single Store call after RunningAdoptions clears, holding NamesInHand across Content and WriteAgain.
            using var confirmed = await store.ConfirmByIds(distinctIds, RefreshAction, subject);
            // Only an item gone from the stash since is left out; one the store could not confirm (including a stopped
            // unlisted Open with… adoption or Undo whose recovery is still refused) stops the refresh, named, leaving
            // LastWritten untouched.
            if (confirmed.Items.FirstOrDefault(answer => !answer.Succeeded && answer.Failure.Reason != ItemFactChange.NotInStash) is { } unconfirmed)
            {
                return clipboard.StillHolds() ? Named(unconfirmed.Failure!) : Outcome.Done;
            }

            var current = confirmed.Items.Where(answer => answer.Succeeded).Select(answer => answer.Value!).ToList();
            if (saved is null ? current.Count == 0 : current.All(item => item.Id != saved.Id))
            {
                return Outcome.Done;
            }

            var content = await Content(current);
            if (!content.Succeeded)
            {
                return clipboard.StillHolds() ? Named(content.Failure) : Outcome.Done;
            }

            var again = await clipboard.WriteAgain(saved?.Id ?? current[0].Id, content.Value!, heldClipboardRetry);
            return again.Succeeded ? Outcome.Done : Named(again.Failure with { Action = RefreshAction, Subject = Subject(current) });
        }
        finally
        {
            SetBusy(null);
            oneWriteAtATime.Release();
        }
    }
}
