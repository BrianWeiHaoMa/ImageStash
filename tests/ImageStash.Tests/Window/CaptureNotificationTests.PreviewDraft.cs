using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// A capture card's click while the preview's name or tag field holds typed text (G16, G17, G19): the text committed on
/// its own item before All shows the capture, Enter and Del pressed meanwhile acting on the capture alone (G8, G18), and a
/// refused commit named once with its text back in the field, the click going nowhere (G35).
/// </summary>
public sealed partial class CaptureNotificationTests
{
    private const string RefuseNames = "CREATE TRIGGER refuse_draft BEFORE UPDATE OF name ON items BEGIN SELECT RAISE(ABORT, 'refused for the check'); END";
    private const string RefuseTags = "CREATE TRIGGER refuse_draft BEFORE INSERT ON tags BEGIN SELECT RAISE(ABORT, 'refused for the check'); END";

    [TestMethod]
    [DataRow(PreviewField.Name, Key.Enter, false)]
    [DataRow(PreviewField.Name, Key.Enter, true)]
    [DataRow(PreviewField.Name, Key.Delete, false)]
    [DataRow(PreviewField.Name, Key.Delete, true)]
    [DataRow(PreviewField.Tags, Key.Enter, false)]
    [DataRow(PreviewField.Tags, Key.Enter, true)]
    [DataRow(PreviewField.Tags, Key.Delete, false)]
    [DataRow(PreviewField.Tags, Key.Delete, true)]
    public Task ACardsClickCommitsThePreviewsDraftBeforeItShowsTheCaptureAndTheKeyActsOnTheCapture(PreviewField field, Key key, bool duringCommit) =>
        WithDraft(field, async (listed, host, alpha, beta) =>
        {
            Task pressed;
            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                Assert.IsTrue(listed.Listing.SelectionIntentPending);
                pressed = duringCommit ? Task.CompletedTask : host.Press(key);
                await Until(() => host.Preview.PendingCommit is not null);
                pressed = duringCommit ? host.Press(key) : pressed;
                await Task.Delay(100);

                Assert.IsFalse(pressed.IsCompleted, "the key waits for the capture");
                Assert.AreEqual(alpha.Id, host.Preview.Item?.Id, "the preview stays until its draft is answered (G19)");
                Assert.AreEqual("alpha", listed.Listing.Query, "All is not shown while the draft is held");
                CollectionAssert.AreEqual(new[] { alpha.Id }, listed.Listing.Selection.ToArray());
            }

            listed.Keys.Released(key);
            await pressed;
            await listed.Listing.Settle();

            Assert.IsFalse(host.Preview.IsOpen);
            Assert.AreEqual((Scope.All, ""), (listed.Listing.Scope, listed.Listing.Query));
            await AssertDraftStored(listed, field, alpha.Id);
            if (key == Key.Enter)
            {
                CollectionAssert.AreEqual(new[] { beta.Id }, listed.Listing.Selection.ToArray());
                CollectionAssert.AreEqual(new[] { beta.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(), "Enter hands over the capture once (G8, G16)");
            }
            else
            {
                CollectionAssert.AreEqual(new[] { alpha.Id }, (await listed.Stash.All()).Select(item => item.Id).ToArray(), "Del takes the capture alone (G18, G16)");
                Assert.IsEmpty(listed.Clipboard.Written);
            }

            Assert.IsFalse(listed.Notices.Shown.Any(notice => notice.NamesAProblem));
            Assert.AreEqual(0, listed.Clipboard.Reads, "nothing reads the clipboard (N9, R5)");
        });

    [TestMethod]
    [DataRow(PreviewField.Name, Key.Enter, false)]
    [DataRow(PreviewField.Name, Key.Delete, true)]
    [DataRow(PreviewField.Name, Key.Enter, true)]
    [DataRow(PreviewField.Tags, Key.Delete, false)]
    [DataRow(PreviewField.Tags, Key.Enter, true)]
    [DataRow(PreviewField.Tags, Key.Delete, true)]
    public Task ARefusedDraftIsBackInItsFieldNamedOnceAndTheKeyActsOnNothing(PreviewField field, Key key, bool held) =>
        WithDraft(field, async (listed, host, alpha, beta) =>
        {
            listed.Stash.SqlWhileOpen(field == PreviewField.Name ? RefuseNames : RefuseTags);
            Task pressed;
            using (held ? listed.Stash.HoldWrites() : null)
            {
                Follow(listed, beta);
                pressed = host.Press(key);
                if (held)
                {
                    await Until(() => host.Preview.PendingCommit is not null);
                }
            }

            listed.Keys.Released(key);
            await pressed;
            await listed.Listing.Settle();

            Assert.AreEqual(alpha.Id, host.Preview.Item?.Id, "the preview stays on its item (G35)");
            Assert.AreEqual("alpha", listed.Listing.Query);
            Assert.AreEqual(field == PreviewField.Name ? KeyPlace.PreviewName : KeyPlace.PreviewTags, host.Place);
            Assert.AreEqual("typed", field == PreviewField.Name ? host.NameBox.Text : host.TagBox.Text, "the draft is back in its field");
            Assert.AreEqual(1, listed.Notices.Shown.Count(notice => notice.NamesAProblem), "one named failure (G35)");
            Assert.IsFalse(listed.Notifications.Shown.Any(notice => notice.NamesAProblem));
            Assert.IsEmpty(listed.Clipboard.Written);
            Assert.HasCount(2, await listed.Stash.All());

            // The person goes on from there: Enter in the field commits it, and Enter on the preview hands its item over.
            listed.Stash.SqlWhileOpen("DROP TRIGGER refuse_draft");
            Assert.AreEqual(KeyAction.None, await host.Press(Key.Enter));
            await (host.Preview.PendingCommit ?? Task.FromResult(Outcome.Done));
            await AssertDraftStored(listed, field, alpha.Id);
            host.SetPlace(KeyPlace.Preview);
            Assert.AreEqual(KeyAction.Handoff, await host.Press(Key.Enter));
            Assert.AreEqual(Path.GetFileName(host.Preview.Item!.FilePath), Path.GetFileName(listed.Clipboard.Written.Single().Content.FilePaths.Single()));
        });

    [TestMethod]
    public Task AKeyQueuedBehindARefusedDraftWhoseFieldIsGoneNamesNothingMore() =>
        WithDraft(PreviewField.Name, async (listed, host, alpha, beta) =>
        {
            listed.Stash.SqlWhileOpen(RefuseNames);
            Task entered;
            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                await Until(() => host.Preview.PendingCommit is not null);
                entered = host.Press(Key.Enter);
                host.Preview.Dismiss();
            }

            listed.Keys.Released(Key.Enter);
            await entered;
            await Until(() => !host.Preview.IsOpen);
            await listed.Listing.Settle();

            Assert.AreEqual(1, listed.Notices.Shown.Count(notice => notice.NamesAProblem), "the draft's failure alone (G35)");
            Assert.IsEmpty(listed.Clipboard.Written);
            await listed.Press(Key.Enter, KeyModifiers.None, KeyPlace.Grid);
            CollectionAssert.AreEqual(new[] { alpha.FilePath }, listed.Clipboard.Written.Single().Content.FilePaths.ToArray(), "a fresh Enter acts again (G8)");
        });

    [TestMethod]
    public Task AnImportsEndDuringTheRefusedDraftClosesThePreviewWithoutAskingAgain() =>
        WithDraft(PreviewField.Name, async (listed, host, alpha, beta) =>
        {
            var renames = CountRenames(listed);
            listed.Stash.SqlWhileOpen(RefuseNames);
            Task closed;
            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                await Until(() => host.Preview.PendingCommit is not null);
                closed = listed.Import.FinishPreview!();
            }

            await closed;
            await listed.Listing.Settle();

            Assert.IsFalse(host.Preview.IsOpen, "the import's result shows (G12)");
            Assert.AreEqual(1, renames(), "a refused draft is not put back under a closing preview, which would commit it again");
        });

    [TestMethod]
    [DataRow("reopened")]
    [DataRow("moved")]
    [DataRow("typed again")]
    [DataRow("replaced")]
    public Task ARefusedDraftIsNeverPutOverWhatCameAfterIt(string after) =>
        WithDraft(PreviewField.Tags, async (listed, host, alpha, beta) =>
        {
            using var replacement = new TestStash();
            await replacement.Open();
            var reused = await replacement.ImportFixture("reused", "still.png");
            Assert.AreEqual(alpha.Id, reused.Id);
            listed.Stash.SqlWhileOpen(RefuseTags);
            Task<Outcome> commit;
            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                await Until(() => host.Preview.PendingCommit is not null);
                commit = host.Preview.PendingCommit!;
                switch (after)
                {
                    case "reopened":
                        host.Preview.Close();
                        host.Preview.Open(alpha);
                        break;
                    case "moved":
                        host.Preview.Open(beta);
                        break;
                    case "typed again":
                        host.TagBox.Text = "newer";
                        break;
                    default:
                        host.Preview.Close();
                        await listed.Listing.Withdraw();
                        listed.Listing.StashReplaced();
                        await listed.Listing.StashOpened(replacement.Store!);
                        host.Preview.Open(reused);
                        break;
                }
            }

            Assert.IsFalse((await commit).Succeeded);
            await listed.Listing.Settle();
            Assert.AreEqual(after == "typed again" ? "newer" : "", host.TagBox.Text);
            Assert.IsTrue(host.Preview.IsOpen);
        });

    [TestMethod]
    [DataRow(PreviewField.Name, false)]
    [DataRow(PreviewField.Name, true)]
    [DataRow(PreviewField.Tags, false)]
    [DataRow(PreviewField.Tags, true)]
    public Task ACardsClickWaitsForACommitAlreadyRunningAndPutsNothingBack(PreviewField field, bool refused) =>
        WithDraft(field, async (listed, host, alpha, beta) =>
        {
            if (refused)
            {
                listed.Stash.SqlWhileOpen(field == PreviewField.Name ? RefuseNames : RefuseTags);
            }

            using (listed.Stash.HoldWrites())
            {
                Assert.AreEqual(KeyAction.None, await host.Press(Key.Enter));
                Assert.IsNotNull(host.Preview.PendingCommit);
                Follow(listed, beta);
                await Task.Delay(300);
                Assert.AreEqual("alpha", listed.Listing.Query, "All is not shown while the commit is held (G19)");
                Assert.IsTrue(host.Preview.IsOpen);
            }

            await listed.Listing.Settle();
            Assert.IsFalse(host.Preview.IsOpen, "the field held nothing to keep, so the click goes on (G16)");
            CollectionAssert.AreEqual(new[] { beta.Id }, listed.Listing.Selection.ToArray());
            Assert.IsFalse(host.Preview.HoldsTypedText);
            Assert.AreEqual(refused ? 1 : 0, listed.Notices.Shown.Count(notice => notice.NamesAProblem));
            if (refused)
            {
                var stored = (await listed.Stash.All()).Single(item => item.Id == alpha.Id);
                Assert.AreEqual("alpha", stored.Name);
                Assert.IsEmpty(stored.Tags);
            }
            else
            {
                await AssertDraftStored(listed, field, alpha.Id);
            }
        });

    [TestMethod]
    public Task ACardsClickWaitsForARenameStillRetryingAFileAnotherProgramHolds() =>
        WithDraft(PreviewField.Name, async (listed, host, alpha, beta) =>
        {
            // The store's reads answer while the rename waits on the file, so only the click's own wait keeps the preview.
            using (new FileStream(alpha.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.AreEqual(KeyAction.None, await host.Press(Key.Enter));
                Assert.IsNotNull(host.Preview.PendingCommit);
                Follow(listed, beta);
                await Task.Delay(300);
                Assert.IsNotNull(host.Preview.PendingCommit, "the rename is still running");
                Assert.IsTrue(host.Preview.IsOpen);
                Assert.IsTrue(listed.Listing.SelectionIntentPending);
            }

            await listed.Listing.Settle();
            Assert.IsFalse(host.Preview.IsOpen);
            CollectionAssert.AreEqual(new[] { beta.Id }, listed.Listing.Selection.ToArray());
            await AssertDraftStored(listed, PreviewField.Name, alpha.Id);
        });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ASecondCardClickedWhileTheDraftIsHeldTakesOverOrStopsWithIt(bool refused) =>
        WithDraft(PreviewField.Name, async (listed, host, alpha, beta) =>
        {
            var gamma = await listed.Stash.Import("gamma", MediaFixtures.DistinctPng(9));
            var renames = CountRenames(listed);
            if (refused)
            {
                listed.Stash.SqlWhileOpen(RefuseNames);
            }

            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                await Until(() => host.Preview.PendingCommit is not null);
                Follow(listed, gamma);
            }

            await listed.Listing.Settle();
            Assert.AreEqual(1, renames(), "asked of the store once");
            Assert.AreEqual(refused ? 1 : 0, listed.Notices.Shown.Count(notice => notice.NamesAProblem));
            Assert.AreEqual(refused, host.Preview.IsOpen);
            if (refused)
            {
                Assert.AreEqual("typed", host.NameBox.Text);
            }
            else
            {
                CollectionAssert.AreEqual(new[] { gamma.Id }, listed.Listing.Selection.ToArray());
                await AssertDraftStored(listed, PreviewField.Name, alpha.Id);
            }
        });

    [TestMethod]
    public Task WordsTypedWhileTheTagsAreHeldAreCommittedBeforeTheCaptureShows() =>
        WithDraft(PreviewField.Tags, async (listed, host, alpha, beta) =>
        {
            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                await Until(() => host.Preview.PendingCommit is not null);
                host.TagBox.Text = "newer";
            }

            await listed.Listing.Settle();
            Assert.IsFalse(host.Preview.IsOpen);
            CollectionAssert.AreEquivalent(new[] { "typed", "newer" }, (await listed.Stash.All()).Single(item => item.Id == alpha.Id).Tags.ToArray());
        });

    [TestMethod]
    public Task OnlyEnterAndDelLeaveThePreviewsFieldsAndOnlyWhileACardIsFollowed() =>
        WithDraft(PreviewField.Name, async (listed, host, alpha, beta) =>
        {
            KeyPlace Goes(Key key, KeyPlace place, KeyModifiers modifiers = KeyModifiers.None) =>
                PendingQueryKeys.PlaceWhileFollowing(key, modifiers, place, listed.Listing);

            foreach (var place in new[] { KeyPlace.PreviewName, KeyPlace.PreviewTags })
            {
                Assert.AreEqual(place, Goes(Key.Enter, place));
                Assert.AreEqual(place, Goes(Key.Delete, place));
            }

            using (listed.Stash.HoldWrites())
            {
                Follow(listed, beta);
                foreach (var place in new[] { KeyPlace.PreviewName, KeyPlace.PreviewTags })
                {
                    Assert.AreEqual(KeyPlace.Preview, Goes(Key.Enter, place));
                    Assert.AreEqual(KeyPlace.Preview, Goes(Key.Delete, place));
                    Assert.AreEqual(place, Goes(Key.Delete, place, KeyModifiers.Control));
                    foreach (var key in new[] { Key.PageUp, Key.PageDown, Key.Escape, Key.Back, Key.Left, Key.Space })
                    {
                        Assert.AreEqual(place, Goes(key, place));
                    }
                }

                Assert.AreEqual(KeyPlace.Field, Goes(Key.Enter, KeyPlace.Field));
            }

            await listed.Listing.Settle();
        });

    /// <summary>The preview open on alpha, found by a search, with "typed" in <paramref name="field"/>; beta the capture whose card is clicked.</summary>
    private static async Task WithDraft(PreviewField field, Func<ListedStash, PreviewRunHost, StashItem, StashItem, Task> check)
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(10));
        var alpha = await listed.Stash.ImportFixture("alpha", "still.png");
        var beta = await listed.Stash.Import("beta", MediaFixtures.DistinctPng(7));
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetQuery("alpha");
        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(alpha);
                if (field == PreviewField.Name)
                {
                    host.FocusNameField();
                    host.NameBox.Text = "typed";
                }
                else
                {
                    host.FocusTagBox();
                    host.TagBox.Text = "typed";
                }

                await check(listed, host, alpha, beta);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    private static void Follow(ListedStash listed, StashItem capture) =>
        listed.CaptureNotification.Open(new CaptureOpening(capture, Edit: null, NotificationInFront: true));

    /// <summary>How many renames have started since: a second refusal's notice takes the first one's place, so notices alone cannot tell.</summary>
    private static Func<int> CountRenames(ListedStash listed)
    {
        var started = 0;
        listed.Renaming.Changed += () => started += listed.Renaming.Busy is null ? 0 : 1;
        return () => started;
    }

    private static async Task AssertDraftStored(ListedStash listed, PreviewField field, long id)
    {
        var stored = (await listed.Stash.All()).Single(item => item.Id == id);
        Assert.AreEqual(field == PreviewField.Name ? "typed" : "alpha", stored.Name);
        CollectionAssert.AreEqual(field == PreviewField.Tags ? new[] { "typed" } : [], stored.Tags.ToArray());
    }

    private static async Task Until(Func<bool> ready)
    {
        for (var i = 0; i < 300 && !ready(); i++)
        {
            await Task.Delay(15);
        }

        Assert.IsTrue(ready(), "did not settle in time");
    }
}
