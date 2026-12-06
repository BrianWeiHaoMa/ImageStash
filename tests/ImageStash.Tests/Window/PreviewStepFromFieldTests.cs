using Avalonia.Input;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// Stepping the preview from inside its name field and tag box by PageDown/PageUp and by ‹ › (G19, G17, G5, G35):
/// typed text commits to the outgoing item first through <see cref="Preview.CommitDraft"/>; focus stays in the same
/// field on the picture stepped to; an unchanged name commits nothing and still steps; an in-flight commit still acts
/// on the item it was typed on; removing the outgoing item from the list (e.g. tagging under Untagged) steps cleanly
/// to the item that took its place; at either end of the list the step does nothing and keeps the field's text and
/// focus; a refused commit keeps the preview on its item.
/// </summary>
[TestClass]
public sealed class PreviewStepFromFieldTests
{
    [TestMethod]
    public async Task PageDownFromTagBoxCommitsToOutgoingItemStepsAndKeepsTagBoxFocusedForNextTag()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("first", "still.png");
        await listed.Stash.ImportFixture("second", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0]);
                await host.Press(Key.T, KeyModifiers.Control);
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                host.TagBox.Text = "cat";
                Assert.AreEqual(KeyAction.StepOn, await host.Press(Key.PageDown));

                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id, "stepped to second picture");
                Assert.AreEqual(PreviewField.Tags, host.LastRestoredField, "tag box stays the field in focus");
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);
                Assert.AreEqual("", host.TagBox.Text, "box cleared for the second picture");

                var stored = await listed.Stash.All();
                CollectionAssert.AreEqual(new[] { "cat" }, stored.Single(i => i.Id == items[0].Id).Tags.ToList(), "first carries cat");
                Assert.IsEmpty(stored.Single(i => i.Id == items[1].Id).Tags, "second does not carry cat");

                // Typing next and pressing Enter tags the second picture.
                host.TagBox.Text = "dog";
                await host.Press(Key.Enter);
                await WaitUntil(async () => (await listed.Stash.All()).Single(i => i.Id == items[1].Id).Tags.Contains("dog"));
                CollectionAssert.AreEqual(new[] { "dog" }, (await listed.Stash.All()).Single(i => i.Id == items[1].Id).Tags.ToList());
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task PageDownAndPageUpFromNameFieldCommitRenameAndLeaveNextPictureNameInEditSelected()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("alpha", "still.png");
        await listed.Stash.ImportFixture("beta", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0]);
                await host.Press(Key.F2);
                Assert.IsTrue(host.Preview.EditingName);
                Assert.AreEqual(KeyPlace.PreviewName, host.Place);

                host.NameBox.Text = "renamed first";
                Assert.AreEqual(KeyAction.StepOn, await host.Press(Key.PageDown));

                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id);
                Assert.AreEqual(PreviewField.Name, host.LastRestoredField);
                Assert.AreEqual(KeyPlace.PreviewName, host.Place);
                Assert.IsTrue(host.Preview.EditingName, "next picture's name is in edit");
                Assert.AreEqual(items[1].Name, host.NameBox.Text);
                Assert.AreEqual(items[1].Name, host.NameBox.SelectedText, "text selected so typing replaces it");

                var stored = await listed.Stash.All();
                Assert.AreEqual("renamed first", stored.Single(i => i.Id == items[0].Id).Name);
                Assert.AreEqual(items[1].Name, stored.Single(i => i.Id == items[1].Id).Name);

                // PageUp with name left unchanged commits nothing and still steps back into edit.
                var beforeStep = host.Preview.Item!;
                Assert.AreEqual(KeyAction.StepBack, await host.Press(Key.PageUp));
                Assert.AreEqual(items[0].Id, host.Preview.Item?.Id);
                Assert.IsTrue(host.Preview.EditingName);
                Assert.AreEqual("renamed first", host.NameBox.Text);
                Assert.AreEqual(beforeStep.Name, (await listed.Stash.All()).Single(i => i.Id == items[1].Id).Name);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task AnUnchangedNameCommitsNothingToTheStoreAndStillSteps()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        await listed.Stash.ImportFixture("first", "still.png");
        await listed.Stash.ImportFixture("second", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            var renameCalls = 0;
            listed.Renaming.Changed += () => renameCalls++;
            try
            {
                await host.OpenPreview(items[0], editingName: true);
                using (TestStash.Hold(items[0].FilePath))
                {
                    Assert.AreEqual(KeyAction.StepOn, await host.Press(Key.PageDown));
                }

                Assert.AreEqual(0, renameCalls, "an unchanged name never calls Renaming.Rename");
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id, "stepped without touching the store");
                Assert.IsTrue(host.Preview.EditingName);
                Assert.IsEmpty(listed.Notices.Shown, "no rename attempted and no refusal raised");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task AnInFlightCommitStillAnsweringAfterPageDownActsOnTheItemItWasTypedOn()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.FromSeconds(30));
        await listed.Stash.ImportFixture("first", "still.png");
        await listed.Stash.ImportFixture("second", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0]);
                host.FocusTagBox();

                Task<KeyAction> step;
                using (listed.Stash.HoldStore())
                {
                    // Enter starts AddTags on items[0] while the store is held; box clears at once.
                    host.TagBox.Text = "delayed";
                    await host.Press(Key.Enter);
                    Assert.AreEqual("", host.TagBox.Text);

                    // PageDown awaits the already-submitted Enter commit before stepping (G17, G19).
                    step = host.Press(Key.PageDown);
                    Assert.IsFalse(step.IsCompleted, "step awaits the in-flight Enter commit before moving");
                    Assert.AreEqual(items[0].Id, host.Preview.Item?.Id);
                }

                Assert.AreEqual(KeyAction.StepOn, await step);
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id);
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                await WaitUntil(async () => (await listed.Stash.All()).Single(i => i.Id == items[0].Id).Tags.Contains("delayed"));
                var stored = await listed.Stash.All();
                CollectionAssert.AreEqual(new[] { "delayed" }, stored.Single(i => i.Id == items[0].Id).Tags.ToList(), "in-flight commit landed on first item");
                Assert.IsEmpty(stored.Single(i => i.Id == items[1].Id).Tags, "never landed on second item");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task TaggingUnderUntaggedStepsToThePictureThatStoodSecondWhetherRefreshLandsBeforeOrDuringStep()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("one", "still.png");
        await listed.Stash.ImportFixture("two", "transparent.png");
        await listed.Stash.ImportFixture("three", "photo.jpg");
        await listed.Listing.ShowScope(Scope.All);
        await listed.Listing.SetUntaggedOnly(true);
        var untagged = listed.Listing.Items;
        Assert.HasCount(3, untagged);

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                // Case 1: PageDown commits and refreshes during the step.
                await host.OpenPreview(untagged[0]);
                host.FocusTagBox();
                host.TagBox.Text = "cat";
                await host.Press(Key.PageDown);
                Assert.AreEqual(untagged[1].Id, host.Preview.Item?.Id, "shows the picture that stood second, never skipping it");
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);

                // Case 2: Enter commits and refreshes BEFORE PageDown decides.
                host.TagBox.Text = "cat";
                await host.Press(Key.Enter);
                await WaitUntil(() => Task.FromResult(listed.Listing.Items.Count == 1));
                Assert.IsNull(listed.Listing.PlaceOf(untagged[1].Id), "second item already left Untagged");

                await host.Press(Key.PageDown);
                Assert.AreEqual(untagged[2].Id, host.Preview.Item?.Id, "still steps to the picture that took its place");
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task AtEitherEndPageDownPageUpAndStepButtonsCommitNothingAndKeepTextAndFocus()
    {
        using var listed = await ListedStash.Open();
        await listed.Stash.ImportFixture("first", "still.png");
        await listed.Stash.ImportFixture("last", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                // On last picture, tag box: PageDown and click › do nothing.
                await host.OpenPreview(items[1]);
                host.FocusTagBox();
                host.TagBox.Text = "unsaved";
                await host.Press(Key.PageDown);
                await host.ClickStep(StepWay.On);
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id);
                Assert.AreEqual("unsaved", host.TagBox.Text, "text stays in tag box at the end");
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place, "focus stays in tag box at the end");
                Assert.IsEmpty((await listed.Stash.All()).Single(i => i.Id == items[1].Id).Tags, "no tag committed at the end");

                // On first picture, name field: PageUp and click ‹ do nothing.
                await host.OpenPreview(items[0], editingName: true);
                host.NameBox.Text = "unsaved name";
                await host.Press(Key.PageUp);
                await host.ClickStep(StepWay.Back);
                Assert.AreEqual(items[0].Id, host.Preview.Item?.Id);
                Assert.IsTrue(host.Preview.EditingName, "name field stays open at the start");
                Assert.AreEqual("unsaved name", host.NameBox.Text, "typed name stays in box at the start");
                Assert.AreEqual(KeyPlace.PreviewName, host.Place);
                Assert.AreEqual(items[0].Name, (await listed.Stash.All()).Single(i => i.Id == items[0].Id).Name, "no rename committed at the start");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task ARefusedCommitStopsPageDownOnTheOutgoingPictureJustLikeClick()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        await listed.Stash.ImportFixture("first picture", "still.png");
        await listed.Stash.ImportFixture("second picture", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0], editingName: true);
                host.NameBox.Text = "blocked rename";
                using (TestStash.Hold(items[0].FilePath))
                {
                    await host.Press(Key.PageDown);
                }

                Assert.AreEqual(items[0].Id, host.Preview.Item?.Id, "preview stays on the picture whose commit was refused");
                var refusal = listed.Notices.Shown.Single(notice => notice.NamesAProblem);
                StringAssert.Contains(refusal.Text, items[0].Name);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task AStepQueuedBehindARefusedCommitDoesNotStepPastTheRefusal()
    {
        using var listed = await ListedStash.Open(storeRetry: TimeSpan.Zero);
        await listed.Stash.ImportFixture("first picture", "still.png");
        await listed.Stash.ImportFixture("second picture", "transparent.png");
        await listed.Listing.ShowScope(Scope.All);
        var items = listed.Listing.Items;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.OpenPreview(items[0], editingName: true);
                host.NameBox.Text = "blocked rename";
                using (TestStash.Hold(items[0].FilePath))
                {
                    var first = host.StepFromField.Step(StepWay.On, PreviewField.Name);
                    var repeat = host.StepFromField.Step(StepWay.On, null);
                    await Task.WhenAll(first, repeat);
                }

                Assert.AreEqual(items[0].Id, host.Preview.Item?.Id, "a repeat queued behind a refused commit stays on the outgoing item");
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    [TestMethod]
    public async Task ClicksOnStepButtonsKeepFocusInTheFieldTheyCameFromAndLeaveFocusOnPictureOtherwise()
    {
        using var listed = await ListedStash.Open();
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
                // From tag box: click › commits tag and keeps tag box.
                await host.OpenPreview(items[0]);
                host.FocusTagBox();
                host.TagBox.Text = "fromclick";
                await host.ClickStep(StepWay.On);
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id);
                Assert.AreEqual(PreviewField.Tags, host.LastRestoredField);
                Assert.AreEqual(KeyPlace.PreviewTags, host.Place);
                CollectionAssert.AreEqual(new[] { "fromclick" }, (await listed.Stash.All()).Single(i => i.Id == items[0].Id).Tags.ToList());

                // From name field: click › commits name and keeps name in edit.
                host.FocusNameField();
                host.NameBox.Text = "renamed by click";
                await host.ClickStep(StepWay.On);
                Assert.AreEqual(items[2].Id, host.Preview.Item?.Id);
                Assert.AreEqual(PreviewField.Name, host.LastRestoredField);
                Assert.IsTrue(host.Preview.EditingName);
                Assert.AreEqual("renamed by click", (await listed.Stash.All()).Single(i => i.Id == items[1].Id).Name);

                // From picture (outside any field): click ‹ leaves focus on picture.
                await host.OpenPreview(items[2]);
                await host.ClickStep(StepWay.Back);
                Assert.AreEqual(items[1].Id, host.Preview.Item?.Id);
                Assert.AreEqual(KeyPlace.Preview, host.Place);
                Assert.IsFalse(host.Preview.EditingName);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }

    private static async Task WaitUntil(Func<Task<bool>> ready)
    {
        for (var i = 0; i < 100 && !await ready(); i++)
        {
            await Task.Delay(15);
        }

        Assert.IsTrue(await ready(), "condition did not settle in time");
    }
}
