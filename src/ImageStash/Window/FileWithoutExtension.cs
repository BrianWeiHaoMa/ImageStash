using ImageStash.Files;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;

namespace ImageStash.Window;

/// <summary>
/// An imported file whose name has no extension, which says nothing of what it holds, so the drop card counts it as one
/// to check (F3, G11): what its first bytes begin as decides, read before anything of it reaches <c>.work\</c>. A file on
/// this PC is looked at where it lies, read-only (R3), and then copied in; a browser's picture, whose contents open once,
/// is opened, inspected, copied into <c>.work\</c>, and disposed inside one pool operation so apartment-bound virtual
/// streams never hop back to the UI STA thread (R2). It is staged under its format's first extension, <c>.jpg</c> for a
/// JPEG, which the stored file keeps; one that begins as none of the four formats leaves nothing behind and is skipped as
/// a file without an extension (G12).
/// </summary>
internal static class FileWithoutExtension
{
    /// <summary>
    /// <paramref name="file"/> staged under the extension of the format its content begins as, or the failure that kept
    /// it from being looked at or copied in; null when it begins as none of the four formats.
    /// </summary>
    public static async Task<Outcome<string>?> Stage(StashStore store, DroppedItem file, PictureImport pictures, TimeSpan heldFileRetry)
    {
        if (file.LocalPath is { } path)
        {
            var looked = await Task.Run(() => FormatByContent.Look(path, file.Name, PictureImport.Copy, heldFileRetry));
            if (!looked.Succeeded)
            {
                return looked.Failure;
            }

            return looked.Value is { } format ? await store.Stage(path, ImageFormatExtensions.Of(format)[0]) : null;
        }

        // Open, header read, .work\ copy, and disposal stay inside one pool operation so an apartment-bound COM stream
        // is never read or disposed on the UI STA thread. Any leftover discard notice is raised back on the UI thread.
        var (result, leftOver) = await Task.Run(async () =>
        {
            Stream? source = null;
            string? workPath = null;
            Failure? partialFailure = null;
            try
            {
                source = await file.OpenRead!().ConfigureAwait(false);
                var head = new byte[FormatByContent.HeadLength];
                var count = await source.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false).ConfigureAwait(false);
                if (FormatByContent.Of(head.AsSpan(0, count)) is not { } format)
                {
                    await CloseOwned(ref source).ConfigureAwait(false);
                    return ((Outcome<string>?)null, (Failure?)null);
                }

                var extension = ImageFormatExtensions.Of(format)[0];
                var allocated = store.AllocateWorkPath(extension);
                if (!allocated.Succeeded)
                {
                    await CloseOwned(ref source).ConfigureAwait(false);
                    Outcome<string> refusal = allocated.Failure.Refused
                        ? Failure.Refusal(PictureImport.Copy, file.Name, allocated.Failure.Reason)
                        : new Failure(PictureImport.Copy, file.Name, allocated.Failure.Reason);
                    return ((Outcome<string>?)refusal, (Failure?)null);
                }

                workPath = allocated.Value!;
                await using (var target = new FileStream(workPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await target.WriteAsync(head.AsMemory(0, count)).ConfigureAwait(false);
                    await source.CopyToAsync(target).ConfigureAwait(false);
                }

                await CloseOwned(ref source).ConfigureAwait(false);
                return ((Outcome<string>?)Outcome<string>.Of(workPath), (Failure?)null);
            }
            catch (Exception e)
            {
                // The stream is another program's and opens once, so there is nothing to retry (G35): opening, reading or
                // closing it failed, this file's failure.
                await CloseAfterFailure(source).ConfigureAwait(false);
                if (workPath is not null && File.Exists(workPath) && (await store.Discard(workPath).ConfigureAwait(false)).Failure is { } partial)
                {
                    partialFailure = partial;
                }

                return ((Outcome<string>?)new Failure(PictureImport.Copy, file.Name, HeldFileRetry.ReasonFor(e)), partialFailure);
            }
        });

        if (leftOver is not null)
        {
            pictures.LeftOver(leftOver);
        }

        return result;
    }

    /// <summary>Clears ownership before disposing so a throw during <see cref="IAsyncDisposable.DisposeAsync"/> never disposes twice.</summary>
    private static ValueTask CloseOwned(ref Stream? source)
    {
        var toClose = source;
        source = null;
        return toClose is not null ? toClose.DisposeAsync() : ValueTask.CompletedTask;
    }

    /// <summary>A stream that broke while it was read, let go; a failure closing it adds nothing to the one already named.</summary>
    private static async Task CloseAfterFailure(Stream? broken)
    {
        try
        {
            if (broken is not null)
            {
                await broken.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
        }
    }
}
