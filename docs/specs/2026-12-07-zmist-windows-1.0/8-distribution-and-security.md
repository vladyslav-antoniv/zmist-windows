# 8. Distribution and security — Windows

> **Windows.** §8.2 and §8.3 keep the Mac's rules; §8.1 is how Windows builds
> reach the user.

## 8.1 Release

- **Today: a folder from GitHub Actions.** Every push builds `Zmist.App` as an
  unpackaged, self-contained app for x64 and arm64 and uploads it as a build
  artifact (`Zmist-win-x64`, `Zmist-win-arm64`), with `Zmist.Probe`. The user
  downloads the zip, unpacks it anywhere and runs `Zmist.exe`. Nothing is
  installed: the folder carries .NET 10 and the Windows App SDK.
- **Not signed yet.** Signing needs a code-signing certificate, a paid service
  the owner has not chosen. Until then Windows SmartScreen warns on the first
  run ("Windows protected your PC" → «More info» → «Run anyway»), and the
  README says so.
- **No updates yet.** The Mac plans Sparkle; Windows has no update channel in
  1.0. A new version is a new download. When one is added, it never restarts
  the app during a recording.
- **GitHub Releases** with a signed installer or MSIX come with the
  certificate. Certificates exist only as CI secrets.

## 8.2 What never enters the repository

Same as Zmist for Mac, for Windows files:

- API keys, tokens, certificates (`.pfx`), signing passwords.
- Databases, recordings, screenshots from real calls.
- Anyone's course, work or client files. Test fixtures are written for the
  purpose and contain nothing personal.

`.gitignore` covers these from the first commit. GitHub push protection is the
owner's switch in the repository settings.

## 8.3 Privacy the user is told about

Same as Zmist for Mac:

- Audio is not stored. History, files, screenshots and the index stay on the
  computer (§5.3).
- Zmist reminds the user that the other side should know the conversation is
  being transcribed.
