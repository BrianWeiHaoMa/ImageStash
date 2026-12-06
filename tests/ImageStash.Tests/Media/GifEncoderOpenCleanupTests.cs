using ImageStash.Media;
using ImageStash.Tests.Support;

namespace ImageStash.Tests.Media;

/// <summary>
/// <see cref="GifEncoder.Open(string, int, int, string, TimeSpan)"/> cleanup when an exception occurs after
/// <see cref="FileMode.CreateNew"/> creates the <c>.work\</c> file (G35, R2): the file stream is disposed so zero open
/// handles leak and the file can be deleted immediately.
/// </summary>
[TestClass]
public sealed class GifEncoderOpenCleanupTests
{
    [TestMethod]
    public void ExceptionAfterCreateNewDisposesStreamAndReturnsFailureWithNoLeakedHandle()
    {
        using var scratch = new ScratchFolder();
        var workPath = Path.Combine(scratch.Path, "clip.gif");

        var opened = GifEncoder.Open(
            workPath,
            32,
            24,
            "Recording 2026-10-20 17.30.00",
            TestStash.ShortRetry,
            (_, _) => throw new OutOfMemoryException("simulated allocation failure"));

        Assert.IsFalse(opened.Succeeded, "post-CreateNew exception must return a Failure rather than throw (G35)");
        Assert.AreEqual("Recording 2026-10-20 17.30.00", opened.Failure.Subject);
        Assert.IsTrue(File.Exists(workPath), "CreateNew created the work file before the injected failure");

        // Zero leaked handles: opening exclusively and deleting immediately must both succeed.
        using (var exclusive = new FileStream(workPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.AreEqual(0L, exclusive.Length);
        }

        File.Delete(workPath);
        Assert.IsFalse(File.Exists(workPath));
    }
}
