using System.Diagnostics;
using ImageStash.Seams;
using ImageStash.Windows.Tests.Support;
using OwnedSeam = ImageStash.Windows.Tests.Seams.WindowsClipboardRefreshTests.OwnedSeam;

namespace ImageStash.Windows.Tests.Seams;

/// <summary>
/// A capture card's Undo at the seam, on the signed-in user's real clipboard (G16, How G26 holds, S14, N9, R5, G35): the
/// clipboard emptied while it still holds the seam's latest write, that item among its identities, and the write then
/// forgotten, so no refresh writes it back; another program's write since, or an item the write did not carry, left
/// as it is and failing nothing; a clipboard another program holds retried then named, nothing emptied; and, given no
/// item, as an import's last step gives none, the same for whichever items the write carried.
/// </summary>
[TestClass]
public sealed class WindowsClipboardEmptyingTests
{
    private static readonly TimeSpan ShortRetry = WindowsClipboardRefreshTests.ShortRetry;

    [TestMethod]
    public async Task TheLatestWriteHoldingTheItemAmongOthersIsEmptiedAndForgotten()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        var (one, two) = (files.Path("one.png"), files.Path("two.png"));
        var (png, frame) = WindowsClipboardRefreshTests.Still(40);
        Assert.IsTrue((await seam.Write(new ClipboardContent([two], png, frame, [2]))).Succeeded);
        Assert.IsTrue((await seam.Real.Empty(2, ShortRetry)).Value, "a single still's write, its bitmap among it");
        Assert.IsNull(TestClipboard.Read().DibV5, "no bitmap left to paste");
        Assert.IsTrue((await seam.Write(new ClipboardContent([one, two], null, null, [1, 2]))).Succeeded);

        var emptied = await seam.Real.Empty(2, ShortRetry);

        Assert.IsTrue(emptied.Value, $"emptied: the number remembered is the one after the write's own close ({emptied.Failure?.Sentence})");
        var read = TestClipboard.Read();
        Assert.IsEmpty(read.Files, "a paste gets no file that is gone");
        Assert.IsNull(read.Png);
        Assert.IsNull(TestClipboard.Text());
        Assert.IsEmpty(seam.Real.LastWritten, "the write is forgotten");
        Assert.IsFalse((await seam.Real.WriteAgain(1, new ClipboardContent([one], null, null, [1]), ShortRetry)).Value, "so a later Save's refresh writes nothing back (G26)");
        Assert.IsEmpty(TestClipboard.Read().Files);
    }

    [TestMethod]
    public async Task AnotherProgramsWriteSinceOrAnItemNotWrittenLeavesTheClipboardAsItIs()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        var one = files.Path("one.png");
        Assert.IsTrue((await seam.Write(new ClipboardContent([one], null, null, [1]))).Succeeded);

        var notWritten = await seam.Real.Empty(7, ShortRetry);

        Assert.IsTrue(notWritten.Succeeded);
        Assert.IsFalse(notWritten.Value, "an item the write did not carry");
        CollectionAssert.AreEqual(new[] { one }, TestClipboard.Read().Files.ToList());
        CollectionAssert.AreEqual(new long[] { 1 }, seam.Real.LastWritten.ToList(), "the write stays remembered");

        TestClipboard.SetClipboard("elsewhere");
        var changed = await seam.Real.Empty(1, ShortRetry);

        Assert.IsTrue(changed.Succeeded, "a changed clipboard is no failure");
        Assert.IsFalse(changed.Value);
        Assert.AreEqual("elsewhere", TestClipboard.Text(), "the other program's text stands");
    }

    [TestMethod]
    public async Task AClipboardAnotherProgramHoldsIsRetriedThenNamedAndNothingIsEmptied()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        var one = files.Path("one.png");
        Assert.IsTrue((await seam.Write(new ClipboardContent([one], null, null, [1]))).Succeeded);

        Outcome<bool> held;
        using (var holder = OtherProgramHoldingTheClipboard.Start())
        {
            held = await seam.Real.Empty(1, ShortRetry);
            holder.Release();
        }

        Assert.AreEqual($"Couldn't clear the clipboard (the clipboard): {HeldClipboard.Reason}.", held.Failure?.Sentence, "E3, G35");
        CollectionAssert.AreEqual(new[] { one }, TestClipboard.Read().Files.ToList());
        Assert.IsTrue((await seam.Real.Empty(1, ShortRetry)).Value, "the write stays remembered, and empties once let go");
    }

    [TestMethod]
    public async Task AClipboardAlreadyReplacedAndHeldOpenReturnsFalseImmediatelyWithoutWaitingOrFailing()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        Assert.IsTrue((await seam.Write(new ClipboardContent([files.Path("one.png")], null, null, [1]))).Succeeded);
        TestClipboard.SetClipboard("elsewhere");

        Outcome<bool> emptied;
        var clock = new Stopwatch();
        using (var holder = OtherProgramHoldingTheClipboard.Start())
        {
            clock.Start();
            emptied = await seam.Real.Empty(1, TimeSpan.FromSeconds(5));
            clock.Stop();
            holder.Release();
        }

        Assert.IsTrue(emptied.Succeeded, emptied.Failure?.Sentence);
        Assert.IsFalse(emptied.Value, "G16, S14: replaced clipboard returns false without failing");
        Assert.IsLessThan(500, clock.ElapsedMilliseconds, "precheck returns immediately without entering Open's retry loop");
        Assert.AreEqual("elsewhere", TestClipboard.Text());
    }

    [TestMethod]
    public async Task AClipboardReplacedMidRetryWhileStillHeldReturnsFalseWithoutTimingOutAsFailure()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        Assert.IsTrue((await seam.Write(new ClipboardContent([files.Path("one.png")], null, null, [1]))).Succeeded);

        Outcome<bool> emptied;
        var clock = new Stopwatch();
        using (var holder = OtherProgramHoldingTheClipboard.Start())
        {
            clock.Start();
            var clearing = seam.Real.Empty(1, TimeSpan.FromSeconds(5));
            await Task.Delay(150);
            Assert.IsFalse(clearing.IsCompleted, "still retrying while the clipboard holds ImageStash's write");
            holder.ReplaceWithText("replaced mid-retry");
            emptied = await clearing;
            clock.Stop();
            holder.Release();
        }

        Assert.IsTrue(emptied.Succeeded, emptied.Failure?.Sentence);
        Assert.IsFalse(emptied.Value, "G16, S14: mid-retry replacement returns false instead of held-clipboard failure");
        Assert.IsLessThan(2000, clock.ElapsedMilliseconds, "stops retrying once another app replaces the clipboard");
        Assert.AreEqual("replaced mid-retry", TestClipboard.Text());
    }

    [TestMethod]
    public async Task GivenNoItemWhicheverWriteOfFilesIsTheLatestIsEmptiedAndForgottenAndNothingElseIs()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        TestClipboard.SetClipboard("before any write");
        Assert.IsFalse((await seam.Real.Empty(null, ShortRetry)).Value, "no write of ImageStash's yet");
        Assert.AreEqual("before any write", TestClipboard.Text());
        var (one, two) = (files.Path("one.png"), files.Path("two.png"));
        Assert.IsTrue((await seam.Write(new ClipboardContent([one, two], null, null, [1, 2]))).Succeeded);

        var emptied = await seam.Real.Empty(null, ShortRetry);

        Assert.IsTrue(emptied.Value, emptied.Failure?.Sentence);
        Assert.IsEmpty(TestClipboard.Read().Files);
        Assert.IsEmpty(seam.Real.LastWritten, "the write is forgotten");

        Assert.IsTrue((await seam.Write(new ClipboardContent([one], null, null, [1]))).Succeeded);
        TestClipboard.SetClipboard("elsewhere");
        using (var holder = OtherProgramHoldingTheClipboard.Start())
        {
            var changed = await seam.Real.Empty(null, ShortRetry);
            holder.Release();
            Assert.IsTrue(changed.Succeeded, "a held clipboard that holds something else is no failure: " + changed.Failure?.Sentence);
            Assert.IsFalse(changed.Value);
        }

        Assert.AreEqual("elsewhere", TestClipboard.Text(), "the other program's text stands");
    }

    [TestMethod]
    public async Task GivenNoItemAClipboardAnotherProgramHoldsIsRetriedThenNamedAndTheWriteStaysRemembered()
    {
        using var files = new CopiedFiles();
        using var seam = await OwnedSeam.Open();
        var one = files.Path("one.png");
        Assert.IsTrue((await seam.Write(new ClipboardContent([one], null, null, [1]))).Succeeded);

        Outcome<bool> held;
        var clock = Stopwatch.StartNew();
        using (var holder = OtherProgramHoldingTheClipboard.Start())
        {
            clock.Restart();
            held = await seam.Real.Empty(null, ShortRetry);
            clock.Stop();
            holder.Release();
        }

        Assert.AreEqual(HeldClipboard.Reason, held.Failure?.Reason, "E3, G35");
        Assert.IsGreaterThanOrEqualTo(ShortRetry, clock.Elapsed, "retried first");
        CollectionAssert.AreEqual(new[] { one }, TestClipboard.Read().Files.ToList());
        CollectionAssert.AreEqual(new long[] { 1 }, seam.Real.LastWritten.ToList());
        Assert.IsTrue((await seam.Real.Empty(null, ShortRetry)).Value, "and empties once let go");
    }
}
