using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Look;

namespace ImageStash.Window;

/// <summary>
/// The capture notification's card above the tray (G16): the item's picture, small; a title naming what was captured, in
/// the stash; one line of facts ending in the saved file's measured size (G24), and a stashed clipboard image's sentence
/// on lines of its own (G13), as <see cref="CaptureCardWords"/> says them; its name as a boxed field; Edit (Trim for a
/// recording) and Undo on a row of their own; and ×. A click on Undo or × leaves the app in front with the keystrokes; a
/// click on the name, on Edit or Trim, or anywhere else on the card outside its field and buttons activates the
/// notification, the user's act. The name's puts the
/// name in edit, selected so typing replaces it, the notice staying while it has focus. Enter renames the item through the
/// store and the field shows the item as the store then answers it, and so does every other way out of the field but Esc,
/// which leaves the name as recorded: focus going to another window, or to another card's field, the card's ×, and its
/// Edit, Trim or a click elsewhere, which ask only once the item has its new name (<see cref="FieldLeaving"/>, G16, G17);
/// Undo keeps nothing, the item going. Any of them, or the card leaving, gives the activation back to the window that
/// had it, unless the user has put another one in front. Edit or Trim asks for the editor on the item, a click elsewhere
/// for the stash window on it, and the card goes, whatever the ask comes to, so it never lies over the window the click
/// brought forward; other cards stay. From the instant its notice leaves, though the card still fades out, none of its
/// clicks does anything and its edit ends (G16). A refusal is named above the tray. The item is read again by identity after every change to the stash,
/// so a rename made in the window shows here too, and a picture changed since, with its size (G6).
/// </summary>
public sealed class CaptureCard : Border
{
    /// <summary>The picture's longer edge in pixels: decoded at this size, never kept whole (R7).</summary>
    public const int PictureBound = 256;

    /// <summary>The words' column: the longest title, and the line with every part, the longest recording's length included, on one line.</summary>
    private const double WordsWidth = 300;

    /// <summary>Why the name could not be put in edit, when the platform did not let the notification take the keystrokes.</summary>
    public const string NotActivated = "the notification could not be brought to the front to type in";

    private readonly Notice notice;
    private readonly Notices notices;
    private readonly Listing listing;
    private readonly Renaming renaming;
    private readonly IQuietWindows quietWindows;
    private readonly ITarget? targets;
    private readonly Action tookFocus;
    private readonly Action<StashItem, bool, HeldBefore?, long> edit;
    private readonly Action<StashItem, bool, HeldBefore?, long> show;
    private readonly TimeSpan heldFileRetry;
    private readonly int replacements;
    private readonly Image picture = new() { Width = 112, Height = 84, Stretch = Stretch.Uniform };
    // One line whatever it holds: should a part not fit, the line ends in an ellipsis rather than wrap into a taller card.
    private readonly TextBlock line = new() { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
    private StashItem item;
    private Avalonia.Controls.Window? shownIn;
    private IDisposable? activation;
    private bool renamingNow;
    private Task renamed = Task.CompletedTask;
    private bool asking;
    private bool askLostFocus;
    private bool readingPicture;
    private bool pictureChanged;
    private bool left;

    /// <param name="tookFocus">Run once the name's click has brought the notification in front: ImageStash gained focus.</param>
    /// <param name="edit">Run with the item as the card has it now when its Edit or Trim is clicked, whether the notification is still in front, and the pre-click target reading.</param>
    /// <param name="show">Run with the item as the card has it now when the card is clicked outside its field and buttons, whether the notification is still in front, and the pre-click target reading.</param>
    /// <param name="words">What the card says besides the name, kept by the notification while the card shows.</param>
    public CaptureCard(Notice notice, Notices notices, StashItem item, CaptureCardWords words, Listing listing, Renaming renaming, IQuietWindows quietWindows, TimeSpan heldFileRetry,
        Action tookFocus, Action<StashItem, bool, HeldBefore?, long> edit, Action<StashItem, bool, HeldBefore?, long> show, int? replacements = null, ITarget? targets = null)
    {
        this.notice = notice;
        this.notices = notices;
        this.item = item;
        Words = words;
        this.listing = listing;
        this.renaming = renaming;
        this.quietWindows = quietWindows;
        this.targets = targets;
        this.tookFocus = tookFocus;
        this.edit = edit;
        this.show = show;
        this.heldFileRetry = heldFileRetry;
        this.replacements = replacements ?? listing.Replacements;
        Field.Show(item);
        // Tunnelling, so the click on the name takes the activation before the name's own click would edit it.
        Field.AddHandler(PointerPressedEvent, NamePressed, RoutingStrategies.Tunnel);
        Field.Stopped += EditEnded;
        Field.Committed += Keep;
        Field.Left += Keep;

        var column = new StackPanel { Spacing = 2, Width = WordsWidth };
        column.Children.Add(new TextBlock { Text = words.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        column.Children.Add(line);
        if (words.Aside is { } aside)
        {
            column.Children.Add(new TextBlock { Text = aside, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        }

        column.Children.Add(new Border { Child = Field, Margin = new Thickness(0, 4, 0, 0) });
        // The buttons alone on their row: the boxed name says it is a field, so no hint sits beside them.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        var editButton = new Button { Content = words.EditLabel, Focusable = false };
        editButton.Click += (_, _) => AskInFront(edit, isBodyClick: false);
        actions.Children.Add(editButton);
        if (notice.UndoLabel is { } label)
        {
            var undo = new Button { Content = label, Focusable = false };
            undo.Click += (_, _) =>
            {
                // The item is going: what was typed is not kept.
                Field.StopEditing();
                _ = notices.Undo(notice);
            };
            actions.Children.Add(undo);
        }

        column.Children.Add(actions);
        ShowLine();

        var close = NoticeCard.CloseButton(() =>
        {
            KeepTyped();
            notices.Close(notice);
        });
        close.VerticalAlignment = VerticalAlignment.Top;
        var frame = new Border { Child = picture, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        frame.Bind(Border.CornerRadiusProperty, frame.GetResourceObservable(LookKeys.ControlRadius));
        Grid.SetColumn(column, 1);
        Grid.SetColumn(close, 2);
        Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { frame, column, close } };
        Padding = new Thickness(12, 10, 6, 10);
        CardLook.Dress(this);
        // Bubbling: the name's tunnelled press and the buttons' own have already handled theirs.
        AddHandler(PointerPressedEvent, ElsewherePressed);
        notices.Changed += NoticesChanged;
        AttachedToVisualTree += (_, _) =>
        {
            shownIn = TopLevel.GetTopLevel(this) as Avalonia.Controls.Window;
            if (shownIn is not null)
            {
                shownIn.Deactivated += Deactivated;
            }

            listing.Changed += StashChanged;
            words.Changed += ShowLine;
            words.VerifyClipboardAtDisplay();
            ShowLine();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            Leave();
            if (shownIn is not null)
            {
                shownIn.Deactivated -= Deactivated;
            }

            shownIn = null;
            listing.Changed -= StashChanged;
            words.Changed -= ShowLine;
        };
        _ = ShowPictureAndSize();
    }

    /// <summary>The item's name, edited in place, drawn boxed as a field; the field itself, so it has no paste of its own (N9, R5).</summary>
    public NameField Field { get; } = new(boxed: true);

    /// <summary>What the card says besides the name: its title, its line and a stashed clipboard image's sentence.</summary>
    public CaptureCardWords Words { get; }

    /// <summary>The picture as shown: decoded once, at most <see cref="PictureBound"/> pixels on its longer edge; null until then or when it could not be read.</summary>
    public IImage? Picture => picture.Source;

    /// <summary>The saved file's size as the line shows it, or null until it has been measured.</summary>
    public string? Size => Words.Size;

    /// <summary>
    /// The line as shown, laid out again whenever it changes. While it holds nothing yet it keeps its row, a zero-width
    /// space holding the line's height: the notification is sized to its cards when they show, so a size joining a row
    /// that was not there would grow the card under a window placed without it, Edit and Undo cut at its bottom (G16).
    /// </summary>
    private void ShowLine()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ShowLine);
            return;
        }

        line.Text = Words.Line is { Length: > 0 } said ? said : "\u200B";
    }

    private bool StashReplaced => listing.Replacements != replacements;

    /// <summary>
    /// The name's click, the one click on the card that takes the activation (G16): the notification comes in front with
    /// the keystrokes and the name goes into edit, the notice held while it has focus; while a rename runs it does
    /// nothing, and an activation the platform refused leaves the name as it is and is named (G35).
    /// </summary>
    private void NamePressed(object? sender, PointerPressedEventArgs e)
    {
        if (Field.IsEditing || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // Handled, so the name's own click never edits without the activation, and the text box's caret placement for
        // this press cannot undo the selection.
        e.Handled = true;
        if (renamingNow || shownIn is null || left || StashReplaced || listing.Store is null)
        {
            return;
        }

        var taken = quietWindows.TakeActivation(shownIn);
        if (!taken.Succeeded)
        {
            notices.Raise(new Failure(ItemRename.Action, Notices.Describe([item]), NotActivated));
            return;
        }

        activation = taken.Value;
        // Read now, while the notification is in front and the window it came from is the one before it (G8).
        tookFocus();
        notices.FieldFocus(notice, focused: true);
        Field.Edit();
    }

    /// <summary>A left press outside the field and the buttons: the stash window on the item (G16).</summary>
    private void ElsewherePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !(e.Source is Visual source && (ReferenceEquals(source, Field) || Field.IsVisualAncestorOf(source))))
        {
            e.Handled = true;
            AskInFront(show, isBodyClick: true);
        }
    }

    /// <summary>
    /// Edit, Trim, or a click elsewhere on the card (G16): the card's other clicks that take the activation, the user's
    /// act, so the stash window asked for comes in front from ImageStash's own notification, the ask told so, since the
    /// target is then read as the notification gained focus and kept by that window (G8). The hold ends once the ask has
    /// been handled, with the window then in front, which keeps the activation; an activation the platform refuses still
    /// asks, told so, since the window's summon brings it forward itself. A name typed, or a rename still running, is
    /// stored first, so the ask is made on the item under its new name (G16, G17). Then the card goes, whether the editor
    /// opened, the Edit was refused by name, or the window came forward with another edit as it was left (G16, G1).
    /// </summary>
    private void AskInFront(Action<StashItem, bool, HeldBefore?, long> ask, bool isBodyClick)
    {
        if (left || asking)
        {
            return;
        }

        if (StashReplaced || listing.Store is null)
        {
            notices.Close(notice);
            return;
        }

        asking = true;
        askLostFocus = false;
        // Record the click order and pending body-click intent before any rename await so immediate Enter waits for
        // this capture and newer typing or clicks in the stash window supersede it (G5, G8, G16).
        var clickInput = listing.NextInput();
        var pendingIntent = isBodyClick ? listing.BeginSelectionIntent(item.Id, item.NameOrFileName, replacements, clickInput) : null;
        // Hold the notice's timer while any in-flight rename finishes so Sweep cannot expire the card mid-await (G3, G16).
        notices.FieldFocus(notice, focused: true);
        var taken = TakeActivationForCheck is { } take ? take() : shownIn is null ? null : quietWindows.TakeActivation(shownIn);
        // Capture the window before the notification at click time, before any rename await lets focus move elsewhere (G8).
        var targetBefore = taken is { Succeeded: true } ? targets?.HoldBeforeMine() : null;
        _ = AskOnceKept(ask, taken, targetBefore, clickInput, pendingIntent);
    }

    internal Func<Outcome<IDisposable>>? TakeActivationForCheck { get; set; }

    /// <summary><see cref="AskInFront"/>'s ask, made once what was typed is stored, the activation held until it has been handled.</summary>
    private async Task AskOnceKept(Action<StashItem, bool, HeldBefore?, long> ask, Outcome<IDisposable>? taken, HeldBefore? targetBefore, long clickInput, ListingSelectionIntent? pendingIntent)
    {
        var handed = false;
        try
        {
            using (taken is { Succeeded: true } ? taken.Value : null)
            {
                // Asked even when the card's time ended meanwhile: the click was made while it showed.
                await KeepTyped();
                if (!StashReplaced && listing.Store is not null && (pendingIntent is null || pendingIntent.IsCurrent))
                {
                    if (pendingIntent is not null)
                    {
                        pendingIntent.ItemName = item.NameOrFileName;
                    }

                    var stillInFront = taken is { Succeeded: true } && !left && !askLostFocus && (targets is null || targets.Foreground().IsMine);
                    ask(item, stillInFront, stillInFront ? targetBefore : null, clickInput);
                    handed = true;
                }
            }
        }
        finally
        {
            if (!handed)
            {
                pendingIntent?.Cancel();
            }

            asking = false;
            notices.FieldFocus(notice, focused: false);
            // Only now: were it the last card, the notifications' window closing before the stash window was in front would
            // hand the foreground to the app beneath, which would then become the paste target, or the flyout would hide (G8, G2).
            notices.Close(notice);
        }
    }

    /// <summary>Its notice has left, by its time, its ×, its Undo or a click that opened the window: the card leaves at once, though it still fades out.</summary>
    private void NoticesChanged()
    {
        if (!notices.Shown.Contains(notice))
        {
            Leave();
        }
    }

    /// <summary>The card leaves: nothing it shows acts from now on, and an edit in its field ends with nothing committed.</summary>
    private void Leave()
    {
        notices.Changed -= NoticesChanged;
        left = true;
        Field.StopEditing();
        EditEnded();
    }

    private void Deactivated(object? sender, EventArgs e) => WindowDeactivated();

    /// <summary>Focus went to another window, a click back into the chat or the open shortcut: what was typed is kept.</summary>
    internal void WindowDeactivated()
    {
        if (asking)
        {
            askLostFocus = true;
        }

        _ = KeepTyped();
    }

    /// <summary>
    /// The field left any way but Esc: what was typed kept as Enter keeps it; then, as for an ask, once the store has
    /// answered any rename running.
    /// </summary>
    private Task KeepTyped()
    {
        if (Field.IsEditing)
        {
            Field.CommitAsEnter();
        }

        return renamed;
    }

    /// <summary>A name typed, kept: renamed through the store only when the user actually edited it to a different name (G16, G17).</summary>
    private void Keep(string typed)
    {
        if (StashReplaced || !Field.LastCommitEdited)
        {
            return;
        }

        renamed = Rename(typed);
    }

    /// <summary>The edit ended, by Enter, Esc, focus moving on or the card leaving: the notice's time runs on and the activation goes back.</summary>
    private void EditEnded()
    {
        if (!asking || left)
        {
            notices.FieldFocus(notice, focused: false);
        }

        activation?.Dispose();
        activation = null;
    }

    /// <summary>
    /// The name kept exactly as typed, through the store's Rename, which names a refusal above the tray, on leaving as
    /// after Enter (G35); the field then shows the item as the store answers it, read again by identity, never the typed
    /// text (R9). The name cannot be edited again until the store has answered.
    /// </summary>
    private async Task Rename(string typed)
    {
        if (StashReplaced || listing.Store is null)
        {
            return;
        }

        renamingNow = true;
        try
        {
            var outcome = await renaming.Rename(item, typed);
            await ShowAsStored(nameReadFailure: outcome.Succeeded);
        }
        finally
        {
            renamingNow = false;
        }
    }

    /// <summary>A change to the stash, made anywhere, a rename in the window's preview included: the item read again.</summary>
    private void StashChanged()
    {
        if (StashReplaced)
        {
            notices.Close(notice);
            return;
        }

        _ = ShowAsStored(nameReadFailure: false);
    }

    /// <summary>
    /// The item read again by identity and shown as the store answers it, so the field holds its recorded name whoever
    /// renamed it (G16, G17); a picture or size not yet read from its file is read again from where the file now is,
    /// and another picture than the one read, with its size (G6, G24). An item no longer listed keeps what the card
    /// showed, and its rename or Undo is refused by name.
    /// </summary>
    private async Task ShowAsStored(bool nameReadFailure)
    {
        if (StashReplaced || listing.Store is not { } store)
        {
            return;
        }

        var read = await store.Item(item.Id);
        if ((left && !asking) || StashReplaced || !ReferenceEquals(listing.Store, store))
        {
            return;
        }

        if (read is { Succeeded: true, Value: { } now })
        {
            if (left)
            {
                // Card closed externally while an ask was awaiting Rename: still hand AskOnceKept the renamed item.
                item = now;
                return;
            }

            var moved = now.FilePath != item.FilePath;
            Take(now);
            if (!readingPicture && (pictureChanged || moved && (picture.Source is null || Words.Size is null)))
            {
                _ = ShowPictureAndSize();
            }
        }
        else if (!read.Succeeded && nameReadFailure)
        {
            notices.Raise(read.Failure);
        }
    }

    /// <summary>
    /// The item as the store now answers it, its name in the field. A new rendered revision is another picture (an Open
    /// with… rewrite adopted or undone, an edit saved or reverted), to be read again, the line saying its length at once
    /// and its size once measured; a rename alone moves the same one.
    /// </summary>
    private void Take(StashItem now)
    {
        if (now.RenderedRevision != item.RenderedRevision)
        {
            pictureChanged = true;
            Words.PictureChanged(now.Facts);
        }

        item = now;
        Field.Show(now);
    }

    /// <summary>
    /// The saved file's size, measured from its length on disk, which a program holding the file does not hide (G24);
    /// then its picture, decoded off the UI thread at a bounded size through Media, which retries a held file. A file
    /// renamed meanwhile is read again where it now is, and a picture changed meanwhile is read again with its size; a
    /// picture that still cannot be read leaves the card without it and is named (G35); the item stands.
    /// </summary>
    private async Task ShowPictureAndSize()
    {
        readingPicture = true;
        try
        {
            while (true)
            {
                var (path, name) = (item.FilePath, item.FileName);
                var changed = pictureChanged;
                pictureChanged = false;
                if (Words.Size is null || changed)
                {
                    // A changed picture's size was left out when it changed: never the size of the picture before it.
                    await Words.Measure(path);
                }

                var decoded = await Task.Run(() =>
                {
                    Outcome<MediaFrame?> result = Outcome<MediaFrame?>.Of(null);
                    for (var attempt = 0; attempt < MediaDecoder.ChangedRetries; attempt++)
                    {
                        var opened = MediaDecoder.Open(path, name, heldFileRetry);
                        if (!opened.Succeeded)
                        {
                            result = Outcome<MediaFrame?>.Fail(opened.Failure);
                        }
                        else
                        {
                            using var decoder = opened.Value!;
                            result = decoder.NextFrame(PictureBound);
                        }

                        if (result.Succeeded || !MediaDecoder.IsChanged(result.Failure))
                        {
                            break;
                        }
                    }

                    return result;
                });
                if (left)
                {
                    return;
                }

                if (decoded is { Succeeded: true, Value: { } frame })
                {
                    var built = FrameBitmap.TryOf(frame, name);
                    if (built.Succeeded)
                    {
                        picture.Source = built.Value;
                        picture.IsVisible = true;
                        // A picture that changed while this one was read is read in turn.
                        if (!pictureChanged)
                        {
                            return;
                        }

                        continue;
                    }

                    picture.Source = null;
                    picture.IsVisible = false;
                    if (pictureChanged)
                    {
                        continue;
                    }

                    notices.Raise(built.Failure);
                    return;
                }

                // A rename may have moved the file before its answer reached the card: Store's one thread answers this
                // read after that rename's commit, so a path that moved is known here.
                if (item.FilePath == path && !StashReplaced && listing.Store is { } store && await store.Item(item.Id) is { Succeeded: true, Value: { } now } && !left && !StashReplaced && ReferenceEquals(listing.Store, store))
                {
                    Take(now);
                }

                if (item.FilePath == path && !pictureChanged || left)
                {
                    picture.Source = null;
                    picture.IsVisible = false;
                    if (!decoded.Succeeded && !MediaDecoder.IsChanged(decoded.Failure) && !left)
                    {
                        notices.Raise(decoded.Failure);
                    }

                    return;
                }
            }
        }
        finally
        {
            readingPicture = false;
        }
    }
}
