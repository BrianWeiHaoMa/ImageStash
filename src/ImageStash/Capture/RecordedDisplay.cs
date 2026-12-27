using ImageStash.Seams;

namespace ImageStash.Capture;

/// <summary>
/// The one rule for whether a recording's region still lies on the display it was selected on (G15): that display is
/// there, at the bounds in physical pixels it had. The waiting region, Record and every sample read it here. A change of
/// scaling or working area alone moves none of the region's pixels, so it is no change.
/// </summary>
public static class RecordedDisplay
{
    public const string Reason = "the display its region was on is gone, or changed size or position";

    /// <summary>The failure that ends a recording, on <paramref name="subject"/>, when the displays read now no longer hold <paramref name="selected"/>; null while they do. From any thread.</summary>
    public static Failure? Gone(IScreen screen, Display selected, string subject) =>
        screen.Displays().Any(now => IsStill(selected, now)) ? null : new Failure(Recorder.Action, subject, Reason);

    /// <summary>
    /// Whether <paramref name="now"/> is <paramref name="selected"/>, unmoved. An identity either reading carries must be
    /// the other's too, so one that lost its identity is not taken for it; with none on either side, the primary stays the
    /// primary. Stricter than <c>Summon.SameDisplay</c>, which follows a display that moved: a clip's
    /// rectangle does not move with it.
    /// </summary>
    public static bool IsStill(Display selected, Display now)
    {
        var (was, id) = (selected.Id ?? "", now.Id ?? "");
        return selected.Bounds == now.Bounds
            && string.Equals(was, id, StringComparison.OrdinalIgnoreCase)
            && (id.Length > 0 || selected.IsPrimary == now.IsPrimary);
    }
}
