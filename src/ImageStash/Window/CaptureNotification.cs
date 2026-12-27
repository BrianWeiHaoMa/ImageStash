using System.Runtime.CompilerServices;
using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>What a capture was, for the words its notification says (G13, G16).</summary>
public enum CaptureKind
{
    StashedClipboardImage,
    Screenshot,
    Recording,
}

/// <summary>A card's Edit, or its Trim, clicked: the editor asked for on the card's own item, with the Trim tool for Trim (G16).</summary>
public sealed record CaptureEdit(StashItem Item, bool Trim, int? Replacements = null);

/// <summary>
/// A card's click that opens the stash window on its item (G16): its Edit or Trim, the editor asked for, or a click
/// elsewhere on it, <see cref="Edit"/> null; and whether that click brought the notification in front, which the
/// platform may refuse.
/// </summary>
public sealed record CaptureOpening(StashItem Item, CaptureEdit? Edit, bool NotificationInFront)
{
    /// <summary>
    /// The display the card stood on when it was another than the primary, kept with the card from its raising, so an
    /// opening asked once the card has gone still names it; null for a card above the tray (G16).
    /// </summary>
    public Display? StoodOn { get; init; }

    /// <summary>The stash replacement generation when the card was raised, so a stale card never opens into a replaced stash (G36).</summary>
    public int? Replacements { get; init; }

    /// <summary>The window before the notification, captured at the click before any rename await (G8, G16).</summary>
    public HeldBefore? TargetBefore { get; init; }

    /// <summary>The listing input order recorded at the card click, before any rename await (G5, G16).</summary>
    public long? ClickInput { get; init; }
}

/// <summary>
/// The capture notification (G16), every capture's one entry, serving the cards of every stack: a notice of the
/// notifications above the tray, or, for a screenshot or a recording whose region was on another display, of that
/// display's own stack (<see cref="NotificationStacks"/>), so its time, its hover, its × and its Undo at most once are the
/// notices' own. It is raised only for an item Store has
/// committed and placed (R9); a capture that failed before or after its commit is named by its caller as a plain
/// failure instead. Its words are one rule (<see cref="Title"/>, <see cref="Line"/>, <see cref="Aside"/>): titled by
/// what was captured, in the stash; one line saying a recording's length, that it is on the clipboard and that Ctrl+V
/// pastes it only when ImageStash put it there, and the saved file's size once measured; for a stashed clipboard image
/// G13's sentence. Its Undo removes the item through Store, its file to the Recycle Bin (G29), empties the clipboard
/// when ImageStash's latest write there holds it and nothing has changed it since (G16), and records nothing else. It
/// never reads the clipboard (N9, R5), and a rename in its field rewrites it only through the handoff's guarded
/// refresh, as a rename in the window does (G17, G26). It is drawn as the capture card, with the picture, those words
/// and the name as a field, renamed through a rename path of its own
/// whose refusals are named above the tray, never only in the window, which may be hidden (G35); its Edit, or Trim for
/// a recording, asks the window that follows it for the editor on its item, a click elsewhere on it for the window on
/// that item, and the card goes at either click.
/// </summary>
public sealed class CaptureNotification
{
    private readonly NotificationStacks stacks;
    private readonly Listing listing;
    private readonly Handoff handoff;
    private readonly IQuietWindows quietWindows;
    private readonly TimeSpan heldFileRetry;
    private readonly Action<long>? itemRemoved;
    private readonly ITarget? targets;
    // The clipboard follows a card's rename as it follows the window's, through the one handoff (G17, G26); its refusals
    // stand above the tray, as every failure does.
    private readonly Renaming renaming;

    private readonly ConditionalWeakTable<Notice, CaptureCardWords> shownWords = [];
    private readonly Lock clipboardClaimsGate = new();
    private readonly List<TrackedClipboardClaim> clipboardClaims = [];
    private int undoing;

    public CaptureNotification(
        NotificationStacks stacks, Listing listing, Handoff handoff, IQuietWindows quietWindows, TimeSpan heldFileRetry,
        Action<long>? itemRemoved = null, Func<long, IDisposable>? trackItemChange = null, ITarget? targets = null)
    {
        this.stacks = stacks;
        this.listing = listing;
        this.handoff = handoff;
        this.quietWindows = quietWindows;
        this.heldFileRetry = heldFileRetry;
        this.itemRemoved = itemRemoved;
        this.targets = targets;
        renaming = new Renaming(listing, stacks.Tray, handoff, trackItemChange);
        handoff.ClipboardClaimChanged += RetireStaleClipboardClaims;
    }

    /// <summary>Said on the line only for a capture ImageStash put on the clipboard (G16).</summary>
    public const string OnClipboard = "On the clipboard";

    /// <summary>Said beside <see cref="OnClipboard"/>: the paste keystroke that takes it from there.</summary>
    public const string PastesIt = "Ctrl+V pastes it";

    /// <summary>The cards' one rename path, its refusals named above the tray; a Move waits for it (State: Move).</summary>
    public Renaming Renaming => renaming;

    /// <summary>
    /// A card's Undo is running, from its click until its removal and the clipboard's emptying have answered: one change,
    /// which Move, Export stash… and Import stash… wait for, though its card has already gone (G36, State: Move).
    /// </summary>
    public bool Undoing => Volatile.Read(ref undoing) > 0;

    /// <summary>Raised whenever <see cref="Undoing"/> may have changed.</summary>
    public event Action? Changed;

    /// <summary>A click into a card's name field brought the notification in front: ImageStash gained focus (G8).</summary>
    public event Action? FieldTookFocus;

    /// <summary>A card's Edit or Trim was clicked, or the card outside its field and buttons (G16).</summary>
    public event Action<CaptureOpening>? OpenRequested;

    /// <summary>Whether <paramref name="replacements"/> still matches the live stash (G36).</summary>
    internal bool IsCurrent(int? replacements) => replacements is null || TagLists.IsSameStash(listing, replacements.Value);

    /// <summary>A card's click that opens the stash window, as the card asks it (G16).</summary>
    public void Open(CaptureOpening asked)
    {
        if (!IsCurrent(asked.Replacements) || OpenRequested is null)
        {
            CancelPendingShow(asked.ClickInput);
            return;
        }

        OpenRequested.Invoke(asked);
    }

    /// <summary>
    /// The card's button for the editor (G16): Trim for a recording, a recording of one image included, since the card
    /// names the act and not the frames; Edit for the rest.
    /// </summary>
    public static string EditLabel(CaptureKind kind) => kind == CaptureKind.Recording ? "Trim" : "Edit";

    /// <summary>The card's title (G16): what was captured, and that it is in the stash, in one line of the card's column.</summary>
    public static string Title(CaptureKind kind) => kind switch
    {
        CaptureKind.Screenshot => "Screenshot stashed",
        CaptureKind.Recording => "Recording stashed",
        _ => "Clipboard image stashed",
    };

    /// <summary>
    /// The card's one line of facts (G16, G24), each part only when known, joined so no separator is left hanging: a
    /// recording's length first; that it is on the clipboard and that Ctrl+V pastes it, only when ImageStash put it
    /// there; then the saved file's measured size. Empty when none is known.
    /// </summary>
    public static string Line(long? lengthMs, bool onClipboard, long? fileBytes)
    {
        var parts = new List<string>();
        if (lengthMs is { } length)
        {
            parts.Add(ClipLength.Words(length));
        }

        if (onClipboard)
        {
            parts.Add(OnClipboard);
            parts.Add(PastesIt);
        }

        if (fileBytes is { } bytes)
        {
            parts.Add(FileSize.Words(bytes));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>What a stashed clipboard image's card says whole, on lines of its own: G13's sentence; null for the rest.</summary>
    public static string? Aside(CaptureKind kind) => kind == CaptureKind.StashedClipboardImage ? Import.StillOnly : null;

    /// <summary>
    /// The notice's own words, which the notification's window takes as its title and UI Automation reads: the card's
    /// title naming the item, then its line as known when it is raised (the size, measured later, aside), then
    /// <see cref="Aside"/>.
    /// </summary>
    public static string NoticeText(StashItem item, CaptureKind kind, bool onClipboard, long? lengthMs)
    {
        var said = new List<string> { $"{Title(kind)}: {Notices.Describe([item])}." };
        if (Line(lengthMs, onClipboard, fileBytes: null) is { Length: > 0 } line)
        {
            said.Add(line + ".");
        }

        if (Aside(kind) is { } aside)
        {
            said.Add(aside);
        }

        return string.Join(" ", said);
    }

    /// <summary>
    /// The card of <paramref name="item"/>, raised in the stack of <paramref name="on"/>, the display a screenshot's or a
    /// recording's region was on: above the tray for the primary display or none, as for Stash clipboard image, which is
    /// taken on no display (G13, G16).
    /// </summary>
    public void Raise(StashItem item, CaptureKind kind, bool onClipboard, long? lengthMs, Display? on = null)
    {
        var verifiedOnClipboard = onClipboard && (!handoff.HasWrittenClipboard || handoff.HoldsCapture(item.Id));
        var backedByWrite = verifiedOnClipboard && handoff.HasWrittenClipboard;
        TrackedClipboardClaim? claim = null;
        var replacements = listing.Replacements;
        CaptureCardWords words = null!;
        words = new CaptureCardWords(kind, verifiedOnClipboard, lengthMs, raisedAsStill: !item.Facts.Animated,
            verifyClipboardAtDisplay: backedByWrite ? () => VerifyClaimAtDisplay(claim, words, item.Id, replacements) : null);
        var trim = kind == CaptureKind.Recording;
        var stack = stacks.On(on);
        // The notice's words name the item; its card shows the name in its field instead, so a rename shows there.
        var raised = stack.Raise(NoticeText(item, kind, verifiedOnClipboard, lengthMs), "Undo", () => Undo(item.Id, stack, replacements),
            card: (notice, notices) =>
            {
                var current = listing.Items.FirstOrDefault(listed => listed.Id == item.Id) ?? item;
                return new CaptureCard(notice, notices, current, words, listing, renaming, quietWindows, heldFileRetry,
                    () => FieldTookFocus?.Invoke(),
                    (shown, inFront, targetBefore, clickInput) => Open(new CaptureOpening(shown, new CaptureEdit(shown, trim, replacements), inFront) { StoodOn = stacks.DisplayOf(notices), Replacements = replacements, TargetBefore = targetBefore, ClickInput = clickInput }),
                    (shown, inFront, targetBefore, clickInput) => Open(new CaptureOpening(shown, null, inFront) { StoodOn = stacks.DisplayOf(notices), Replacements = replacements, TargetBefore = targetBefore, ClickInput = clickInput }),
                    replacements, targets);
            });
        shownWords.AddOrUpdate(raised, words);
        if (verifiedOnClipboard)
        {
            if (words.OnClipboard)
            {
                claim = new TrackedClipboardClaim(raised, stack, words, item, kind, replacements);
                lock (clipboardClaimsGate)
                {
                    PruneExpiredClaimsLocked();
                    clipboardClaims.Add(claim);
                }
            }
            else
            {
                stacks.Live(stack).UpdateText(raised, NoticeText(item, kind, onClipboard: false, words.CurrentLengthMs));
            }
        }

        _ = words.Measure(item.FilePath);
    }

    private void VerifyClaimAtDisplay(TrackedClipboardClaim? claim, CaptureCardWords words, long itemId, int replacements)
    {
        // While a guarded Save/Rename clipboard refresh is publishing itemId, Windows temporarily clears remembered
        // between Forget and Remember; RefreshWritten notifies once publication completes (G16, G26).
        if (replacements == listing.Replacements && handoff.IsRefreshingItem(itemId))
        {
            return;
        }

        if (replacements != listing.Replacements || !handoff.HoldsCapture(itemId))
        {
            if (claim is not null)
            {
                RetireClaim(claim);
            }
            else
            {
                words.RetireClipboardClaim();
            }
        }
    }

    private void RetireStaleClipboardClaims(long? invalidatedItemId)
    {
        List<TrackedClipboardClaim> active;
        lock (clipboardClaimsGate)
        {
            PruneExpiredClaimsLocked();
            active = [.. clipboardClaims];
        }

        foreach (var claim in active)
        {
            if (claim.Replacements != listing.Replacements
                || invalidatedItemId == long.MinValue
                || invalidatedItemId == claim.Item.Id
                || !handoff.HoldsCapture(claim.Item.Id))
            {
                RetireClaim(claim);
            }
        }
    }

    private void RetireClaim(TrackedClipboardClaim claim)
    {
        if (!claim.Words.RetireClipboardClaim())
        {
            return;
        }

        lock (clipboardClaimsGate)
        {
            clipboardClaims.Remove(claim);
        }

        var liveStack = stacks.Live(claim.Stack);
        liveStack.UpdateText(claim.Notice, NoticeText(claim.Item, claim.Kind, onClipboard: false, claim.Words.CurrentLengthMs));
    }

    private void PruneExpiredClaimsLocked()
    {
        for (var i = clipboardClaims.Count - 1; i >= 0; i--)
        {
            var claim = clipboardClaims[i];
            if (!claim.Words.OnClipboard || !stacks.Live(claim.Stack).Shown.Contains(claim.Notice))
            {
                clipboardClaims.RemoveAt(i);
            }
        }
    }

    /// <summary>What the card of <paramref name="notice"/> says while it shows; null for a notice that is not a capture's.</summary>
    public CaptureCardWords? WordsOf(Notice notice) => shownWords.TryGetValue(notice, out var words) ? words : null;

    internal bool WasSuperseded(long clickInput, int? replacements = null) =>
        listing.WasSupersededSince(clickInput, replacements);

    internal ListingSelectionIntent? BeginShowOnAll(StashItem item, int? replacements = null, long? clickInput = null) =>
        listing.BeginSelectionIntent(item.Id, item.NameOrFileName, replacements, clickInput);

    internal void CancelPendingShow(long? clickInput) => listing.CancelSelectionIntentForClick(clickInput);

    /// <summary>
    /// The card's item shown selected, with no editor (G16): All, where every item is listed, the search cleared, as a
    /// notification's Edit and an import's end show it, <paramref name="closePreview"/> run once accepted so the grid shows it (G12).
    /// An item gone from the stash meanwhile leaves the window as it was left, as the tray opens it.
    /// </summary>
    public Task ShowOnAll(StashItem item, Action closePreview, int? replacements = null) =>
        ShowOnAll(item, closePreview, replacements, intent: null, settleDraft: null);

    /// <param name="settleDraft">
    /// The preview's typed name or tags committed before All shows (<see cref="Preview.SettleDraft"/>), told whether the
    /// click is still followed; a refusal, which it has named, leaves the window as it was (G19, G35).
    /// </param>
    internal async Task ShowOnAll(StashItem item, Action closePreview, int? replacements, ListingSelectionIntent? intent, Func<Func<bool>, Task<Outcome>>? settleDraft)
    {
        var active = intent ?? BeginShowOnAll(item, replacements);
        if (active is null)
        {
            return;
        }

        try
        {
            var read = await active.Store.Item(item.Id);
            if (!active.IsCurrent)
            {
                return;
            }

            if (!read.Succeeded)
            {
                listing.ReportFailure(read.Failure);
                active.Fail(read.Failure.Reason, failedRead: true);
                return;
            }

            if (read.Value is null)
            {
                active.Fail(ItemFactChange.NotInStash, failedRead: false);
                return;
            }

            var shown = await listing.ShowNewItems([item.Id], active, closePreview, settleDraft is null ? null : DraftSettled);
            if (!active.IsCurrent || active.TerminalFailure is not null)
            {
                return;
            }

            if (shown)
            {
                if (listing.Selection.Contains(item.Id))
                {
                    active.Complete();
                }
                else
                {
                    active.Fail(ItemFactChange.NotInStash, failedRead: false);
                }
            }
            else
            {
                active.Fail("the requested list could not be read", failedRead: true);
            }
        }
        finally
        {
            active.EnsureEnded();
        }

        async Task<bool> DraftSettled()
        {
            var settled = await settleDraft!(() => active.IsCurrent);
            if (!settled.Succeeded)
            {
                active.Fail(settled.Failure.Reason, failedRead: false, named: true);
            }

            return settled.Succeeded;
        }
    }

    private sealed record TrackedClipboardClaim(
        Notice Notice, Notices Stack, CaptureCardWords Words, StashItem Item, CaptureKind Kind, int Replacements);

    /// <summary>
    /// The capture leaves by identity through Store's removal, as an import's Undo removes its batch, whatever it was
    /// renamed or marked meanwhile; once its picture has gone, a removal failing on a later step included, the clipboard
    /// is emptied when ImageStash's latest write there holds it and nothing has changed it since, since a paste would
    /// hand over a file that is gone (G16); the listing then shows the stash without it. A refusal of the removal is the
    /// undo's outcome, which the notices name, the clipboard kept while the picture stays; an emptying the clipboard's
    /// holder stops is named in the card's stack as its own act, the removal standing (G29, G35). <see cref="Undoing"/>
    /// covers it all, from the click.
    /// </summary>
    private async Task<Outcome> Undo(long id, Notices stack, int replacements)
    {
        if (listing.Replacements != replacements || listing.Store is not { } store)
        {
            return Outcome.Done;
        }

        Interlocked.Increment(ref undoing);
        Changed?.Invoke();
        try
        {
            RemovedItem? removed = null;
            await handoff.DuringItemMutation(id, async () =>
            {
                if (listing.Replacements != replacements || !ReferenceEquals(listing.Store, store))
                {
                    return;
                }

                removed = (await store.RemoveWithStatus([id]))[0];
            });
            if (removed is null || listing.Replacements != replacements || !ReferenceEquals(listing.Store, store))
            {
                return Outcome.Done;
            }
            if (removed.Outcome.Succeeded)
            {
                itemRemoved?.Invoke(id);
            }

            // Released DuringItemMutation before EmptyClipboardOf so HandoffPaste (oneWriteAtATime -> BeginActivePaste)
            // never deadlocks against Capture Undo; driven strictly by Store's FinishedFileRemoved receipt (G16).
            if (removed.FinishedFileRemoved)
            {
                var emptied = await handoff.EmptyClipboardOf(id);
                if (!emptied.Succeeded)
                {
                    stacks.Live(stack).Raise(emptied.Failure);
                }
            }

            await listing.Refresh();
            return removed.Outcome;
        }
        finally
        {
            Interlocked.Decrement(ref undoing);
            Changed?.Invoke();
        }
    }
}
