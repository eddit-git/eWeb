# Releasing eWeb

## Build

```powershell
tools\New-Release.ps1 -Version 1.0.0
```

This writes to `artifacts\release\1.0.0`:

- `eWeb-1.0.0-setup.exe` installs for the current Windows user, without administrator rights. It adds eWeb to the list of browsers that can be chosen as the default, for `http` and `https`.
- `eWeb-1.0.0-portable.zip` keeps its data in the folder `Data` beside the program.

Both contain .NET, in the version that belongs to the installed SDK. Update the SDK before a release to ship the latest .NET fixes. The WebView2 Runtime is not included. Windows 11 has it, and eWeb offers Microsoft's download page where it is missing.

Options of the installer: `/quiet`, `/dir <folder>`, `/update` (quiet, and opens eWeb again), `/uninstall`. It returns 0 when it worked, 1 when it failed and 2 when eWeb was still running.

## Updates

A build updates itself only if it knows where from and whose signature to trust:

1. Once: `tools\New-UpdateKey.ps1 -Path E:\eweb-update.key`. Keep this file offline, with a copy, and never in the repository. Whoever has it can give every user a program. If it is lost, installed copies cannot update.
2. For each release: `tools\New-Release.ps1 -Version 1.0.0 -Feed https://example.org/eweb/ -KeyFile E:\eweb-update.key -Notes "What is new."` Add `-Channel Beta` for the beta channel.
3. Upload the installer to that folder first, then `stable.json` or `beta.json`.

eWeb checks the ECDSA P-256 signature of the description, refuses versions that are not newer, loads the installer over HTTPS, and compares size and SHA-256 before it starts it. The user always decides when to install.

## Going back

The installer keeps the version before. Run the installer again and choose "Go back". To withdraw a bad release for everyone, publish the good code again with a higher version, because eWeb never accepts a lower one. An older version may refuse a profile whose database a newer one has upgraded. Backups help there.

## Security updates of Chromium

eWeb contains no Chromium. Microsoft updates the WebView2 Runtime on its own schedule. eWeb shows a notice when a newer one is installed, and uses it after a restart. With each release, update the `Microsoft.Web.WebView2` package and check `EngineFlag.CheckedVersion`: the list of experiments and the files in `EnginePreferences` depend on the Chromium version.

## Code signing

The installer is not signed with a certificate, so SmartScreen warns about it. With a certificate, sign `eWeb.exe`, `eWeb.dll` and `Uninstall.exe` before they are packed and the installer before its hash is taken.

## Licences

`LICENSE` and `THIRD_PARTY_NOTICES.md` are packed with the program. Add every new package and filter list to the notices. Filter lists are downloaded by the user's eWeb and are not part of a release. Ship no proprietary codecs or DRM components.