using System.Globalization;

namespace ImageStash.Store;

/// <summary>
/// F12's automatic names, in local time: <c>Screenshot YYYY-MM-DD HH.MM.SS</c>, <c>Recording YYYY-MM-DD HH.MM.SS</c>,
/// and <c>Pasted YYYY-MM-DD HH.MM.SS</c> for an image saved from the clipboard by either door (G13). Two made in the
/// same second share the name; only their files differ (P1).
/// </summary>
public static class AutoName
{
    public static string Screenshot(DateTimeOffset localNow) => Named("Screenshot", localNow);

    public static string Recording(DateTimeOffset localNow) => Named("Recording", localNow);

    public static string Pasted(DateTimeOffset localNow) => Named("Pasted", localNow);

    private static string Named(string kind, DateTimeOffset localNow) =>
        kind + " " + localNow.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
}
