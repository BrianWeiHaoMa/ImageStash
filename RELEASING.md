# Releasing ImageStash

How a release of ImageStash is made, for a person and for an agent following it step by step. A release is a GitHub
release made by the Release workflow from a tag; nothing else publishes one, and nothing in ImageStash looks for it.

This file says what to do and why. What a script checks, needs and refuses is in its own help
(`Get-Help tools/<script>.ps1 -Full`), and each run prints its own counts and times; none of that is repeated here.

## What a release holds

The release page `https://github.com/BrianWeiHaoMa/ImageStash/releases/tag/v<version>` holds three assets, all
written by `tools/build-release-assets.ps1` from one publish of the tagged tree:

- `ImageStash-<version>-win-x64.msi`: installs ImageStash for the signed-in user without administrator rights, under
  `%LOCALAPPDATA%\Programs\ImageStash`, with a Start Menu entry; a newer MSI upgrades it in place; each install,
  upgrade or repair ends a running copy and then starts ImageStash, as a start by hand; and uninstalling starts
  nothing, removes what it installed, and the folder once nothing else is in it, and leaves the stash and settings
  under `%LOCALAPPDATA%\ImageStash`, and anything the person keeps in the install folder.
- `ImageStash-<version>-win-x64.zip`: the same folder, under `ImageStash/`, to copy onto a PC and run.
- `SHA256SUMS.txt`: the SHA-256 of the MSI and the zip, in the `sha256sum` shape.

The release's title is `ImageStash <version>` and its notes are that version's section of `CHANGELOG.md`, word for
word. `https://github.com/BrianWeiHaoMa/ImageStash/releases/latest` resolves to the newest release.

## The version

The version has one home: `<Version>` in `Directory.Build.props`, three numbers `<major>.<minor>.<patch>`. Every
assembly, the MSI and the asset names carry it. Raise the patch for fixes, the minor for new features or behavior
people will notice, and the major for a change a person must know about before upgrading; no version may break what a
newer build promises to open: every stash, settings file and export an earlier build wrote
(`PRODUCT_SPECIFICATION.md` G31, F11).

A release is the tag `v<version>` on the commit whose `Directory.Build.props` says `<version>`. The Release workflow
refuses a tag of another form, a tag naming another version, and a version with no section in `CHANGELOG.md`.

## Steps

1. On `main`, set `<Version>` in `Directory.Build.props` to the new version.
2. In `CHANGELOG.md`, rename `## [Unreleased]` to `## [<version>] - <YYYY-MM-DD>` (today's date) and add an empty
   `## [Unreleased]` above it. Condense the renamed section, since it becomes the release's notes: under its
   `### Added`, `### Changed`, `### Fixed` or `### Removed` headings, keep the changes people are likely to notice, in
   their words, and sum up the smaller ones in one line; the full entries stay in Git's history. Read the notes as they
   will be published, in `$env:TEMP\notes.md`, after
   `powershell.exe -NoProfile -File tools/check-release.ps1 -Tag v<version> -Only identity -Notes $env:TEMP\notes.md`.
3. Commit both files, for example `Release <version>`.
4. Ready the PC (below), then take the README's pictures again, so the tag's tree shows the build it releases:
   `powershell.exe -NoProfile -File tools/make-readme-screenshots.ps1`. Look at them and commit what changed under
   `docs/screenshots/`. A failed run changes no picture, and its last line names the scene that failed.
5. Run the whole suite on this tree:
   `powershell.exe -NoProfile -File tools/check-release.ps1 -Output $env:TEMP\ImageStash-release`. Go on only once it
   ends with a line starting `check-release: every phase held:` that names every phase but `identity`. If the store's
   version has risen since the last release, check the upgrade too (*The upgrade from an earlier release*). This is the
   release's gate for every phase the workflows cannot run. Then put the PC back (below).
6. Push `main` and wait for the CI workflow's run on that commit to pass (the repository's Actions tab, workflow CI).
   Its artifact `ImageStash-<version>-win-x64` holds the three assets that commit builds.
7. Tag that commit and push the tag:
   `git tag -a v<version> -m "ImageStash <version>"`, then `git push origin v<version>`.
8. The Release workflow (`.github/workflows/release.yml`) runs on the tag: it checks the tag against
   `Directory.Build.props` and `CHANGELOG.md`, runs the suite's hosted phases on the tag's tree, and only once they
   have passed creates the release with the three assets and the notes.
9. Open the release page and check the three assets are there and that the notes are the changelog section.

## Readying the PC

The pictures and the suite run on a person's Windows 11 x64 PC and hold it until they end: the desktop, the pointer and
keyboard, the clipboard, the Run value `ImageStash`, the Recycle Bin and `%LOCALAPPDATA%\ImageStash`. Before they start:

- The .NET SDK `global.json` pins is installed (`dotnet --version` in the repository root prints it), Microsoft Edge
  too, and the internet is reachable for the package restore.
- The shell is an unelevated PowerShell at the repository root, on the interactive desktop: never Git Bash, and not
  "Run as administrator". A standard account serves, or an administrator account with User Account Control on, as
  Windows sets it. Some checks confirm they run unelevated as ImageStash does, and the installer phase shows that the
  MSI needs no administrator rights.
- The desktop stays unlocked and awake throughout; a locked or sleeping one takes no input, and the checks time out.
- The primary display's working area holds 1280 x 752 device-independent pixels, the 1280 x 800 display at 100 % the
  checks are written for less its taskbar. A working area in those pixels is the display's size divided by its scale,
  less the taskbar: a 1920 x 1080 display holds it at 125 % but not at 150 %. On a smaller one the run fails for the
  display's size, not for ImageStash. `powershell.exe -NoProfile -File tools/display-scale.ps1` lists each display's
  current and offered scales, and `-Set <percent>` sets the primary display's; set it back afterwards.
- ImageStash is quit from its tray menu, and `%LOCALAPPDATA%\ImageStash`, the person's own stash and settings, is
  renamed to keep it aside. The scripts refuse to start otherwise.
- ImageStash is uninstalled. The installer phase refuses an installed copy, and it comes last, so a copy forgotten here
  stops the suite only at its end. Uninstalling leaves the stash and settings.
- Every window on the primary display is minimised, and nobody uses the PC until the run ends.

Afterwards, give `%LOCALAPPDATA%\ImageStash` its name back first and install ImageStash second: the installer starts it,
and without that folder it would begin a new, empty stash.

## The suite

`tools/check-release.ps1` is the whole suite a release must pass: phases run in order, stopping at the first that
fails. Its help lists them and what each runs. A check that is skipped or inconclusive counts as a failure, but for the
one `skipped: no -EarlierCommit ...` line, which every run prints (the next section).

- `-Only <phase>` runs one phase alone. `installer` reads what `assets` wrote, so give both the same `-Output`.
- `-NoDesktop` runs only the phases that need no desktop, as the workflows do, whether or not ImageStash is running:
  `powershell.exe -NoProfile -File tools/check-release.ps1 -NoDesktop -Output <empty folder>`.
- `-Output` must be a new or empty folder, and `<Output>-upgrade`, written beside it, new too.
- To build the assets without the suite:
  `powershell.exe -NoProfile -File tools/build-release-assets.ps1 -Output <empty folder>`.

### The upgrade from an earlier release

When the store's version has risen since the last release (`StoreSchema.Steps` in `src/ImageStash/Store/` has gained a
step), prove on the readied PC that this build opens what the last release wrote:

```powershell
powershell.exe -NoProfile -File tools/check-published.ps1 -EarlierCommit v<last version> -EarlierCaption
```

It runs everything the suite's `published` phase does, then publishes that earlier commit, has it fill a stash and save
settings, and opens them with the current build. The commit may be any whose store is at a lower version than this
build's; the run fails on one that is not. `-EarlierCaption` also saves a captioned picture in the earlier build and
finds and pastes it after the upgrade; leave it out only for a commit from before the editor.

## When a run fails

- A failed local run: the last `check-release: phase <phase> failed ...` line names the phase and the reason. Find the
  cause and fix it on `main`. The whole suite need not run again: rerun the check that failed, alone; then, with
  `-Only`, every phase the failure kept from running and every phase the fix could change. A fix to a check reaches that
  check; a fix to ImageStash reaches most phases. Then go on to step 6.
- A failed CI run: the run's log names the check. One that passes on a PC and fails there has most likely met a slower
  or busier machine: make that condition happen on the PC, and see the check fail and then pass, instead of running it
  again until it passes. Then go on as for a local run.
- A failed Release run publishes nothing: the release is created by the workflow's last step, which runs only when
  every step before it passed. Fix the cause as above, delete the tag with `git tag -d v<version>` and
  `git push origin :refs/tags/v<version>`, then do steps 6 and 7 on the fixed commit (with steps 1 to 3 again if the
  fix changes the version or the notes).
- If a release was published and is wrong, do not reuse its version: delete nothing that people may have downloaded,
  make the fix, and release the next patch version.

## The runner

The CI and Release workflows run `tools/check-release.ps1 -NoDesktop` on the GitHub-hosted Windows image their
`runs-on` names. A hosted job runs as an administrator with User Account Control off, so the phases that need a desktop
cannot judge ImageStash there: some checks confirm they run unelevated, as ImageStash does, and rightly fail; and an
elevated install cannot show that the MSI needs no administrator rights. Those phases are step 5's local run.

The README screenshots workflow (`.github/workflows/readme-screenshots.yml`), dispatched by hand from the Actions tab,
runs step 4's script and commits the pictures that changed to the branch. It is the one job that needs a desktop, and
the same elevation may refuse its scenes, so step 4's local run is the route to rely on. The repository variable
`DESKTOP_RUNNER` (Settings, Secrets and variables, Actions, Variables) sends it to another runner by its label, and its
first step, `tools/runner-desktop.ps1`, fails the job on one line when that runner's desktop cannot serve.
