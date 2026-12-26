# Architecture

## Engine decision

eWeb hosts pages in **Microsoft Edge WebView2**, not CefSharp as first specified.

CefSharp 158.0.70 sets `no_sandbox = true` in `CefSettingsBase` with no way to override it, and its package README states that CEF sandboxing is not supported. That conflicts with the requirement to ship a sandboxed browser. The product owner chose WebView2 on 2026-12-12.

| | WebView2 | CefSharp | Own C++ CEF host |
| --- | --- | --- | --- |
| Chromium sandbox | Yes, verified by test | No | Possible |
| Chromium security updates | Delivered by Microsoft's runtime updater | Ship a new eWeb build | Ship a new eWeb build |
| Control over the engine | Limited to the WebView2 API | Broad | Full |
| Extra dependency | WebView2 Runtime, proprietary | None | None |

## Projects

```
eWeb.App ──► eWeb.UI ──► eWeb.Theming
   │            └──────► eWeb.Security ──► eWeb.Core
   ├──► eWeb.Chromium ──► eWeb.Security
   └──► eWeb.Diagnostics ──► eWeb.Core
```

| Project | Responsibility |
| --- | --- |
| `eWeb.Core` | Interfaces and logic with no UI or engine dependency |
| `eWeb.Chromium` | The only project allowed to use WebView2 types |
| `eWeb.Security` | Navigation policy, log redaction |
| `eWeb.Diagnostics` | Logging setup, engine process inspection |
| `eWeb.Theming` | Midnight Glass colours and control styles |
| `eWeb.UI` | Windows and view models |
| `eWeb.App` | Entry point, dependency injection, global error handling |
| `eWeb.Storage` | Profile database, settings, history, sessions, search engines |
| `eWeb.Profiles` | List of profiles and their folders |
| `eWeb.Privacy` | Filter lists, rule matching, tracking parameters, Shield statistics |
| `eWeb.Network` | Requests eWeb makes itself, such as search suggestions |
| `eWeb.Vault` | Encrypted passwords, addresses and cards |
| `eWeb.Extensions` | Files and catalogues of add-ons |
| `eWeb.Backup` | Backups of a profile, and reading the profiles of other browsers |
| `eWeb.Updater` | Finds, checks and loads new versions. `IUpdateService` is in Core |
| `eWeb.Setup` | Installer and remover. A program of its own for .NET Framework 4.8, built by `tools\New-Release.ps1` and not part of the solution |

The remaining projects are empty until their phase. Service interfaces from the specification are added together with their first implementation, so no interface exists without working code behind it.

## How a window is put together

`WindowManager` owns the windows and opens one `ProfileContext` per profile: a separate service provider with that profile's database, settings and engine. Closing the last window of a profile disposes it. A `BrowserWindowViewModel` owns `TabViewModel`s, and a tab owns either an `IBrowserView` or the view model of a built-in page. Actions are entries in `BrowserCommands`, which shortcuts, menus, buttons and the palette share. A setting is one `Setting<T>` in `BrowserSettings`; the settings page builds its rows from that list.

## How tabs, splits and workspaces work

A window shows one workspace and keeps the tabs of others in a `TabSet`, loaded but hidden. A workspace is never in two windows: `Obtain` takes it from the other window or from `IWorkspaceStore`, where `WindowManager` puts workspaces whose last window closes. `TabArrangement` is the only place that decides the order of tabs; after every change `Arrange` applies it and builds `Strip`, the list of group names and tabs that the tab strip shows. `PageHost` places the pages of a split view with the areas from `SplitGeometry`. Hidden pages are suspended by WebView2 itself, which refuses while a page is visible.

## How the look, the layout and input work

- **Themes:** `Theme` holds colors and measures. `Appearance` turns the current one into WPF resources, so every style uses `DynamicResource`. A theme being edited is shown by the whole program through `Appearance.Preview`.
- **Layout:** one value describes where the bars are and which buttons they hold. `BrowserWindow.ShowBars` applies it.
- **Websites:** `LookAgent` darkens pages with Chromium's own automatic dark mode and adds own CSS as a constructed style sheet. `PageWorld` runs the few scripts eWeb needs in an isolated world.
- **Keys:** `KeyMap` belongs to a profile and is the only place that knows which keys start a command. Menus and tooltips ask it for their text.
- **Gestures:** pages live in other processes and swallow the mouse, so `MouseGestures` uses a low-level hook on its own thread. `GestureReader` is the part without Windows calls, and is unit tested.
- **Dashboard:** widgets are stored as one structured setting. `Dashboard` decides places, `WidgetViewModel` fills them.

## How Shield works

`PrivacyShield` belongs to a profile and implements two interfaces: `IPageShield` for the engine and `IPrivacyShield` for the interface. `FilterLibrary` downloads lists once for all profiles. `FilterEngine` is an immutable index of all enabled rules; a change builds a new one in the background and swaps it in. `ShieldAgent` in `eWeb.Chromium` applies the answers to one page.

- **Requests** are judged in `WebResourceRequested`, pages and frames already in `NavigationStarting`. Chromium can send a cancelled navigation anyway, so the agent also answers its request with 403.
- **Hiding** runs in an isolated world through DevTools protocol calls that stay inside the process. The script waits inside a call from eWeb, so the page gets no function that leads out. `Runtime.enable` is never used because pages can detect it.
- **Statistics** are written in batches. Private pages never reach `Record`.

Measured on the development PC: 144,585 rules build in about 0.25 s once read, use 38 MB, and one request takes about 9 µs.

## How the vault works

`ProfileVault` encrypts each record with AES-256-GCM under a random key. Windows DPAPI protects that key, or a key derived from the master password with Argon2id. `Identification` asks for Windows Hello or the master password before anything secret is shown. The engine reports only which fields exist and where; `WebViewPage` compares the origin of the frame again before it fills.

## How add-ons work

`AddonService` keeps a copy of each add-on in `Addons` in the profile and a list in `addons.json`. `AddonHost` reaches Chromium's extension system through a page without a window. Chromium derives the name of an add-on from its path, so an update reuses the folder. `AddonView` shows popups and options in `AddonWindow`, and cancels every navigation that leaves the add-on.

## How the sniffer works

`NetworkAgent` listens to DevTools protocol events inside the process and fills a `NetworkLog` per tab, with at most 3,000 entries in memory. Cookies and authorization headers are replaced before they are stored. Frames and workers in other processes are attached automatically.

## How network settings, measurements and page tests work

Most network settings become switches of the engine in `WebViewEngine.GetArguments`. Values that a user types are checked by the setting and again when the switch is built, so that none can add a second switch. Encrypted DNS and loading ahead have no switch. `EnginePreferences` writes them into Chromium's `Local State` and `Preferences` while no process of the profile runs, and leaves a file alone that it cannot read completely, because it also holds the key of the cookies.

`WebViewPage` tries `https` before `http` while a navigation starts. It never sends the plain request first. If the encrypted site fails or stays silent for 5 seconds, it either goes back or asks, as the setting says, and remembers the site until eWeb closes. `ProfileProxy` gives the proxy of the profile to all requests that eWeb makes itself. If a configuration script cannot be read, those requests fail instead of going out directly.

`ResourceMonitor` compares two measurements of Windows for each process. The window manager measures every 30 seconds, the task manager every 2 while it is visible. `TestAgent` sends the commands of Chromium's own developer tools for simulated devices, and repeats them for frames and workers with a process of their own. All commands of a change are sent before any answer is awaited, so they count for a reload that follows at once. `DeviceFrame` gives the page its size on screen.

## How backups and experiments work

`ProfileParts` says which tables belong to which part. A test fails when a new table belongs to none. `BackupService` copies the database while it is in use, deletes the parts that were not chosen, and packs the copy. `BackupFile` describes the format. With a password the vault is stored readable inside the encrypted file, because its own key is tied to one Windows account.

To restore, the copy is opened with `ProfileDatabase` in the folder `Restore`, which checks and upgrades it like any profile. Services keep much in memory, so nothing is replaced while eWeb runs: a file `ready` names the parts, and `ProfileDatabase` puts them in place at the next start, in one transaction, before anything is read. Only the vault is merged at once.

Experiments are the fixed list `EngineFlag.All`. `WebViewEngine` writes the file `experiments-starting` before it starts with them and deletes it after a minute or when it stops. If the file is there at a start, the last run ended too early and the experiments are turned off. `--safe-mode` does the same without waiting for that.

## How downloads work

WebView2 announces a file through the page that led to it. `WebViewEngine.Offer` turns that into a `DownloadOffer`, and `DownloadService` decides on the place, the order and whether to ask. Closing a page stops its downloads, so the engine keeps a closed page until they end. An address is saved without showing it through `DownloadSession`: an invisible page opens it and its answer is marked as an attachment.

## How bookmarks and the reading list work

`BookmarkService` and `ReadingList` keep everything in memory and write each change to the database first. Folders and bookmarks share one table with one order. `IconStore` keeps pictures only of sites that the history, the bookmarks or the reading list mention, and forgets them with the last mention. `ArticleReader` takes the text of a page as untrusted input, and `ReaderPage` shows it as plain text.

## Rules that are easy to break

- **Chromium exits with its last page** and forgets session cookies. `WebViewEngine.OnPageCreated` opens an invisible page that keeps it running until the profile closes.

- **Styles** are referenced with `DynamicResource`, so a theme or the animation setting can replace them while eWeb runs.
- **Closing a page that is still starting** waits for Chromium first. `StopAsync` then looks for real processes using the profile folder, because WebView2 does not report one whose window disappeared early.

- **Threading:** engine and page members belong to the UI thread. WebView2 raises its events there.
- **Crashed pages cannot be reused.** The page raises `PageCrashed`, its owner disposes it, and trying again creates a new one.
- **Airspace:** the page is a native window, so WPF cannot draw over it. Notices use their own row, and floating panels must be `Popup` windows.
- **Aborted navigations are ambiguous.** WebView2 reports `ConnectionAborted` for rejected certificates and for downloads, and announces the download afterwards. `WebViewPage.OnNavigationCompleted` sorts these apart.
- **Shutdown:** the app waits for Chromium's processes and running database work, so profile files are released before eWeb closes.

## Data locations

Everything is under `%LOCALAPPDATA%\eWeb`, or the folder given with `--data-dir <path>`: `Logs`, `profiles.json` and one folder per profile in `Profiles`, which holds `profile.db`, `Addons` and Chromium's `Engine` folder.

## Build and test

```powershell
dotnet build eWeb.sln -c Release -p:Platform=x64
dotnet test --solution eWeb.sln -c Release -p:Platform=x64
```

Integration tests start the real engine against loopback-only test sites and show their windows on the screen while they run.
