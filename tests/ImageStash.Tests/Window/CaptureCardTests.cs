using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The capture card's name kept as Enter keeps it on every way out of its field but Esc (G16, G17): another window
/// taking focus, the card's ×, and its Edit, Trim or a click elsewhere, which ask only once the item has its new name;
/// Esc keeping nothing, even as the focus it gives back leaves; a name left unchanged changing and saying nothing; an
/// emptied name doing what Enter does with it; Undo removing the item with nothing kept and no failure named; a refusal
/// on leaving named above the tray as after Enter (G35). Another window taking focus is the card's own deactivation, as
/// the window would raise it.
/// </summary>
[TestClass]
public sealed class CaptureCardTests
{
    [TestMethod]
    public async Task AnotherWindowTakingFocusKeepsTheTypedNameAsEnterWould()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            Type(card, "cat facepalm");

            card.WindowDeactivated();

            Assert.IsFalse(card.Field.IsEditing, "the edit ended");
            await Handing.Eventually(() => card.Field.Shown == "cat facepalm");
            Assert.AreEqual("cat facepalm", (await Stored(listed, shot)).Name, "renamed through the store, as Enter renames it");
            Assert.IsEmpty(listed.Notifications.Shown.Where(notice => notice != Notice(listed)).ToList(), "success says nothing more");
        });
    }

    [TestMethod]
    [DataRow("Edit")]
    [DataRow("Trim")]
    [DataRow("a click elsewhere")]
    public async Task EditTrimOrAClickElsewhereRenameFirstSoTheWindowOpensOnTheNewName(string click)
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        var opened = new List<CaptureOpening>();
        listed.CaptureNotification.OpenRequested += opened.Add;
        OnControls(async () =>
        {
            var card = Raise(listed, shot, click == "Trim" ? CaptureKind.Recording : CaptureKind.Screenshot);
            Type(card, "cat facepalm");

            if (click == "a click elsewhere")
            {
                card.RaiseEvent(CaptureCardPresses.Body(card));
            }
            else
            {
                Click(card, click);
            }

            await Handing.Eventually(() => opened.Count == 1);
            Assert.AreEqual("cat facepalm", opened[0].Item.Name, "asked on the item under its new name");
            Assert.AreEqual("cat facepalm", (await Stored(listed, shot)).Name);
            Assert.AreEqual(click == "a click elsewhere" ? null : click == "Trim", opened[0].Edit?.Trim);
            if (click != "a click elsewhere")
            {
                await Handing.Eventually(() => listed.Editing.Session is not null);
                Assert.AreEqual("cat facepalm", listed.Editing.Session!.Item.Name, "the editor's head names the item by its new name");
            }
            else
            {
                await Handing.Eventually(() => listed.Listing.Selection.SequenceEqual([shot.Id]));
                Assert.AreEqual("cat facepalm", listed.Listing.Items.Single(item => item.Id == shot.Id).Name, "the window selects it under its new name");
            }

            Assert.DoesNotContain(Notice(listed, required: false), listed.Notifications.Shown.ToList(), "the card goes");
            listed.Editing.Cancel();
        });
    }

    [TestMethod]
    public async Task TheXKeepsTheTypedNameAndTheCardGoes()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            var notice = Notice(listed);
            Type(card, "kept by x");

            Click(card, "Close");

            Assert.DoesNotContain(notice, listed.Notifications.Shown.ToList());
            await Handing.Eventually(() => listed.Listing.Items.Any(item => item.Name == "kept by x"));
            Assert.AreEqual("kept by x", (await Stored(listed, shot)).Name);
        });
    }

    [TestMethod]
    public async Task EscThenTheFocusItGivesBackLeavingKeepsNothing()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            Type(card, "abandoned");

            NameBox(card).RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
            card.WindowDeactivated();
            Click(card, "Close");
            await listed.Listing.Refresh();

            Assert.AreEqual("Screenshot 1", (await Stored(listed, shot)).Name, "the name as recorded");
            Assert.IsEmpty(listed.Notifications.Shown, "nothing renamed, nothing refused");
        });
    }

    [TestMethod]
    public async Task LeavingWithTheNameUnchangedChangesNothingAndSaysNothing()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        var asked = 0;
        listed.CaptureNotification.Renaming.Changed += () => asked++;
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            card.Field.Edit();

            card.WindowDeactivated();
            Click(card, "Close");
            await listed.Listing.Refresh();

            Assert.IsFalse(card.Field.IsEditing);
            Assert.AreEqual(0, asked, "no rename asked of the store");
            Assert.IsEmpty(listed.Notifications.Shown, "nothing said");
            Assert.AreEqual("Screenshot 1", (await Stored(listed, shot)).Name);
        });
    }

    [TestMethod]
    public async Task AnEmptiedNameDoesOnLeavingWhatEnterDoesWithIt()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            Type(card, "");

            card.WindowDeactivated();

            await Handing.Eventually(() => card.Field.Shown == "");
            Assert.AreEqual("", (await Stored(listed, shot)).Name, "nothing requires a name (G17)");
        });
    }

    [TestMethod]
    public async Task UndoWithTextTypedRemovesTheItemKeepingNothingAndNamingNoFailure()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            Type(card, "going anyway");

            Click(card, "Undo");
            card.WindowDeactivated();
            await Handing.Eventually(() => listed.Listing.Items.Count == 0);
            await listed.Listing.Refresh();

            Assert.IsEmpty(await listed.Stash.All());
            Assert.IsEmpty(listed.Notifications.Shown, "the card went and no failure is named");
        });
    }

    [TestMethod]
    public async Task ARefusedRenameOnLeavingIsNamedAboveTheTrayAsAfterEnter()
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            Assert.IsTrue((await listed.Stash.Store!.Remove([shot.Id]))[0].Succeeded);
            Type(card, "too late");

            card.WindowDeactivated();

            await Handing.Eventually(() => listed.Notifications.Shown.Count == 2);
            var refusal = listed.Notifications.Shown.Last();
            StringAssert.Contains(refusal.Text, "is no longer in the stash", "named as Enter's refusal is (G35)");
        });
    }

    [TestMethod]
    [DataRow("a click elsewhere", "stays", DisplayName = "Plain click keeps target, holds card across Sweep, passes renamed item")]
    [DataRow("Edit", "stays", DisplayName = "Edit click keeps target, holds card across Sweep, passes renamed item")]
    [DataRow("Trim", "stays", DisplayName = "Trim click keeps target, holds card across Sweep, passes renamed item")]
    [DataRow("a click elsewhere", "foreground-left", DisplayName = "Plain click drops NotificationInFront when Foreground().IsMine turns false")]
    [DataRow("Edit", "deactivated", DisplayName = "Edit click drops NotificationInFront when card deactivated during KeepTyped")]
    [DataRow("a click elsewhere", "dismissed", DisplayName = "Plain click drops NotificationInFront when card dismissed during KeepTyped")]
    public async Task SlowRenameCapturesTargetAtClickHoldsCardAcrossSweepAndVerifiesForegroundAfterKeepTyped(string click, string focusOutcome)
    {
        using var listed = await ListedStash.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        var discord = RecordingTarget.App("Discord");
        listed.Target.InFront = new ImageStash.Seams.ForegroundReading(IsMine: true, Target: null);
        listed.Target.BeforeHeld = discord;
        var opened = new List<CaptureOpening>();
        listed.CaptureNotification.OpenRequested += opened.Add;
        var issuedReplacements = listed.Listing.Replacements;

        OnControls(async () =>
        {
            var card = Raise(listed, shot, click == "Trim" ? CaptureKind.Recording : CaptureKind.Screenshot);
            card.TakeActivationForCheck = () => Outcome<IDisposable>.Of(new EmptyHold());
            var notice = Notice(listed);
            Type(card, "renamed slow");

            using (listed.Stash.HoldStore())
            {
                if (click == "a click elsewhere")
                {
                    card.RaiseEvent(CaptureCardPresses.Body(card));
                }
                else
                {
                    Click(card, click);
                }

                CollectionAssert.Contains(listed.Target.Steps, "hold before mine", "target must be captured at click time, before Rename finishes (G8)");
                Assert.IsEmpty(opened, "ask waits for the in-flight Rename to complete");

                // Sweep past max notice lifetime while Rename is still awaiting: card must stay open.
                listed.Stash.Clock.Now += Notices.LastingAtMost + TimeSpan.FromSeconds(5);
                listed.Notifications.Sweep();
                CollectionAssert.Contains(listed.Notifications.Shown.ToList(), notice, "FieldFocus must stay held while asking so Sweep cannot expire the card mid-rename (G3, G16)");

                if (focusOutcome == "foreground-left")
                {
                    // Foreground moved to another app without WindowDeactivated firing yet: Foreground().IsMine alone must catch it.
                    listed.Target.InFront = new ImageStash.Seams.ForegroundReading(IsMine: false, Target: RecordingTarget.App("OtherApp"));
                }
                else if (focusOutcome == "deactivated")
                {
                    // Deactivated even while another ImageStash window (e.g. Settings) has IsMine == true.
                    card.WindowDeactivated();
                }
                else if (focusOutcome == "dismissed")
                {
                    // Card dismissed while Rename awaited, even while another ImageStash window has IsMine == true.
                    listed.Notifications.Close(notice);
                }
            }

            await Handing.Eventually(() => opened.Count == 1);
            var keptInFront = focusOutcome == "stays";
            Assert.AreEqual("renamed slow", opened[0].Item.Name, "AskOnceKept passes the renamed StashItem");
            Assert.AreEqual(issuedReplacements, opened[0].Replacements, "issuing Replacements is preserved");
            Assert.AreEqual(keptInFront, opened[0].NotificationInFront, "foreground is verified after KeepTyped()");
            if (!keptInFront)
            {
                Assert.IsNull(listed.PasteTarget.Current, "losing focus or dismissing the card during KeepTyped must not set the stale pre-click target");
            }
            else
            {
                Assert.AreEqual(discord, listed.PasteTarget.Current, "pre-click target is preserved when ImageStash kept foreground");
            }

            Assert.DoesNotContain(notice, listed.Notifications.Shown.ToList(), "card closes once AskOnceKept finishes");
            listed.Editing.Cancel();
        });
    }

    [TestMethod]
    [DataRow("a click elsewhere", DisplayName = "Plain click aborts if stash replaced during KeepTyped")]
    [DataRow("Edit", DisplayName = "Edit click aborts if stash replaced during KeepTyped")]
    public async Task StashReplacedDuringSlowKeepTypedAbortsBeforeTargetSummonOrOpen(string click)
    {
        using var listed = await ListedStash.Open();
        using var replacement = new TestStash();
        await replacement.Open();
        var shot = await listed.Stash.ImportFixture("Screenshot 1", "still.png");
        var imported = await replacement.ImportFixture("imported one", "transparent.png");
        Assert.AreEqual(shot.Id, imported.Id, "replacement stash reuses ID 1");

        listed.Target.InFront = new ImageStash.Seams.ForegroundReading(IsMine: true, Target: null);
        listed.Target.BeforeHeld = RecordingTarget.App("Discord");
        var opened = new List<CaptureOpening>();
        listed.CaptureNotification.OpenRequested += opened.Add;

        OnControls(async () =>
        {
            var card = Raise(listed, shot);
            card.TakeActivationForCheck = () => Outcome<IDisposable>.Of(new EmptyHold());
            var notice = Notice(listed);
            Type(card, "mid replace");

            using (listed.Stash.HoldStore())
            {
                if (click == "a click elsewhere")
                {
                    card.RaiseEvent(CaptureCardPresses.Body(card));
                }
                else
                {
                    Click(card, click);
                }

                await listed.Listing.Withdraw();
                listed.Listing.StashReplaced();
                await listed.Listing.StashOpened(replacement.Store!);
            }

            await Handing.Eventually(() => !listed.Notifications.Shown.Contains(notice));
            Assert.IsEmpty(opened, "stash replacement during KeepTyped must abort before firing OpenRequested");
            Assert.IsNull(listed.PasteTarget.Current, "no paste target set on aborted opening");
            Assert.IsFalse(listed.Editing.IsOpen, "editor must not open on replacement stash's reused ID");
            Assert.AreEqual("imported one", (await replacement.All()).Single().Name, "replacement item untouched");
        });
    }

    private sealed class EmptyHold : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private static CaptureCard Raise(ListedStash listed, StashItem item, CaptureKind kind = CaptureKind.Screenshot)
    {
        listed.CaptureNotification.Raise(item, kind, onClipboard: false, lengthMs: kind == CaptureKind.Recording ? 1000 : null);
        var notice = listed.Notifications.Shown.Last();
        return (CaptureCard)notice.Card!(notice, listed.Notifications);
    }

    private static Notice Notice(ListedStash listed, bool required = true) =>
        required ? listed.Notifications.Shown.First() : listed.Notifications.Shown.FirstOrDefault()!;

    /// <summary>The name put in edit, as the name's click does, and <paramref name="text"/> typed over it.</summary>
    private static void Type(CaptureCard card, string text)
    {
        card.Field.Edit();
        NameBox(card).Text = text;
    }

    private static TextBox NameBox(CaptureCard card) => card.Field.GetLogicalDescendants().OfType<TextBox>().Single();

    private static void Click(CaptureCard card, string label) =>
        card.GetLogicalDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, label) || Equals(Avalonia.Automation.AutomationProperties.GetName(button), label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void OnControls(Func<Task> act) => ControlThread.Run(() => ControlThread.FinishOnDispatcher(act));

    private static async Task<StashItem> Stored(ListedStash listed, StashItem item) =>
        (await listed.Stash.All()).Single(row => row.Id == item.Id);
}
