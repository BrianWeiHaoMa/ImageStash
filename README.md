# ImageStash

[![CI](https://github.com/BrianWeiHaoMa/ImageStash/actions/workflows/ci.yml/badge.svg)](https://github.com/BrianWeiHaoMa/ImageStash/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/BrianWeiHaoMa/ImageStash)](https://github.com/BrianWeiHaoMa/ImageStash/releases/latest)
[![License: MIT](https://img.shields.io/github/license/BrianWeiHaoMa/ImageStash)](LICENSE)

Discord, Facebook, WeChat, and other chat apps each keep their own collection of your reaction pictures and GIFs—so the
perfect reaction you saved in one is nowhere to be found in the next. **ImageStash** puts all of them in one place on
your Windows 11 PC, one shortcut away from any app.

While you're typing a message, press `Ctrl+Alt+Space`, type a couple of letters, and press Enter. The picture pastes
straight into your message box, ready for you to send.

Add pictures by dragging in files or folders, pasting from your clipboard, taking a quick screenshot, or recording a
short GIF of your screen. Add meme captions, crop, trim, blur, or draw on anything without ever touching the original.

<img src="docs/screenshots/demo.gif" width="840" alt="Animated demo of ImageStash: pressing Ctrl+Alt+Space over a chat window to search and paste a reaction picture, capturing a screenshot and recording a GIF straight to the stash, tagging and adding a meme caption in the editor, and pasting the finished GIF into another chat.">

## Install

Download the installer from the [latest release](https://github.com/BrianWeiHaoMa/ImageStash/releases/latest)
(Windows 11, 64-bit):

- **`ImageStash-<version>-win-x64.msi`** — Recommended. Installs for your account (no admin password needed) and adds a
  Start Menu shortcut.
- **`ImageStash-<version>-win-x64.zip`** — Portable version. Unzip anywhere and run `ImageStash.Windows.exe`.

> **Windows warning on first run:** ImageStash is not code-signed, so Windows will show a *"Windows protected your PC"*
> popup the first time you run it. Click **More info**, then **Run anyway**. (PCs with Windows Smart App Control
> turned on will block it and aren't supported.)

Once installed, ImageStash sits quietly in your system tray and starts with Windows (you can change that in Settings).

## How to use it

| Shortcut | What it does |
|---|---|
| `Ctrl+Alt+Space` | Open your stash over any app, type to search by name, tag, or caption, and press `Enter` to paste. |
| `Ctrl+PrtScn` | Drag to screenshot part of your screen straight into your stash. |
| `Ctrl+Shift+PrtScn` | Drag to record a short GIF of your screen straight into your stash. |
| `Ctrl+E` | Edit the selected picture: add meme text, crop, trim GIFs, blur, or draw. |
| `Ctrl+T` / `Ctrl+D` | Tag (`Ctrl+T`) or favorite (`Ctrl+D`) pictures so they're easy to find later. |

You can also drag files or folders straight onto the window to add them, and customize any shortcut in Settings
(right-click the tray icon).

| Browse & filter by tags | Preview details & tags | Edit without touching originals |
|---|---|---|
| <img src="docs/screenshots/grid.png" width="290" alt="ImageStash grid view showing captioned reaction pictures organized with scope and tag chips at the top."> | <img src="docs/screenshots/preview.png" width="290" alt="Preview of a captioned cat reaction picture showing its file details, tags, favorite star, and Paste, Copy, and Edit buttons."> | <img src="docs/screenshots/editor.png" width="290" alt="Layered editor showing a reaction picture with a meme caption, blur, and arrow, plus Text, Crop, Hide, and Draw tools."> |

## Good to know

- **Private and offline.** Your pictures stay as ordinary files on your PC. There's no account, no cloud, and no
  tracking—and uninstalling keeps your pictures.
- **Originals stay safe.** Captions, crops, trims, blurs, and drawings are saved as layers you can change or revert
  anytime.
- **Supports images and GIFs.** Works with PNG, JPEG, GIF, and WebP (still or animated). Screen recordings are saved as
  silent GIFs.
- **Manual updates.** There is no auto-updater. To update, download a newer release and install it over the old one—your
  pictures, tags, edits, and settings stay intact.

## Want the full details?

- [`PRODUCT_SPECIFICATION.md`](PRODUCT_SPECIFICATION.md) — Everything ImageStash does and promises.
- [`TECHNICAL_SPECIFICATION.md`](TECHNICAL_SPECIFICATION.md) — How it works under the hood.
- [`CHANGELOG.md`](CHANGELOG.md) — What changed in each release.

## License

MIT — see [`LICENSE`](LICENSE). ImageStash ships with third-party libraries under their own licenses, listed in
[`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt); every download carries both files.
