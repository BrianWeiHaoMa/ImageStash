namespace ImageStash.Window;

/// <summary>
/// Quit ImageStash in the tray menu (G3, G16, F4): quits at once unless an edit holds unsaved changes (text still being
/// typed counted, a blank new text draft not), a recording has been started and its clip is not yet in the stash, or an
/// import is still adding files. Otherwise nothing quits: the stash window comes forward as from the tray with one
/// notice naming each of them (the edit by its picture's name) and offering <see cref="QuitAnywayLabel"/>, which runs
/// the app's one quit at once without asking again.
/// </summary>
public sealed class QuitGuard
{
    public const string Action = "Quit ImageStash";
    public const string QuitAnywayLabel = "Quit anyway";

    private readonly Notices notices;
    private readonly Editing editing;
    private readonly Import import;
    private readonly RecordClip recordClip;
    private readonly Action summon;
    private readonly Action keepForward;
    private readonly Action quit;
    private bool quitting;
    private bool asked;

    public QuitGuard(Notices notices, Editing editing, Import import, RecordClip recordClip, Action summon, Action quit, Action? keepForward = null)
    {
        this.notices = notices;
        this.editing = editing;
        this.import = import;
        this.recordClip = recordClip;
        this.summon = summon;
        this.quit = quit;
        this.keepForward = keepForward ?? (() => { });
    }

    /// <summary>Handles Quit ImageStash from the tray menu on the UI thread.</summary>
    public void Request()
    {
        var unfinished = Unfinished();
        if (unfinished.Count == 0)
        {
            asked = false;
            QuitOnce();
            return;
        }

        asked = true;
        using var acting = UserAct.Begin(Action);
        summon();
        notices.Raise(
            Words(unfinished),
            namesAProblem: true,
            button: new NoticeButton(QuitAnywayLabel, () =>
            {
                QuitOnce();
                return Task.CompletedTask;
            }));
    }

    /// <summary>Runs once the tray menu has closed after Quit ImageStash: keeps the summoned window in front when Quit asked (G1, G3, G34).</summary>
    public void MenuClosed()
    {
        if (asked && !quitting)
        {
            asked = false;
            keepForward();
        }
    }

    private List<string> Unfinished()
    {
        var list = new List<string>(3);
        if (editing.Session is { WouldLoseChanges: true } session)
        {
            list.Add($"your unsaved edit of {Notices.Describe([session.Item])}");
        }

        if (recordClip.RecordingUnfinished)
        {
            list.Add("a recording in progress");
        }

        if (import.Busy is not null)
        {
            list.Add("an import in progress");
        }

        return list;
    }

    private static string Words(IReadOnlyList<string> unfinished)
    {
        var joined = unfinished.Count switch
        {
            1 => unfinished[0],
            _ => string.Join(", ", unfinished.Take(unfinished.Count - 1)) + " and " + unfinished[^1],
        };
        return $"Quitting now would end {joined}.";
    }

    private void QuitOnce()
    {
        if (quitting)
        {
            return;
        }

        quitting = true;
        quit();
    }
}
