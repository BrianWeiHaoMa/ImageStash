using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Seams;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;
using static ImageStash.Windows.Tests.Support.TestMouse;

namespace ImageStash.Windows.Tests.Window;

/// <summary>
/// A real click on a capture card from the chat while the hidden flyout's preview still holds a name or tags typed with
/// real keys, and a real Enter or Del pressed before the capture shows (G8, G16, G18, G19, G35): no check here sets focus
/// after the field's own click, so what the key reaches is where the window put focus by itself.
/// </summary>
public sealed partial class CaptureNotificationTests
{
    [TestMethod]
    [DataRow(PreviewField.Name, Key.Enter, false)]
    [DataRow(PreviewField.Name, Key.Enter, true)]
    [DataRow(PreviewField.Name, Key.Delete, false)]
    [DataRow(PreviewField.Name, Key.Delete, true)]
    [DataRow(PreviewField.Tags, Key.Enter, false)]
    [DataRow(PreviewField.Tags, Key.Enter, true)]
    [DataRow(PreviewField.Tags, Key.Delete, false)]
    [DataRow(PreviewField.Tags, Key.Delete, true)]
    public async Task ARealKeyAfterACardsClickActsOnTheCaptureOnceTheTypedDraftIsStored(PreviewField field, Key key, bool duringCommit)
    {
        using var targets = new WindowsTarget();
        using var desk = await CaptureDesk.Open(["alpha.png"], platformTarget: targets);
        var shown = desk.Shown;
        var draft = await TypedDraft(desk, field);
        try
        {
            // The key arrives while the store answers nothing, focus still in the field, or while the draft's commit waits.
            using (duringCommit ? shown.HoldWrites() : shown.HoldStore())
            {
                await ClickCard(desk, draft);
                if (duringCommit)
                {
                    await Eventually(() => TrayDesktop.Get(() => shown.Preview.PendingCommit is not null));
                }

                TestHotKeys.Tap(VirtualKey(key));
                await Eventually(() => TrayDesktop.Get(() => draft.Arrived.Count > 0));
                AssertArrived(shown, draft, field, key, duringCommit);
                TrayDesktop.Run(() => Assert.AreEqual(draft.Alpha.Id, shown.Preview.Item?.Id, "the preview stays until its draft is answered (G19)"));
            }

            await Eventually(() => TrayDesktop.Get(() => !shown.Preview.IsOpen && shown.Listing.Settled));
            if (key == Key.Enter)
            {
                await Eventually(() => desk.Chat.Messages().Skip(draft.MessagesBefore).Contains("WM_KEYDOWN:0x56"));
                Thread.Sleep(300);
                Assert.AreEqual(1, desk.Chat.Messages().Skip(draft.MessagesBefore).Count(message => message == "WM_KEYDOWN:0x56"), "pasted once (G8)");
                CollectionAssert.AreEqual(new[] { draft.Beta.FilePath }, TestClipboard.Read().Files.ToArray(), "the capture, never the previewed picture (G8, G16)");
                CollectionAssert.AreEqual(new[] { draft.Beta.Id }, TrayDesktop.Get(() => shown.Listing.Selection.ToArray()));
            }
            else
            {
                await Eventually(() => !File.Exists(draft.Beta.FilePath) && RecycleBinEntries.Of(draft.Beta.FilePath).Count == 1);
            }

            var alpha = desk.Items().Single(item => item.Id != draft.Beta.Id);
            Assert.AreEqual(draft.Alpha.Id, alpha.Id);
            AssertStored(alpha, field);
            Assert.IsTrue(File.Exists(alpha.FilePath));
            TrayDesktop.Run(() => Assert.IsFalse(shown.Notices.Shown.Any(notice => notice.NamesAProblem), shown.Said()));
        }
        finally
        {
            RemoveRecycled(draft);
        }
    }

    [TestMethod]
    [DataRow(PreviewField.Name, Key.Enter)]
    [DataRow(PreviewField.Name, Key.Delete)]
    [DataRow(PreviewField.Tags, Key.Enter)]
    [DataRow(PreviewField.Tags, Key.Delete)]
    public async Task ADraftTheStoreCannotTakeIsBackInItsRealFieldAndTheRealKeyActsOnNothing(PreviewField field, Key key)
    {
        using var targets = new WindowsTarget();
        using var desk = await CaptureDesk.Open(["alpha.png"], platformTarget: targets);
        var shown = desk.Shown;
        var draft = await TypedDraft(desk, field);
        try
        {
            using (shown.HoldWrites())
            {
                await ClickCard(desk, draft);
                await Eventually(() => TrayDesktop.Get(() => shown.Preview.PendingCommit is not null));
                TestHotKeys.Tap(VirtualKey(key));
                await Eventually(() => TrayDesktop.Get(() => draft.Arrived.Count > 0));
                AssertArrived(shown, draft, field, key, duringCommit: true);
                // Held past the store's own retries (E3, G35).
                await Eventually(() => TrayDesktop.Get(() => shown.Notices.Shown.Any(notice => notice.NamesAProblem) && !shown.Listing.SelectionIntentPending), TimeSpan.FromSeconds(30));
            }

            Thread.Sleep(500);
            TrayDesktop.Run(() =>
            {
                Assert.AreEqual(1, shown.Notices.Shown.Count(notice => notice.NamesAProblem), shown.Said());
                Assert.IsFalse(desk.Notifications.Shown.Any(notice => notice.NamesAProblem));
                Assert.AreEqual(draft.Alpha.Id, shown.Preview.Item?.Id);
                Assert.AreEqual("typed", draft.Box.Text, "the draft is back in its field (G35)");
                Assert.IsTrue(shown.Window.IsActive);
                Assert.AreSame(draft.Box, shown.Focused, "with focus");
            });
            Assert.IsFalse(desk.Chat.Messages().Skip(draft.MessagesBefore).Contains("WM_KEYDOWN:0x56"), "nothing is pasted");
            Assert.AreEqual(0, shown.Uses(), "nothing is handed over");
            CollectionAssert.AreEquivalent(new[] { draft.Alpha.Id, draft.Beta.Id }, desk.Items().Select(item => item.Id).ToArray(), "nothing is deleted");

            // The keyboard is where the person left it: a real Enter commits the draft now.
            TestHotKeys.Tap(VirtualKey(Key.Enter));
            await Eventually(() => desk.Items().Single(item => item.Id == draft.Alpha.Id) is var alpha && (field == PreviewField.Name ? alpha.Name == "typed" : alpha.Tags.Contains("typed")));
        }
        finally
        {
            RemoveRecycled(draft);
        }
    }

    private sealed record Draft(StashItem Alpha, StashItem Beta, CaptureCard Card, TextBox Box, int MessagesBefore,
        List<(Key Key, object? Source, bool Following, bool Committing)> Arrived);

    /// <summary>
    /// "typed" by real keys in the preview's <paramref name="field"/> on alpha after a real click there; the chat then
    /// clicked, which hides the flyout with its draft (G1); and beta's capture card up.
    /// </summary>
    private static async Task<Draft> TypedDraft(CaptureDesk desk, PreviewField field)
    {
        var shown = desk.Shown;
        var alpha = desk.Items().Single();
        var beta = await desk.Import(shown.Picture("beta.png", 40, 30, (x, y) => new SkiaSharp.SKColor((byte)(x * 4), (byte)(y * 5), 140)));
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));
        await desk.FlyoutInFront();
        TrayDesktop.Run(() => shown.OpenPreview(alpha));
        await Eventually(() => TrayDesktop.Get(() => shown.Preview.Facts.Count > 0));
        await Task.Delay(200);
        TestMouse.Click(Centre(TrayDesktop.Get<Control>(() => field == PreviewField.Name ? shown.NameButton : shown.PreviewTagBox)));
        var box = TrayDesktop.Get(() => field == PreviewField.Name ? shown.NameBox : shown.PreviewTagBox);
        await Eventually(() => TrayDesktop.Get(() => ReferenceEquals(shown.Focused, box)));
        foreach (var letter in "TYPED")
        {
            TestHotKeys.Tap(letter);
        }

        await Eventually(() => TrayDesktop.Get(() => box.Text) == "typed");
        desk.Chat.ClickTitleBar();
        await Eventually(() => TrayDesktop.Get(() => !shown.Window.IsVisible));
        TrayDesktop.Run(() => Assert.AreEqual("typed", box.Text, "a hide keeps the draft (G1)"));
        var card = await desk.Raise(beta, CaptureKind.Screenshot);
        var arrived = new List<(Key, object?, bool, bool)>();
        TrayDesktop.Run(() => shown.Window.AddHandler(InputElement.KeyDownEvent,
            (_, e) => arrived.Add((e.Key, e.Source, shown.Listing.SelectionIntentPending, shown.Preview.PendingCommit is not null)),
            RoutingStrategies.Tunnel, handledEventsToo: true));
        return new Draft(alpha, beta, card, box, desk.Chat.Messages().Count, arrived);
    }

    /// <summary>A real click on the card's title, until the stash window it opens is in front.</summary>
    private static async Task ClickCard(CaptureDesk desk, Draft draft)
    {
        var window = desk.Shown.Window;
        var handle = TrayDesktop.Get(() => window.TryGetPlatformHandle()!.Handle);
        TestMouse.Click(Centre(TrayDesktop.Get(() => draft.Card.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == CaptureNotification.Title(CaptureKind.Screenshot)))));
        await Eventually(() => FrontWindow.GetForegroundWindow() == handle && TrayDesktop.Get(() => window.IsActive));
    }

    /// <summary>The key reached the window once, while the click was followed: in the field, or, once a name's commit has closed its box, on the picture.</summary>
    private static void AssertArrived(ShownWindow shown, Draft draft, PreviewField field, Key key, bool duringCommit) => TrayDesktop.Run(() =>
    {
        object on = duringCommit && field == PreviewField.Name ? shown.PreviewPicture : draft.Box;
        CollectionAssert.AreEqual(new[] { (key, on, true, duringCommit) }, draft.Arrived.Select(at => (at.Key, at.Source!, at.Following, at.Committing)).ToArray());
    });

    private static void AssertStored(StashItem alpha, PreviewField field)
    {
        Assert.AreEqual(field == PreviewField.Name ? "typed" : "alpha", alpha.Name);
        CollectionAssert.AreEqual(field == PreviewField.Tags ? new[] { "typed" } : [], alpha.Tags.ToArray());
    }

    private static void RemoveRecycled(Draft draft)
    {
        foreach (var entry in new[] { draft.Alpha, draft.Beta }.SelectMany(item => RecycleBinEntries.Of(item.FilePath)))
        {
            File.Delete(entry.Recycled);
            File.Delete(entry.Record);
        }
    }

    /// <summary>The key's Windows virtual-key code, as <c>SendInput</c> takes it.</summary>
    private static ushort VirtualKey(Key key) => key == Key.Enter ? (ushort)0x0D : (ushort)0x2E;
}
