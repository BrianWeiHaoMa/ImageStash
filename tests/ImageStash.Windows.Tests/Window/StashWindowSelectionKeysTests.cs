using Avalonia.Input;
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
                    RaiseClick(shown.Chip("blue"));
                    if (multiSelect)
                    {
                        shown.Listing.Toggle(cat.Id);
                    }
                    else
                    {
                        shown.Listing.Focus(dog.Id);
                    }

                    RaiseClick(shown.Chip("red"));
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
                await Eventually(() => !File.Exists(cat.FilePath));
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
}
