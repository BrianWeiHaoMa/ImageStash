using System.Drawing;
using Avalonia.Input;
using ImageStash.Editor;
using ImageStash.Layers;
using ImageStash.Media;
using ImageStash.Seams;
using ImageStash.Store;
using ImageStash.Tests.Support;
using ImageStash.Window;

namespace ImageStash.Tests.Window;

/// <summary>
/// The stage's assembled run for arrivals, the editor's pointer and typing hint, Export's footer busy words, Quit
/// naming unfinished work, and the tray menu's separators, driven end to end through <see cref="StashWithTray"/> and
/// <see cref="PreviewRunHost"/>.
/// </summary>
[TestClass]
public sealed class ArrivalsEditorLongActsAndQuitRunTests
{
    [TestMethod]
    public async Task PasteRenameRecentEditPointerQuitExportFooterAndCleanQuitHoldTogetherEndToEnd()
    {
        using var walked = await StashWithTray.Open();
        var listed = walked.Listed;
        listed.Stash.Clock.Zone = SetClock.Ahead;
        await listed.Summon();

        // 1. Paste a picture from the clipboard into the window: arrives named "Pasted <local time>",
        //    shown selected with its name open in edit by the paste's own end (the run never opens it).
        var pastedAt = listed.Stash.Clock.GetLocalNow();
        listed.Clipboard.Reading = Outcome<ClipboardReading>.Of(new ClipboardReading([], MediaFixtures.Bytes("still.png"), null, false));
        long pastedId = 0;

        ControlThread.Run(() => ControlThread.FinishOnDispatcher(async () =>
        {
            var host = new PreviewRunHost(listed);
            try
            {
                await host.Press(Key.V, KeyModifiers.Control);
                await listed.Listing.Settle();
                await host.Preview.Refresh();

                var expectedAutoName = AutoName.Pasted(pastedAt);
                Assert.IsTrue(host.Preview.IsOpen, "the paste's own end opened the preview");
                Assert.IsTrue(host.Preview.EditingName, "with its name open in edit");
                Assert.AreEqual(KeyPlace.PreviewName, host.Place);
                Assert.AreEqual(expectedAutoName, host.NameBox.Text);
                Assert.AreEqual(expectedAutoName, host.NameBox.SelectedText);
                pastedId = host.Preview.Item!.Id;

                // 2. Type a name and press Enter: the item carries it.
                host.NameBox.Text = "fresh reaction";
                await host.Press(Key.Enter);
                await Handing.Eventually(() => listed.Renaming.Busy is null && host.Preview.Item?.Name == "fresh reaction");
                Assert.AreEqual("fresh reaction", (await listed.Stash.Store!.Item(pastedId)).Value!.Name);

                // 3. Close the preview and close the paste's notice by its ×.
                await host.Press(Key.Escape);
                Assert.IsFalse(host.Preview.IsOpen);
                foreach (var notice in listed.Notices.Shown.ToList())
                {
                    listed.Notices.Close(notice);
                }

                // 4. Choose Recent: lists the pasted item, though the run has made no use of it.
                await listed.Listing.ShowScope(Scope.Recent);
                CollectionAssert.AreEqual(new[] { pastedId }, listed.Listing.Items.Select(i => i.Id).ToList(),
                    "a pasted picture is listed in Recent until used (G4)");

                // 5. Open Edit through the stash's own editing and add a text layer.
                var item = listed.Listing.Items.Single();
                Assert.IsTrue((await listed.Editing.Open(item, EditOrigin.Grid)).Succeeded);
                var session = listed.Editing.Session!;
                session.HitTolerance = 2;
                session.Tool = session.Text();
                session.Click(4, 4);
                session.SetTypedText("hello");

                // While its text is typed, the Text row says how typing is finished.
                Assert.AreEqual("Type; Enter adds a line · Ctrl+Enter or Esc to finish", session.OptionHint);

                // Once typing is finished, the pointer's rule answers resize over a corner and move over the body.
                session.EndTyping();
                var handles = LayerGeometry.Handles(session.Layers, 0, session.OriginalSize);
                var corner = handles.Single(h => h.Handle == Handle.TopLeft).At;
                var box = ((TextLayer)session.SelectedLayer!).Box;
                var body = new PointF(box.X + box.Width / 2f, box.Y + box.Height / 2f);
                Assert.AreEqual(EditorPointer.ResizeNwSe, session.PointerAt(corner));
                Assert.AreEqual(EditorPointer.Move, session.PointerAt(body));

                // 6. Choose Quit ImageStash from the tray's menu: quit has not run, window was summoned,
                //    and a notice names the unsaved edit by the item's name and offers "Quit anyway".
                listed.WindowShowing.Seen(visible: false, minimised: false);
                walked.ChooseQuit();
                Assert.AreEqual(0, walked.Quits);
                Assert.AreEqual(1, walked.Summons);
                var quitNotice = listed.Notices.Shown.Single();
                StringAssert.Contains(quitNotice.Text, "fresh reaction");
                Assert.AreEqual(QuitGuard.QuitAnywayLabel, quitNotice.Button?.Label);

                // 7. Close the Quit notice by its × and save the edit.
                listed.Notices.Close(quitNotice);
                Assert.IsTrue((await listed.Editing.Save()).Succeeded);

                // 8. Export stash… to a scratch path: the window's busy words are the export's while it runs and gone once it ends.
                var archive = listed.Stash.Outside("assembled-export.zip");
                listed.Dialogs.SaveAnswer = () => Task.FromResult<string?>(archive);
                var busySeen = new List<IReadOnlyList<string>>();
                walked.FooterBusy.Follow(() => busySeen.Add(walked.FooterBusy.Current()));
                var exported = await walked.Page().Export(null!);
                Assert.IsTrue(exported.Succeeded, exported.Failure?.Sentence);
                Assert.IsTrue(busySeen.Any(words => words.Any(w => w.StartsWith($"Exporting your stash to {archive}", StringComparison.Ordinal))));
                Assert.IsEmpty(walked.FooterBusy.Current());

                // 9. Choose Quit ImageStash again: the quit runs, once.
                walked.ChooseQuit();
                Assert.AreEqual(1, walked.Quits);

                // 10. The tray's menu lists Quit ImageStash last, set apart from Settings.
                var entries = walked.Tray.Entries;
                Assert.AreEqual(TrayMenu.SettingsHeader, entries[^2].Header);
                Assert.AreEqual(TrayMenu.QuitHeader, entries[^1].Header);
                Assert.IsTrue(entries[^1].SeparatorBefore, "Quit ImageStash is set apart from Settings (G34)");
                Assert.IsTrue(entries.Single(e => e.Header == TrayMenu.TakeScreenshotHeader).SeparatorBefore);
                Assert.IsTrue(entries.Single(e => e.Header == TrayMenu.PauseHeader).SeparatorBefore);
            }
            finally
            {
                await host.LetGo();
            }
        }));
    }
}
