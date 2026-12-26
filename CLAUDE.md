# BhMaps

.NET 10 WPF app (Windows) that manages Brawlhalla map art: packs in a library, composed map previews, one-click copy into the game folder with Undo. The project is in maintenance: fixes and small features on a released, public app. Mod tools live in a separate app, not here.

## Build and verify

- `dotnet build BhMaps.slnx -c Release`, `dotnet test --no-build -c Release`, `dotnet format BhMaps.slnx --verify-no-changes` (the CI gate, see `.github/workflows/ci.yml`).
- Tests exist only for BhMaps.Core (`tests/BhMaps.Core.Tests`). Checklist per area: `.claude/verify.md`.
- App commands, flags and pages: `docs/manual.md`.
- Builds while the owner's app runs: use `--artifacts-path <scratch dir>`. Their running exe locks `bin\Release`.

## Hard rules

- Never run the app or tests against the real game folder, real library or real `%APPDATA%\BhMaps`. Make a fake tree with `scripts\make-dev-tree.ps1` and launch with `--game`, `--library`, `--appdata`, `--quiet`. Reason: it writes game files.
- Never launch, close or kill the real game or the owner's running BhMaps. Reason: they play on it.
- All game writes go through `MainViewModel.RunGameWriteAsync`.
- "My Backgrounds" counts only the user's own imports. The game's own files (Default pack, game-only files) are never pictures. Reason: the owner has reported this bug repeatedly. After touching `CustomPictureLibrary`, `MapChoices.PictureGroups` or that switch, check the count with a Default pack holding unreferenced game files.
- Do not copy or translate code from other Brawlhalla mod tools whose repos have no license. Reason: they are all-rights-reserved and BhMaps is GPL-3.0. Write own notes (see `docs/research/colour-schemes.md`).
- Credit stays "BhMaps by aexax" with the repo link in docs and any about screen (GPL section 7(b) term in README).
- Keep personal paths, the owner's real name and the Settings screen (shows the library path) out of the README, docs and screenshots. Reason: the repo is public.

## Finishing work

- End every finished piece of work by rebuilding the owner's run folder `src\BhMaps.App\bin\Release\net10.0-windows` with `dotnet build BhMaps.slnx -c Release` from main. Check `Get-Process BhMaps` first. If their app runs from it, never kill it: wait (poll every 30 s) and say it is pending. Confirm with the dll ProductVersion.
- A finished, merged version is released without asking (owner, 2026-10-08), unless they say no release. Bump `<Version>` in `src/BhMaps.App/BhMaps.App.csproj`, add the manual's "What is new" entry, run `pwsh -File scripts\publish.ps1`.
- Release assets are exactly three: `bhmaps.exe`, `bhmaps-dotnet.zip`, `SHA256SUMS.txt`. Never upload versioned copies (owner called them duplicates).
- The exe is about 63 MB since 3.12.0. `gh release create` with the exe attached failed on upload when it was 135 MB and has not been tried at this size, so keep to what works: create the release as `--draft` with no files, `gh release upload` each file (run the exe in the background, it took over 10 minutes at 135 MB), then `gh release edit --draft=false --latest`. Verify the checksums anonymously.

## Conventions

- Formatter is `dotnet format`. The repo has a `.csharpierignore` so the global csharpier hook skips it. Write files with Windows paths or C# escapes with the Write tool, not Bash heredocs (heredocs collapse `\\`).
- Status text uses Text2 grey, links a thin Text3 underline, color only on the dot. No X on lines that fade; X only on errors.
- UI taste: modern, minimal, dark. Not gamer, Xbox or Steam styling.
- README stays skimmable: at most one short line per feature, details in `docs/manual.md`.
- Review pages: the owner gives the go in chat. No Go controls on artifacts. "I answered" on a review page counts as the go.
