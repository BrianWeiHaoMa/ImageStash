using Avalonia.Input;
using Avalonia.Interactivity;
using ImageStash.Store;
using ImageStash.Window;
using ImageStash.Windows.Tests.Support;
using static ImageStash.Windows.Tests.Support.ShownWindow;

namespace ImageStash.Windows.Tests.Window;

[TestClass]
public sealed class StashWindowSelectionKeysTests
{
    [TestMethod]
    [DataRow(Key.Enter, false)]
    [DataRow(Key.Delete, false)]
    [DataRow(Key.D, false)]
    [DataRow(Key.Enter, true)]
    [DataRow(Key.Delete, true)]
    [DataRow(Key.D, true)]
    public async Task PostFilterSelectionKeysActOnlyOnSurvivingMatch(Key key, bool multiSelect)
    {
        using var shown = ShownWindow.Open();
        var items = await shown.OpenStash(shown.Picture("cat.png"), shown.Picture("dog.png"));
        var cat = items.Single(item => item.Name == "cat");
        var dog = items.Single(item => item.Name == "dog");
        await shown.Tag([cat], "red blue");
        await shown.Tag([dog], "blue");
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));
        await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Listing.Focused == dog.Id));

        try
        {
            using (shown.HoldStore())
            {
                TrayDesktop.Run(() =>
                {
                    shown.Grid.Focus();
                    RaiseClick(shown.Chip("#blue"));
                    if (multiSelect)
                    {
                        shown.Listing.Toggle(cat.Id);
                    }
                    else
                    {
                        shown.Listing.Focus(dog.Id);
                    }

                    RaiseClick(shown.Chip("#red"));
                    var modifiers = key == Key.D ? KeyModifiers.Control : KeyModifiers.None;
                    Tap(shown.Grid, key, modifiers);
                });
            }

            await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Listing.Query == "blue red"));
            if (key == Key.Enter)
            {
                await Eventually(() => TestClipboard.Read().Files.SequenceEqual([cat.FilePath]));
                CollectionAssert.AreEqual(new[] { cat.FilePath }, TestClipboard.Read().Files.ToArray(),
                    "Enter hands over only surviving cat (G5, G7, G8)");
            }
            else if (key == Key.Delete)
            {
                // The entry's record is written after the file has gone, and the cleanup below finds only a written one.
                await Eventually(() => !File.Exists(cat.FilePath) && RecycleBinEntries.Of(cat.FilePath).Count == 1);
                Assert.IsTrue(File.Exists(dog.FilePath), "Delete leaves excluded dog intact (G5, G7, G18)");
            }
            else
            {
                await Eventually(() => (shown.Listing.Store!.Favorites().GetAwaiter().GetResult().Value ?? []).Select(item => item.Id).SequenceEqual([cat.Id]));
                var favorites = (await shown.Listing.Store!.Favorites()).Value!;
                CollectionAssert.AreEqual(new[] { cat.Id }, favorites.Select(item => item.Id).ToArray(),
                    "Ctrl+D favorites only surviving cat (G5, G7, G17)");
            }
        }
        finally
        {
            foreach (var entry in RecycleBinEntries.Of(cat.FilePath).Concat(RecycleBinEntries.Of(dog.FilePath)))
            {
                File.Delete(entry.Recycled);
                File.Delete(entry.Record);
            }
        }
    }

    [TestMethod]
    [DataRow(false, Key.Delete)]
    [DataRow(false, Key.Enter)]
    [DataRow(true, Key.Delete)]
    [DataRow(true, Key.Enter)]
    public async Task RealKeysPressedDuringAHeldReadStepTheNewPreviewBeforeTheNextKey(bool back, Key act)
    {
        using var putBack = TestMouse.PutBackAfterwards();
        using var shown = ShownWindow.Open();
        var items = await shown.OpenStash(new[] { "cat 1", "cat 2", "cat 3", "dog" }
            .Select((name, i) => shown.Picture(name + ".png", 42, 20, (_, _) => ShownWindow.AddedColour(i + 1))).ToArray());
        await TrayDesktop.Get(() => shown.Listing.ShowScope(Scope.All));
        TrayDesktop.Run(() => shown.Window.ThumbnailSizing.Choose(ThumbnailSize.Huge));
        await Eventually(() => TrayDesktop.Get(() => shown.Grid.Rows is { Count: 4 } rows && rows.All(row => row.Tiles.Count == 1)));
        // The search box takes focus from a real click and gives it to the grid by a real Tab; no focus is set after that.
        await shown.ClickSearchInFront();
        TestHotKeys.Tap(VirtualKey(Key.Tab));
        await Eventually(() => TrayDesktop.Get(() => shown.Grid.IsFocused));

        Key[] presses = back ? [Key.Down, Key.Space, Key.PageUp, act] : [Key.Space, Key.PageDown, act];
        var arrived = new List<(Key Key, bool OnGrid, bool Reading)>();
        var released = new List<Key>();
        var previewed = new List<long>();
        TrayDesktop.Run(() =>
        {
            shown.Window.AddHandler(InputElement.KeyDownEvent,
                (_, e) => arrived.Add((e.Key, ReferenceEquals(e.Source, shown.Grid), !shown.Listing.Settled)), RoutingStrategies.Tunnel, handledEventsToo: true);
            shown.Preview.Changed += () =>
            {
                if (shown.Preview.Item is { } item && previewed.LastOrDefault() != item.Id)
                {
                    previewed.Add(item.Id);
                }
            };
            shown.Window.AddHandler(InputElement.KeyUpEvent, (_, e) => released.Add(e.Key), RoutingStrategies.Tunnel, handledEventsToo: true);
        });

        try
        {
            using (shown.HoldStore())
            {
                TrayDesktop.Run(() => _ = shown.Listing.SetQuery("cat"));
                foreach (var key in presses)
                {
                    TestHotKeys.Tap(VirtualKey(key));
                }

                // Tab's own release can still arrive after focus reached the grid.
                await Eventually(() => TrayDesktop.Get(() => released.Count(key => key != Key.Tab) == presses.Length));
                TrayDesktop.Run(() =>
                {
                    CollectionAssert.AreEqual(presses.Select(key => (key, true, true)).ToArray(), arrived.ToArray(),
                        "every key reached the focused grid while the matches were still being read");
                    Assert.IsFalse(shown.Preview.IsOpen);
                });
            }

            await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Preview.IsOpen));
            var matches = items.Where(item => item.Name != "dog").OrderByDescending(item => item.Name).ToArray();
            var reached = matches[back ? 0 : 1];
            var showing = act == Key.Enter ? reached : matches[back ? 1 : 2];
            if (act == Key.Enter)
            {
                await Eventually(() => TestClipboard.Read().Files.SequenceEqual([reached.FilePath]));
            }
            else
            {
                await Eventually(() => !File.Exists(reached.FilePath) && RecycleBinEntries.Of(reached.FilePath).Count == 1);
            }

            // Before the further key below, which would bring focus and the selection along by itself.
            await Eventually(() => TrayDesktop.Get(() => shown.Preview.Item?.Id == showing.Id &&
                shown.Listing.Selection.SequenceEqual([showing.Id]) && ReferenceEquals(shown.Focused, shown.PreviewPicture)));
            CollectionAssert.AreEqual(new[] { matches[back ? 1 : 0].Id, reached.Id }, TrayDesktop.Get(() => previewed.Take(2).ToArray()),
                "Space opened the preview on the focused picture and the page key stepped it from there (G19)");
            CollectionAssert.AreEqual(items.Where(item => act == Key.Enter || item.Id != reached.Id).Select(item => item.Id).Order().ToArray(),
                (await shown.Listing.Store!.All()).Value!.Select(item => item.Id).Order().ToArray(), "no other picture was taken (G18)");

            // The keyboard went to the preview by itself: another real key steps it. The search lists a picture just used first (G4).
            var left = matches.Where(item => act == Key.Enter || item.Id != reached.Id).OrderByDescending(item => act == Key.Enter && item.Id == reached.Id).ToList();
            await Eventually(() => TrayDesktop.Get(() => shown.Listing.Settled && shown.Listing.Items.Select(item => item.Id).SequenceEqual(left.Select(item => item.Id))));
            var place = left.FindIndex(item => item.Id == showing.Id);
            var next = place + 1 < left.Count ? (Press: Key.PageDown, left[place + 1].Id) : (Press: Key.PageUp, left[place - 1].Id);
            TestHotKeys.Tap(VirtualKey(next.Press));
            await Eventually(() => TrayDesktop.Get(() => shown.Preview.Item?.Id == next.Id && ReferenceEquals(shown.Focused, shown.PreviewPicture)));
        }
        finally
        {
            foreach (var entry in items.SelectMany(item => RecycleBinEntries.Of(item.FilePath)))
            {
                File.Delete(entry.Recycled);
                File.Delete(entry.Record);
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DelWhileThePreviewEditOpensKeepsThePicture(bool editButton)
    {
        using var shown = ShownWindow.Open();
        var item = (await shown.OpenStash(shown.Picture("cat.png"), shown.Picture("dog.png")))[0];
        var store = shown.Listing.Store!;
        var opened = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        TrayDesktop.Run(() =>
        {
            shown.OpenPreview(item);
            shown.Editing.Changed += RecordOpening;
        });

        try
        {
            using (shown.HoldStore())
            {
                TrayDesktop.Run(() =>
                {
                    if (editButton)
                    {
                        shown.Preview.EditName();
                        shown.NameBox.Text = "renamed cat";
                        Assert.IsTrue(shown.Preview.CommitDraft() is { IsCompleted: false });
                        RaiseClick(shown.EditButton);
                    }
                    else
                    {
                        Tap(shown.PreviewPicture, Key.E, KeyModifiers.Control);
                    }

                    Tap(shown.PreviewPicture, Key.Delete);
                });
            }

            var kept = (await store.Item(item.Id)).Value;
            Assert.IsNotNull(kept, "Del while Edit was opening removed cat from the stash");
            Assert.AreEqual(item.Id, await opened.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            kept = (await store.Item(item.Id)).Value;
            Assert.IsNotNull(kept);
            Assert.IsTrue(File.Exists(kept.FilePath));
            if (editButton)
            {
                Assert.AreEqual("renamed cat", kept.Name);
            }
        }
        finally
        {
            TrayDesktop.Run(() =>
            {
                shown.Editing.Changed -= RecordOpening;
                shown.Editing.Cancel();
            });
        }

        void RecordOpening()
        {
            if (shown.Editing.Session is { } session)
            {
                opened.TrySetResult(session.Item.Id);
            }
        }
    }

    /// <summary>The key's Windows virtual-key code, as <c>SendInput</c> takes it.</summary>
    private static ushort VirtualKey(Key key) => key switch
    {
        Key.Tab => 0x09,
        Key.Enter => 0x0D,
        Key.Space => 0x20,
        Key.PageUp => 0x21,
        Key.PageDown => 0x22,
        Key.Down => 0x28,
        Key.Delete => 0x2E,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "not a key these checks send"),
    };
}
