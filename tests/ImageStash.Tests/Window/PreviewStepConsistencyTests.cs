using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// <see cref="PreviewStepClicks"/> awaiting in-flight Enter commits on button clicks while outside-field step keys step at
/// once, recomputing post-commit neighbors (with former-index fallback when leaving the list), and dropping queued turns on
/// window hide/minimise or independent preview close/reopen (G1, G2, G17, G19).
/// </summary>
[TestClass]
public sealed class PreviewStepConsistencyTests
{
    [TestMethod]
    public async Task OutsideFieldStepKeyDuringInFlightEnterRenameStepsAtOnceAndTheRenameLandsOnItsItem()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        foreach (var name in new[] { "cat a", "cat b", "bobcat", "wildcat" })
        {
            await listed.Stash.Import(name);
        }

        await listed.Listing.SetQuery("cat");
        // G4: prefix matches newest-first, then substring matches newest-first.
        CollectionAssert.AreEqual(new[] { "cat b", "cat a", "wildcat", "bobcat" }, listed.Listing.Items.Select(i => i.Name).ToList());
        var results = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(results[2]);
                await host.Press(Key.F2);
                host.NameBox.Text = "cat wild";

                Task<Outcome> renaming;
                using (TestStash.Hold(results[2].FilePath))
                {
                    // Enter commits the rename and returns focus outside the field to Preview.
                    await host.Press(Key.Enter);
                    Assert.AreEqual(KeyPlace.Preview, host.Place);
                    var pending = host.Preview.PendingCommit;
                    Assert.IsNotNull(pending, "Enter rename is in flight");
                    renaming = pending;

                    // G19: Right outside the fields steps at once, from the list as it stands, while the rename is retried (E3).
                    var step = host.Press(Key.Right);
                    Assert.IsTrue(step.IsCompleted, "outside-field step does not wait for the in-flight Enter commit");
                    Assert.AreEqual(KeyAction.StepOn, await step);
                    Assert.AreEqual(results[3].Id, host.Preview.Item?.Id, "stepped to bobcat, next in the list as it stands");
                    CollectionAssert.AreEqual(new[] { results[3].Id }, listed.Listing.Selection.ToList());
                    Assert.IsFalse(renaming.IsCompleted, "the rename is still held");
                }

                var renamed = await renaming;
                Assert.IsTrue(renamed.Succeeded, renamed.Failure?.Sentence);
                CollectionAssert.AreEqual(new[] { "cat wild", "cat b", "cat a", "bobcat" }, listed.Listing.Items.Select(i => i.Name).ToList());
                Assert.AreEqual("cat wild", listed.Listing.Items.Single(i => i.Id == results[2].Id).Name, "the rename lands on the item it was typed for");
                Assert.AreEqual(results[3].Id, host.Preview.Item?.Id, "the preview stays on the item stepped to");
                Assert.AreEqual(KeyPlace.Preview, host.Place, "outside-field step keeps focus outside fields");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task ButtonClickAwaitsInFlightEnterRenameAndUsesFormerIndexWhenItemLeavesList()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        foreach (var name in new[] { "cat one", "cat two", "cat three" })
        {
            await listed.Stash.Import(name);
        }

        await listed.Listing.SetQuery("cat");
        var results = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(results[0]);
                await host.Press(Key.F2);
                host.NameBox.Text = "monday";

                Task click;
                using (TestStash.Hold(results[0].FilePath))
                {
                    await host.Press(Key.Enter);
                    Assert.IsNotNull(host.Preview.PendingCommit);

                    click = host.StepFromField.Step(StepWay.On);
                    Assert.IsFalse(click.IsCompleted, "button click awaits in-flight Enter commit");
                }

                await click;
                Assert.IsNull(listed.Listing.PlaceOf(results[0].Id), "renamed item left the search");
                Assert.AreEqual(results[1].Id, host.Preview.Item?.Id, "steps to the item that took its former place");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task SettledFailedEnterCommitDoesNotBlockLaterStepping()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        await listed.Stash.ImportFixture("first", "still.png");
        await listed.Stash.ImportFixture("second", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0], editingName: true);
                host.NameBox.Text = "blocked";
                using (TestStash.Hold(items[0].FilePath))
                {
                    await host.Press(Key.Enter);
                    await host.Preview.PendingCommit!;
                }

                Assert.IsNull(host.Preview.PendingCommit, "failed commit has settled");
                await host.ClickStep(StepWay.On);
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id, "later step works once earlier failure has settled");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task HidingOrMinimisingWindowDropsQueuedStepsEvenWithTypedTextOrIfReshown()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        await listed.Stash.ImportFixture("one", "still.png");
        await listed.Stash.ImportFixture("two", "transparent.png");
        await listed.Stash.ImportFixture("three", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                // Case 1: Hide with HoldsTypedText and even re-show before the first commit settles.
                await host.OpenPreview(items[0]);
                host.FocusTagBox();
                host.TagBox.Text = "first";

                Task step1, step2;
                using (listed.Stash.HoldStore())
                {
                    step1 = host.StepFromField.Step(StepWay.On, PreviewField.Tags);
                    step2 = host.StepFromField.Step(StepWay.On, PreviewField.Tags);
                    Assert.IsFalse(step1.IsCompleted);

                    // Type a second draft (HoldsTypedText keeps preview open across hide), hide, then re-show.
                    host.TagBox.Text = "never-commit";
                    Assert.IsTrue(host.Preview.HoldsTypedText);
                    listed.WindowShowing.Seen(visible: false, minimised: false);
                    listed.WindowShowing.Seen(visible: true, minimised: false);
                }

                await Task.WhenAll(step1, step2);
                Assert.AreEqual(items[0].Id, host.Preview.Item?.Id, "queued steps dropped across window hide/re-show");
                var tagsAfterHide = (await listed.Stash.All()).Single(i => i.Id == items[0].Id).Tags.ToList();
                CollectionAssert.Contains(tagsAfterHide, "first");
                CollectionAssert.DoesNotContain(tagsAfterHide, "never-commit", "second draft was not committed after hide");

                // Case 2: Minimise while a step is in flight.
                host.TagBox.Text = "third";
                using (listed.Stash.HoldStore())
                {
                    step1 = host.StepFromField.Step(StepWay.On, PreviewField.Tags);
                    step2 = host.StepFromField.Step(StepWay.On, PreviewField.Tags);
                    listed.WindowShowing.Seen(visible: true, minimised: true);
                }

                await Task.WhenAll(step1, step2);
                Assert.AreEqual(items[0].Id, host.Preview.Item?.Id, "queued steps dropped across window minimise");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task IndependentlyClosingAndReopeningPreviewDropsQueuedTurnsWithoutAffectingNewPreview()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        foreach (var name in new[] { "one", "two", "three", "four" })
        {
            await listed.Stash.Import(name);
        }
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0], editingName: true);
                host.NameBox.Text = "renamed-one";

                Task step1, step2;
                using (TestStash.Hold(items[0].FilePath))
                {
                    step1 = host.StepFromField.Step(StepWay.On, PreviewField.Name);
                    step2 = host.StepFromField.Step(StepWay.On, PreviewField.Name);
                    Assert.IsFalse(step1.IsCompleted);

                    // Independently close and reopen Preview on items[2], typing a tag draft there.
                    host.Preview.Close();
                    await host.OpenPreview(items[2]);
                    host.FocusTagBox();
                    host.TagBox.Text = "new-preview-draft";
                }

                await Task.WhenAll(step1, step2);
                Assert.AreEqual(items[2].Id, host.Preview.Item?.Id, "queued turn never stepped the newly opened preview");
                Assert.AreEqual("new-preview-draft", host.TagBox.Text, "draft on newly opened preview stayed uncommitted");
                var stored = await listed.Stash.All();
                Assert.AreEqual("renamed-one", stored.Single(i => i.Id == items[0].Id).Name, "original commit stood");
                Assert.IsEmpty(stored.Single(i => i.Id == items[2].Id).Tags, "queued turn never committed new preview's draft");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task StepPressedAfterRestoringWindowRunsEvenWhileOldInvalidatedTurnIsStillInFlight()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        await listed.Stash.Import("one");
        await listed.Stash.Import("two");
        await listed.Stash.Import("three");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0], editingName: true);
                host.NameBox.Text = "renamed";

                Task staleStep, freshStep;
                using (TestStash.Hold(items[0].FilePath))
                {
                    staleStep = host.StepFromField.Step(StepWay.On, PreviewField.Name);
                    Assert.IsFalse(staleStep.IsCompleted);

                    // Minimise and restore while the old rename is still held, then press Right on the restored window.
                    listed.WindowShowing.Seen(visible: true, minimised: true);
                    listed.WindowShowing.Seen(visible: true, minimised: false);
                    freshStep = host.Press(Key.Right);
                    Assert.IsFalse(freshStep.IsCompleted);
                }

                await Task.WhenAll(staleStep, freshStep);
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id, "fresh step after restore runs once commit settles instead of dying with the stale queue");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task OutsideFieldStepAtTheLastItemDuringInFlightEnterRenameDoesNothingAtOnceThoughTheRenameMovesItOff()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        foreach (var name in new[] { "cat a", "cat b", "bobcat", "wildcat" })
        {
            await listed.Stash.Import(name);
        }

        await listed.Listing.SetQuery("cat");
        // [cat b, cat a, wildcat, bobcat] -> bobcat is at the last index (boundary for StepOn).
        CollectionAssert.AreEqual(new[] { "cat b", "cat a", "wildcat", "bobcat" }, listed.Listing.Items.Select(i => i.Name).ToList());
        var results = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(results[3]);
                await host.Press(Key.F2);
                host.NameBox.Text = "cat bob";

                Task<Outcome> renaming;
                using (TestStash.Hold(results[3].FilePath))
                {
                    await host.Press(Key.Enter);
                    var pending = host.Preview.PendingCommit;
                    Assert.IsNotNull(pending, "Enter rename is in flight");
                    renaming = pending;

                    // G19: at the last item of the list as it stands, Right does nothing, at once, while the rename is retried (E3).
                    var step = host.Press(Key.Right);
                    Assert.IsTrue(step.IsCompleted, "the step at the last item does not wait for the in-flight Enter commit");
                    Assert.AreEqual(KeyAction.StepOn, await step);
                    Assert.AreEqual(results[3].Id, host.Preview.Item?.Id, "bobcat, the last item, stays shown");
                    Assert.IsFalse(renaming.IsCompleted, "the rename is still held");
                }

                var renamed = await renaming;
                Assert.IsTrue(renamed.Succeeded, renamed.Failure?.Sentence);
                CollectionAssert.AreEqual(new[] { "cat bob", "cat b", "cat a", "wildcat" }, listed.Listing.Items.Select(i => i.Name).ToList());
                Assert.AreEqual(results[3].Id, host.Preview.Item?.Id, "the step that did nothing is not made once the rename moves bobcat to the head");
                CollectionAssert.AreEqual(new[] { results[3].Id }, listed.Listing.Selection.ToList());
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task RenameFromNameFieldThatMovesItemOntoBoundaryKeepsNameFieldFocused()
    {
        using var listed = await ListedStash.Open();
        foreach (var name in new[] { "cat a", "cat b" })
        {
            await listed.Stash.Import(name);
        }

        await listed.Listing.SetQuery("cat");
        // [cat b, cat a] -> rename cat b to housecat, moving it to last index (boundary for StepOn).
        CollectionAssert.AreEqual(new[] { "cat b", "cat a" }, listed.Listing.Items.Select(i => i.Name).ToList());
        var results = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(results[0], editingName: true);
                host.NameBox.Text = "housecat";

                await host.Press(Key.PageDown);

                CollectionAssert.AreEqual(new[] { "cat a", "housecat" }, listed.Listing.Items.Select(i => i.Name).ToList());
                Assert.AreEqual(results[0].Id, host.Preview.Item?.Id, "stays on item now at the last boundary");
                Assert.IsTrue(host.Preview.EditingName, "name field stays open and focused on the item still shown (G19)");
                Assert.AreEqual(KeyPlace.PreviewName, host.Place);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }
}
