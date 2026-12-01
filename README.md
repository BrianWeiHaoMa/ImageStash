# ImageStash

[![CI](https://github.com/BrianWeiHaoMa/ImageStash/actions/workflows/ci.yml/badge.svg)](https://github.com/BrianWeiHaoMa/ImageStash/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/BrianWeiHaoMa/ImageStash)](https://github.com/BrianWeiHaoMa/ImageStash/releases/latest)
[![License: MIT](https://img.shields.io/github/license/BrianWeiHaoMa/ImageStash)](LICENSE)

Discord, Facebook, WeChat, and other social media platforms each keep their own collection of your reaction pictures and GIFs, and none of them carry
over: the perfect reaction you saved in one is nowhere to be found in the next. ImageStash is one collection for every
app you chat in. It keeps all your reaction pictures and GIFs in a single stash on your own PC, one shortcut away from
any chat on Windows 11: while you type a message, press `Ctrl+Alt+Space`, type two letters of a picture's name, tag or
saved caption and press Enter. The picture is in the message box you were typing in, the message still yours to send.

Fill the stash by dropping files or folders on it, pasting, screenshotting a region or recording a few seconds of the
screen as a GIF. Find any picture again by thumbnail, tag, name, saved caption, favorite or recent use. Caption,
crop, trim, blur or draw on it while the original stays untouched.

<img src="docs/screenshots/demo.gif" width="840" alt="Animated demo of ImageStash: pressing Ctrl+Alt+Space over Friends Chat, typing my, and double-clicking the ON MY WAY snail reaction to paste it inline; capturing a photo straight to the stash with Ctrl+PrtScn and recording a live animated rocket clip as a GIF with Ctrl+Shift+PrtScn; tagging the new GIF hype, rocket, and launch in the pinned grid with Ctrl+T; trimming it and adding a SHIP IT meme caption in the layered editor with Ctrl+E; and pasting the captioned animated GIF into dark-themed Team Chat via Ctrl+Alt+Space and searching hype.">

## Install

On a Windows 11 PC (x64), download one of these from the
[latest release](https://github.com/BrianWeiHaoMa/ImageStash/releases/latest):

- **`ImageStash-<version>-win-x64.msi`**, the installer: it installs ImageStash for you alone, with no administrator
  rights, in `%LOCALAPPDATA%\Programs\ImageStash`, with a Start Menu entry, and starts it once it has installed,
  upgraded or repaired it. Uninstalling it (Settings, Apps, Installed apps) removes what it installed and keeps your
  pictures, even ones you moved into that folder.
- **`ImageStash-<version>-win-x64.zip`**: the same program as a folder. Unzip it anywhere you like and run
  `ImageStash.Windows.exe` in it.

`SHA256SUMS.txt` beside them holds the SHA-256 of both.

The download is not signed, so Windows warns before you run it the first time: where it says "Windows protected your
PC", choose **More info**, then **Run anyway**. A PC with Smart App Control turned on blocks it, and is not supported.
ImageStash starts with Windows and sits in the tray (among the hidden icons at first). You can turn off Start with
Windows in Settings. The first run with an empty stash opens the pinned window. If a shortcut is unavailable, a
notification above the tray says why and offers to open its Settings row. Starting ImageStash yourself, from the
Start Menu or its `ImageStash.Windows.exe`, opens the stash window, as a click on its tray icon does.

## Quick start

| Press | What happens |
|---|---|
| `Ctrl+Alt+Space` | In any app, the stash opens beside the text caret, the search box ready. |
| Two letters, then `Enter` | The first match is pasted into the app you came from. Nothing is sent. |
| `Ctrl+PrtScn` | Drag a rectangle: the screenshot is in the stash and on the clipboard. |
| `Ctrl+Shift+PrtScn` | Drag a rectangle, press Record, then Stop: the clip is a GIF in the stash and on the clipboard. |
| `Ctrl+E` | Edit the selected picture with Text, Crop, Trim, Hide and Draw. Use `Ctrl+V` to paste words into a caption or a color code into the picker's Hex field. Press Enter in Hex to apply the color. |
| `[` / `]` | In the editor with Trim chosen, keep the clip from, or up to, the frame showing. While trimmed, play loops the kept frames; dragging a handle shows the frame it lands on. |
| `Ctrl+T` | Tag the selected pictures: type a word and press Enter. In a picture's preview, it goes to the preview's tag box. |
| `Space`, then the arrows | Preview the selected picture, then step to the previous or next one in the grid; the preview's ‹ and › do the same. |
| `Left` / `Right` | Move to the previous or next picture from the grid or from an empty search box. |
| `Shift`+arrows | Extend or shrink a range of pictures in the grid. From the search box, use `Shift+Up` or `Shift+Down`. |
| `Home` / `End` | With the grid focused, select the first or last picture in the current list. |
| `Page Up` / `Page Down` | With the grid focused, move the selection by one screenful of rows and keep its column. |
| `Ctrl+1` to `Ctrl+4` | Show Recent, Hot, Favorites or All from the search box or grid. By default the search stays; the lit scope's key clears it. |
| `Ctrl+,` | Open Settings from the search box or grid. |

A registered global shortcut takes precedence if you assign it one of these scope or Settings combinations.

Search matches names, tags and words you saved in the Text tool's Meme, Label or Caption bar, including edits from
earlier versions. Type part of the caption, click a tag chip to narrow the results, and press Enter to hand off the
selected picture with its edits. A search finds pictures across the whole stash and lists first the matches of the
scope you are in, whose chip stays lit; choosing another scope keeps the search, and choosing the lit one clears it.

A new screenshot, recording or stashed clipboard image appears in Recent before you use it. Hot, beside Recent, lists
the pictures you have pasted, copied or dragged out again and again over the last few days, the hottest first; one used
once never shows there. Hot and Recent keep their order while you work. Opening ImageStash again or choosing a scope
applies the latest order. Click a tag chip or pick a tag from Every tag to filter the
grid: lit tags move to the front in query order, and the remaining chips narrow to tags that can filter the matches
further, matching what typing in the search box shows. Click a lit chip to remove its word from the search; removing
the last one restores the unfiltered chip row. A chip can complete
the unfinished last word, as in `cat jo` becoming `cat joy`. Every tag lets you pick existing tags that are missing
from the row. The Every tag lists in the chip row and tag field, as well as the tag chips in Add tags… and the preview,
show how many pictures in the whole stash carry each tag. Right-click a live tag chip or an entry in Every tag to pin
or unpin it (Pin tag / Unpin tag), or choose Rename tag… to edit it in place. Pinned tags stand in their own section
ahead of the other tag chips while at least one is pinned, staying in reach across restarts, and drag within that
section to rearrange them; when a pinned tag cannot
filter the current search its chip is grey, still taking dropped tiles, drags within the pinned section, and its menu. Enter saves one word and merges
into an existing tag if you type its name. Esc cancels. The same menu can remove
the tag from all its pictures, with Undo in the notice. Drop tiles onto a tag chip to give them that tag, or onto
Favorites to star them. Drop files or a folder onto the window to add them. Apply a tag or favorite change to a
selection of two or more pictures, or drop tiles onto a tag chip or Favorites, and a notice tells you how many
pictures changed. Click Undo on that
notice to reverse its change. `Ctrl+Z` runs the newest available Undo in the grid or in the preview outside its fields.
`Ctrl+D` makes the selected pictures favorites, or takes them off: a favorite's tile carries a small star,
and so does its preview, where a click on the star does the same. Rest the pointer on a tile to see its name, up to
three tags and a star for a favorite. The tray icon's right-click menu holds the captures, Pause shortcuts, Settings
(where each shortcut can be changed) and Quit. While shortcuts are paused, Settings offers Resume. The stash footer
offers it too when it fits. The tray icon shows a red dot during a recording. At other times it shows a pause badge
while shortcuts are paused, or a warning badge when Pause is off and a shortcut is unavailable. The tooltip names
unavailable shortcuts.

| The grid, with tags as chips | A picture's preview | The editor, edits kept as layers |
|---|---|---|
| <img src="docs/screenshots/grid.png" width="290" alt="The pinned ImageStash window showing All: thirteen photographs in justified rows, most captioned as memes, such as a yawning cat with MONDAY AGAIN, a snail with ON MY WAY, a cup of coffee with BUT FIRST, COFFEE and an owl with I SAW THAT, and some plain, such as cupcakes, a hamster and a sunflower; the favorites marked with a small star; the first selected; above them the chips Recent, Hot, Favorites and All, shown as a clock, a flame, a star and a grid, then the commonest tags from #food, #tired and #cat on, and at the row's end the chip that lists every tag, a tag with a chevron; and the footer reading 13 items."> | <img src="docs/screenshots/preview.png" width="290" alt="The preview of the picture monday: a photograph of a tabby cat yawning as it stretches, captioned MONDAY AGAIN, a yellow arrow pointing at its yawn and its raised back end blurred; below it JPG, 960 × 640 and its file size, when it was added, Edited here: text, hide, draw mark, the original is kept; its tags cat, mood and tired, each with how many pictures carry it; and the buttons Paste into Chat, Copy and Edit; above, beside its name, a star to make it a favorite."> | <img src="docs/screenshots/editor.png" width="290" alt="The editor on monday: Undo, Redo and Compare above the photograph with its caption, blur and arrow live over the original, the tools Text, Crop, Hide and Draw with Text current, the presets Meme, Caption bar and Label, the font Impact and the text colors, with Click the picture to add text, Cancel, the output size 960 × 640 and Save."> |

## Things to know

- **Your pictures stay on your PC,** as ordinary files in `%LOCALAPPDATA%\ImageStash\stash`, which Settings can move.
  Uninstalling keeps them. Back that folder up, or use Export stash… in Settings to carry everything to another PC.
- **Nothing leaves your PC.** There is no account, cloud, sync or telemetry, and a link is never fetched.
- **There is no updater.** A new version is a new download from the releases page; the foot of Settings says which
  version you have. Installing a new one over the old one keeps your pictures, tags, edits and settings, and starts
  the new version in place of the one it closed.
- **Edits never touch the original.** Text, crops, trims, blurs and drawings stay layers you can change or remove at
  the next Edit. Undo and Redo sit beside Compare. Use the trash button beside the tool options to remove the selected
  layer, or choose Revert to original to remove every layer.
- **Nothing claims delivery.** ImageStash puts the picture on the clipboard and presses `Ctrl+V` in the app you came
  from; when it cannot, it says "Copied · press Ctrl+V". Where an app ignores pastes, drag the picture into it or use
  Save a copy….
- **What it takes:** PNG and JPEG as stills (an animated PNG is handled as a still), and GIF and WebP, still or
  animated. Recordings are silent GIFs; video and sound are not taken. Windows 11 on x64 only, in English.

## Read more

- [`PRODUCT_SPECIFICATION.md`](PRODUCT_SPECIFICATION.md): everything ImageStash does and promises, and what it does
  not; [`TECHNICAL_SPECIFICATION.md`](TECHNICAL_SPECIFICATION.md): how each promise holds.
- [`CHANGELOG.md`](CHANGELOG.md): what changed in each release; [`RELEASING.md`](RELEASING.md): what a release holds
  and how one is made.

## License

MIT, in [`LICENSE`](LICENSE).
