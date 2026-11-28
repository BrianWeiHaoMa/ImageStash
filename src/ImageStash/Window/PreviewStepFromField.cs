namespace ImageStash.Window;

/// <summary>Which editable field of the preview holds focus when a step starts, and keeps it on the item stepped to (G19).</summary>
public enum PreviewField
{
    None,
    Name,
    Tags,
}

/// <summary>
/// The one home for stepping the preview from inside a field or by ‹ › (G19): PageDown and PageUp from the name field or
/// tag box, and a click on ‹ or › from anywhere in the preview, all commit what is typed through <see cref="Preview.CommitDraft"/>
/// and keep focus in the same field on the item stepped to (the name in edit with its text selected, or the tag box);
/// stepping from outside a field leaves focus on the picture; at either end of the list the step does nothing and leaves
/// the field untouched.
/// </summary>
public sealed class PreviewStepFromField
{
    private readonly PreviewStepClicks clicks;
    private readonly Func<Task<Outcome>?> commitDraft;
    private readonly Func<PreviewField> activeField;
    private readonly Action<PreviewField> focusField;

    public PreviewStepFromField(
        PreviewStepClicks clicks,
        Func<Task<Outcome>?> commitDraft,
        Func<PreviewField> activeField,
        Action<PreviewField> focusField)
    {
        this.clicks = clicks;
        this.commitDraft = commitDraft;
        this.activeField = activeField;
        this.focusField = focusField;
    }

    /// <summary>Which field keeps focus on the item stepped to when stepping from <paramref name="place"/>.</summary>
    public static PreviewField FieldFor(KeyPlace place) => place switch
    {
        KeyPlace.PreviewName => PreviewField.Name,
        KeyPlace.PreviewTags => PreviewField.Tags,
        _ => PreviewField.None,
    };

    /// <summary>Whether a step from a field or button is currently waiting on a commit.</summary>
    public bool InFlight => !clicks.Idle;

    /// <summary>
    /// Steps <paramref name="way"/> from the field currently active (for a click on ‹ or ›) or from <paramref name="fromField"/>
    /// when given (for PageDown / PageUp): commits any draft first through <see cref="Preview.CommitDraft"/>, moves to the
    /// next item, and restores focus to that same field on the item stepped to.
    /// </summary>
    public Task Step(StepWay way, PreviewField? fromField = null) =>
        clicks.Click(way, commitDraft, () => fromField ?? activeField(), focusField);
}
