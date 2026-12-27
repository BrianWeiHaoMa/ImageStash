using ImageStash.Seams;

namespace ImageStash.Window;

/// <summary>
/// The stash window a click on a capture notification opens (G16), and its paste target (G8). When the click brought
/// the notification in front, the target is set as it gained focus, to the window that had focus just before the
/// notification, by G8's rule, held to the notification so that a report the seam hears late still names that window,
/// and the stash window then coming in front from the notification keeps it. When the platform refused the notification
/// the activation, the window comes as the tray's summon brings it, its target the window it gains focus from. Either way
/// the flyout stands where the card stood: above the tray, or on the display a card on another display stood on. Then the
/// editor on the card's item, with Trim's tool for Trim, or that item selected on All, an open preview closed first,
/// its typed name or tags committed before that (G19), while an open edit stays as it was left (G1). Nothing is pasted until Enter (N3).
/// </summary>
public sealed class NotificationOpening
{
    private readonly CaptureNotification captured;
    private readonly PasteTargetHolder pasteTarget;
    private readonly ITarget targets;
    private readonly Action<bool, Display?> summon;
    private readonly Editing editing;
    private readonly Action closePreview;
    private readonly Func<Func<bool>, Task<Outcome>> settleDraft;

    /// <param name="summon">
    /// The window shown as from the tray, the flyout above the tray icon or the pinned window brought forward: told true,
    /// its coming in front is the window's own and keeps the target; told false, the summon reads it as the tray's does;
    /// with the display the card stood on when another than the primary, the flyout opening there instead (G1).
    /// </param>
    /// <param name="settleDraft"><see cref="Preview.SettleDraft"/>, run before All shows.</param>
    public NotificationOpening(CaptureNotification captured, PasteTargetHolder pasteTarget, ITarget targets, Action<bool, Display?> summon, Editing editing, Action closePreview,
        Func<Func<bool>, Task<Outcome>> settleDraft)
    {
        this.captured = captured;
        this.pasteTarget = pasteTarget;
        this.targets = targets;
        this.summon = summon;
        this.editing = editing;
        this.closePreview = closePreview;
        this.settleDraft = settleDraft;
        captured.OpenRequested += asked => _ = Open(asked);
    }

    private Task Open(CaptureOpening asked)
    {
        if (!captured.IsCurrent(asked.Replacements))
        {
            captured.CancelPendingShow(asked.ClickInput);
            return Task.CompletedTask;
        }

        if (asked.ClickInput is { } clickedAt && captured.WasSuperseded(clickedAt, asked.Replacements))
        {
            captured.CancelPendingShow(asked.ClickInput);
            return Task.CompletedTask;
        }

        var bodyClick = asked.Edit is null && !editing.IsOpen;
        if (asked.NotificationInFront)
        {
            // Read at click time (or now for direct callers), while the notification was in front (G8).
            pasteTarget.FromNotificationClick(targets, asked.TargetBefore);
        }

        // Record selection intent before summoning so summon's listing/recovery refreshes never overtake the card click
        // and immediate Enter waits for the clicked capture to settle (G1, G8, G16).
        var intent = bodyClick ? captured.BeginShowOnAll(asked.Item, asked.Replacements, asked.ClickInput) : null;
        try
        {
            // On both paths: the card's display is kept with the card, never read from what still shows (G16).
            summon(asked.NotificationInFront, asked.StoodOn);
            if (asked.Edit is { } edit)
            {
                intent?.Cancel();
                return editing.OpenFromNotification(edit);
            }

            if (editing.IsOpen)
            {
                if (intent is not null)
                {
                    intent.Cancel();
                }
                else
                {
                    captured.CancelPendingShow(asked.ClickInput);
                }

                return Task.CompletedTask;
            }

            return captured.ShowOnAll(asked.Item, closePreview, asked.Replacements, intent, settleDraft);
        }
        catch
        {
            if (intent is not null)
            {
                intent.Cancel();
            }
            else
            {
                captured.CancelPendingShow(asked.ClickInput);
            }

            throw;
        }
    }
}
