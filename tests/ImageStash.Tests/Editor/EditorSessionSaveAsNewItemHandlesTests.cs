using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Tests.Support;
using static ImageStash.Tests.Support.EditorSessions;

namespace ImageStash.Tests.Editor;

/// <summary>
/// G26, G29, G35: Save as new item on an animated clip closes Item A's playback and timeline file handles immediately
/// while continuing playback and timeline reading on Item B's own original.
/// </summary>
[TestClass]
public sealed class EditorSessionSaveAsNewItemHandlesTests
{
    [TestMethod]
    public async Task SaveAsNewItemOnAnimatedClipReleasesItemAFileHandleAndContinuesPlayingItemB()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var itemA = await stash.ImportFixture("cat", "animated.gif");
        var clock = new SteppedClock();
        using var session = await Open(stash, itemA, time: clock);
        await Until(() => session.TimelineComplete, "timeline never finished");

        session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 2, 2), HideKind.Black, null)]), 0);
        var saved = await session.SaveAsNewItem();

        Assert.AreEqual(EditEnding.Continued, saved.Ending, saved.Failure?.ToString());
        Assert.IsNotNull(saved.Item);
        Assert.AreNotEqual(itemA.Id, saved.Item.Id);
        Assert.AreEqual(saved.Item.Id, session.Item.Id);

        // Immediately after SaveAsNewItem returns, Item A must have zero open handles from FramePlayer/ClipTimeline:
        // both FileShare.None open and replacing File.Move(..., itemA.FilePath, overwrite: true) must succeed.
        using (var exclusive = new FileStream(itemA.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsGreaterThan(0, exclusive.Length);
        }

        var replacement = Path.Combine(stash.Folder.Root, ".work", "replace-a.gif");
        Directory.CreateDirectory(Path.GetDirectoryName(replacement)!);
        File.Copy(itemA.FilePath, replacement, overwrite: true);
        File.Move(replacement, itemA.FilePath, overwrite: true);

        // Item B continues playing and reading its own original even after Item A was replaced.
        Assert.IsTrue(session.Playing, "Item B keeps playing after Save as new item");
        var startFrame = session.FrameIndex;
        await Until(() => clock.NextDue is not null, "Item B's player never armed its next frame");
        clock.Advance(TimeSpan.FromMilliseconds(350));
        await Until(() => session.FrameIndex != startFrame, "Item B never advanced to its next frame");
        Assert.IsNull(session.FramesFailure);
    }

    [TestMethod]
    public async Task SaveAsNewItemWhileTimelineIsReadingReleasesItemAAndFinishesTimelineOnItemB()
    {
        using var stash = new TestStash();
        await stash.OpenCleanly();
        var itemA = await stash.ImportPicture("long", "long.gif", SyntheticClips.Long(1000, 16, 12));
        using var session = await Open(stash, itemA);

        session.Change(new LayerList([new HideLayer(new PixelRect(0, 0, 4, 4), HideKind.Black, null)]), 0);
        var saved = await session.SaveAsNewItem();

        Assert.AreEqual(EditEnding.Continued, saved.Ending, saved.Failure?.ToString());
        Assert.IsNotNull(saved.Item);
        Assert.AreNotEqual(itemA.Id, saved.Item.Id);

        // Item A's handle is closed immediately even when ClipTimeline was still reading when SaveAsNewItem ran.
        using (var exclusive = new FileStream(itemA.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsGreaterThan(0, exclusive.Length);
        }

        await Until(() => session.TimelineComplete, "retargeted timeline on Item B never finished");
        Assert.HasCount(1000, session.FrameTimes);
        Assert.HasCount(ClipTimeline.MaxThumbnails, session.Thumbnails);
        Assert.IsNull(session.FramesFailure);
    }
}
