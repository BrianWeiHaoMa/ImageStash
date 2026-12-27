namespace ImageStash.Window;

/// <summary>
/// The preview's typed name or tags as a click on a capture card leaves them (G16, G19): committed as Enter would commit
/// them and answered by the store before the window shows the capture, and back in their field, with focus, when the store
/// refuses them, since the click then goes nowhere (G35).
/// </summary>
public sealed partial class Preview
{
    /// <summary>The latest commit <see cref="SettleDraft"/> made, which a second card's click meanwhile finds running.</summary>
    private Task<Outcome>? settling;

    /// <summary>
    /// Commits what is typed, and waits for a commit already running, until nothing is left to commit or
    /// <paramref name="stillFollowed"/> says the person has moved on; the refusal, already named by its own act, when the
    /// store refuses a draft. An Enter's own commit refused meanwhile is only waited for: it left nothing in its field.
    /// </summary>
    internal async Task<Outcome> SettleDraft(Func<bool> stillFollowed)
    {
        while (IsOpen && stillFollowed())
        {
            if (PendingCommit is { } running)
            {
                var answered = await running;
                if (!answered.Succeeded && ReferenceEquals(running, settling))
                {
                    return answered;
                }

                continue;
            }

            if (!HoldsTypedText)
            {
                break;
            }

            var draft = new Draft(name.HasEditedText ? PreviewField.Name : PreviewField.Tags,
                name.HasEditedText ? name.Text : tags.Field.Text, openings);
            if (CommitDraft() is not { } commit)
            {
                break;
            }

            settling = commit;
            var outcome = await commit;
            if (!outcome.Succeeded)
            {
                PutBack(draft);
                return outcome;
            }
        }

        return Outcome.Done;
    }

    /// <summary>
    /// The refused draft back in its field, unless something newer is typed or the preview has gone on without it: closed,
    /// closing, or opened again, as it is after a replaced stash, whose items reuse identities (G36).
    /// </summary>
    private void PutBack(Draft draft)
    {
        if (!IsOpen || ClosingAfterCommit || Covered || HoldsTypedText || draft.Opening != openings)
        {
            return;
        }

        if (draft.Field == PreviewField.Name)
        {
            name.EditAgain(draft.Text);
        }
        else
        {
            // Focus leaving an untouched name in edit would ask the store for that name again.
            name.StopEditing();
            tags.Field.TypeAgain(draft.Text);
        }
    }

    private sealed record Draft(PreviewField Field, string Text, int Opening);
}
