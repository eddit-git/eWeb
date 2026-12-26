# Project status

**Current phase:** all 12 phases have been worked on by 2026-12-12. Two parts are open: the performance measurements of phase 11, skipped on request, and the localization of phase 12.

Tested on one PC: Windows 11 Pro 10.0.26100, WebView2 Runtime 158.0.4370.61, 100% display scaling.

## Phase 2: shell, navigation, tabs, omnibox

### Completed

- Window with its own title bar, tab strip, toolbar, menus, dialogs, find bar, command palette and optional status bar.
- Tabs: reorder, pin, mute, duplicate, unload, detach, move between windows without reloading, reopen, bulk close.
- Address bar: searches, history, open tabs, calculations, `@tabs`, `@history`, `@settings`, search keywords, completion, look-alike address warning, certificate details.
- Built-in pages `eweb://newtab`, `eweb://settings` and `eweb://about`. They are native controls that no website can open or reach.
- All shortcuts of the specification whose feature exists. They also work while a page has the keyboard.
- Full, reduced and no animation.

### Files

New: `src/eWeb.UI/BrowserWindow.xaml`, `src/eWeb.UI/Shell`, `src/eWeb.UI/Controls`, `src/eWeb.UI/Pages`, `src/eWeb.Theming/Controls.xaml`, `src/eWeb.Theming/Styles.cs`, `src/eWeb.Network/SuggestionClient.cs`, `src/eWeb.Security/HostInspector.cs`.
Changed: `src/eWeb.Chromium`, `src/eWeb.App`. Removed: the phase 1 `MainWindow` and `MainViewModel`.

## Phase 3: profiles, settings, database, sessions

### Completed

- Profiles with their own Chromium processes, cookies, cache, history and settings. Guest and disposable sessions delete their folder when they close.
- Private windows that write nothing to history, sessions or the cookie store of the profile.
- One SQLite database per profile in WAL mode with migrations, an integrity check at start and recovery from a damaged file.
- Settings page built from one list of definitions, with search, levels, reset and markers for changed settings.
- Session restore after a restart or a crash. Tabs load when they are first shown.
- Opening eWeb twice passes the address to the running browser.

### Files

New: `src/eWeb.Storage`, `src/eWeb.Profiles`, `src/eWeb.App/ProfileContextFactory.cs`, `src/eWeb.App/SingleInstance.cs`, most of `src/eWeb.Core`.

## Phase 4: eWeb Shield

### Completed

- Request blocking, exceptions and element hiding with EasyList-style rules, own rules, and 18 offered lists that update themselves.
- Protection levels for everything and per site, with a toolbar menu that shows what was blocked on the page.
- Tracking parameter removal, referrer limits, opt-out signal, tracking prevention level, experimental fingerprinting options.
- Dashboard with totals, days, sites, servers, events and deletion. A tester that names the rule and list that block an address.

### Files

New: `src/eWeb.Privacy`, `src/eWeb.Core/Shield.cs`, `src/eWeb.Storage/ShieldStore.cs`, `src/eWeb.Chromium/ShieldAgent.cs`, `src/eWeb.Chromium/ShieldScripts.cs`, `src/eWeb.UI/Pages/PrivacyViewModels.cs`, `PrivacyPage.xaml`, `ShieldPage.xaml`, `src/eWeb.UI/Controls/ShieldButton.xaml`, `FILTERS.md`.
Changed: `WebViewPage`, `WebViewEngine`, `ProfileContextFactory`, database migration 2, settings, commands and menus.

## Phase 5: vault, autofill, cookies, permissions

### Completed

- Vault for passwords, addresses and cards. Encrypted records, optional master password (Argon2id), Windows Hello, generator, strength and reuse checks, optional leak check, CSV import and export, encrypted backup.
- Filling only on the site an account belongs to, after a click, with an offer to save new accounts.
- Cookies and storage per site, with rules for what to keep when eWeb closes.
- Permissions per site, asked in eWeb's own bar, for once, for a time or for good.

### Files

New: `src/eWeb.Vault`, `src/eWeb.Core/Vault.cs`, `SiteData.cs`, `Permissions.cs`, `src/eWeb.Chromium/SiteDataSession.cs`, the pages `VaultPage`, `SiteDataPage` and `PermissionsPage`.

## Phase 6: history, bookmarks, downloads, reading list

### Completed

- History page with search, periods, sites, single and bulk deletion, named and automatic sessions, export and import.
- Bookmarks with nested folders, tags, favorites, own pictures, a bar, the star, duplicates, broken links, HTML import and export.
- Download manager: pause, resume, retry, queue, sorting into folders, warnings, checksums, progress in the toolbar and the taskbar.
- Reading list with the saved text of pages, reader mode, side panel, page for clearing browsing data.

### Files

New: `src/eWeb.Core/Downloads.cs`, `Bookmarks.cs`, `BookmarkHtml.cs`, `SessionFile.cs`, `src/eWeb.Security/DownloadSafety.cs`, `src/eWeb.Chromium/Transfers.cs`, `ArticleReader.cs`, `src/eWeb.Storage/BookmarkService.cs`, `ListStores.cs`, `src/eWeb.Network/DownloadService.cs`, `LinkChecker.cs`, the pages `HistoryPage`, `ClearDataPage`, `BookmarksPage`, `DownloadsPage`, `ReadingListPage` and `ReaderPage`, the controls `BookmarkBar`, `BookmarkForm`, `DownloadButton` and `SidePanel`.
Changed: database migration 4, history service, commands, menus, address bar.

## Phase 7: workspaces and advanced tabs

### Completed

- Workspaces with their own tabs, groups, split views, side panel and bookmarks folder. Their tabs stay loaded while another workspace is shown and return after a restart.
- Tab groups with names and colors that fold or stack, nested tabs at the side, selection of several tabs, rules that group sites, grouping by site.
- Tabs at the top, bottom, left or right. At the side they can shrink to pictures.
- Split view with two to four panels, movable dividers, and dropping a tab at the edge of a page.
- Tabs sleep when nobody looks at them and can be unloaded after hours. Pinned tabs, sound, calls, downloads and chosen sites are left alone.
- Preview card, signs for camera and microphone, another user agent or permission for one tab, saved collections, the page `eweb://tabs` with memory per tab.
- Lists, tabs and groups can be read by screen readers and their menus opened with the keyboard.

### Files

New: `src/eWeb.Core/TabArrangement.cs`, `SplitLayouts.cs`, `Workspaces.cs`, `src/eWeb.Storage/WorkspaceStore.cs`, `TabRuleStore.cs`, `src/eWeb.Chromium/CaptureWatch.cs`, `src/eWeb.UI/Shell/TabSets.cs`, `TabDetails.cs`, `BrowserWindowViewModel.Strip.cs`, `BrowserWindowViewModel.Workspaces.cs`, `src/eWeb.UI/Controls/TabPreview.cs`, `StripItems.cs`, `ItemList.cs`, the pages `TabsPage` and `WorkspacesPage`, `tests/eWeb.Tests/TabTests.cs`.
Changed: database migration 5, sessions, window, tab strip, page host, menus, commands.

## Phase 8: themes, layout, dashboard, page tools, input

### Completed

- Theme studio with eleven themes, live preview, contrast warnings, own themes, import, export and scheduled switching.
- Layout editor with presets, drag and drop, own layouts, import and export.
- New tab dashboard with widgets, and a side panel with notes, tasks and web pages.
- Darkening and own CSS for websites, translation, QR codes, picture in picture.
- Shortcut editor, mouse gestures, middle click and wheel on tabs.
- Animations for popups, pages, workspaces, tabs and Shield, placeholders while lists load, and a shorter main menu.

### Files

New: `src/eWeb.Core/Notes.cs`, `Translation.cs`, `KeyLists.cs`, `src/eWeb.Network/TranslationClient.cs`, `src/eWeb.Chromium/PageWorld.cs`, `LookAgent.cs`, `src/eWeb.UI/Shell/Appearance.cs`, `KeyMap.cs`, `PageTools.cs`, `src/eWeb.UI/Controls/MouseGestures.cs`, `Skeleton.cs`, the pages `ThemesPage`, `LayoutPage`, `LooksPage` and `ShortcutsPage`, `WidgetTemplates`, the tests `DashboardTests`, `PageToolTests` and `InputTests`.
Changed: window, address bar, menus, new tab page, side panel, settings, commands. New package: QRCoder.

## Phase 9: network, performance, developer tools

### Completed

- Network page: presets, encrypted DNS, HTTPS first or only, proxies with exceptions, configuration scripts and passwords, a connection test, received data per server, Chromium's network log.
- eWeb's own requests take the same proxy as the pages of the profile.
- Task manager (Shift+Esc) with processor, graphics card and memory of each process, the last hour as charts, and buttons to let pages sleep, unload them or end their process.
- Memory saver and energy saver.
- Test bar (Ctrl+F12): sizes of phones and tablets, touch, slow networks and processors, no cache, blocked addresses. It ends when the bar closes.
- Page source (Ctrl+U), and remote debugging, which is off and asks before it is turned on.
- Restart command that brings the tabs back.

### Files

New: `src/eWeb.Core/Networking.cs`, `PageTest.cs`, `src/eWeb.Network/ProfileProxy.cs`, `ConnectionTester.cs`, `DnsMessage.cs`, `src/eWeb.Chromium/EnginePreferences.cs`, `TestAgent.cs`, `src/eWeb.UI/Shell/ResourceMonitor.cs`, `GraphicsUse.cs`, `TestBarViewModel.cs`, `src/eWeb.UI/Controls/HistoryChart.cs`, `DeviceFrame.cs`, `TestBar.xaml`, the pages `NetworkPage`, `PerformancePage` and `SourcePage`, the tests `ConnectionTests`, `PerformanceTests`, `ProcessTests` and `PageTestTests`.
Changed: `WebViewPage`, `WebViewEngine`, `NetworkAgent`, `Program`, `ProfileContextFactory`, `WindowManager`, settings, commands, menus.

## Phase 10: experiments, backup, import

### Completed

- Experiments page with 17 switches that exist in the installed Chromium. Each shows its risk, its state and that it needs a restart. High risks ask first.
- Safe mode: one run without experiments, add-ons and graphics card. Experiments that end eWeb within a minute are turned off at the next start.
- Backups of seven parts of a profile, with or without a password, by hand, every day or every week. Each file is read back after writing.
- Restoring chosen parts after a restart, with a copy of what was there before. Backups of older versions are upgraded.
- Import from Chrome, Edge, Brave, Vivaldi and Firefox. Repeating it adds nothing twice.
- Design for an end-to-end encrypted synchronization in [SYNC.md](SYNC.md). It is not built.

### Files

New: `src/eWeb.Backup`, `src/eWeb.Core/EngineFlags.cs`, `Backups.cs`, `src/eWeb.Storage/ProfileParts.cs`, the pages `ExperimentsPage`, `BackupPage` and `ImportPage`, `SYNC.md`, the tests `ExperimentTests`, `BackupTests`, `EngineFlagTests` and `ImportTests`.
Changed: `WebViewEngine`, `AddonService`, `ProfileDatabase`, `HistoryService`, `VaultFiles`, `Program`, `App`, `WindowManager`, settings, commands, menus.

## Phase 11: hardening

### Completed

- eWeb recovers when all of Chromium ends, and advises safe mode when the graphics process keeps ending.
- Notice when Windows has installed a newer Chromium. Help at the start when the engine is missing or fails.
- Diagnostic report without addresses, names and folders.
- Back and forward also cross between websites and built-in pages.
- Fixed: closed pages stayed in memory. Fixed: changing Shield while a page was opening could close eWeb.

### Skipped on request

Performance measurements, checks with several window sizes and display scales, and further tests of view models.

### Files

New: the tests `ReportTests` and `RecoveryTests`. Changed: `WebViewPage`, `WebViewEngine`, `ShieldAgent`, `DiagnosticsService`, `LogRedactor`, `TabViewModel`, `App`, the About page.

## Phase 12: installer, updates, release

### Completed

- Installer and remover for one user, with shortcuts, registration as a browser and a way back to the version before.
- Portable version.
- Updates with a signed description, two channels, and checks of size and SHA-256. They need an update source, which does not exist yet.
- Release script and [RELEASING.md](RELEASING.md).

### Files

New: `src/eWeb.Setup`, `src/eWeb.Updater/UpdateService.cs`, `src/eWeb.Core/Updates.cs`, `tools/New-Release.ps1`, `tools/New-UpdateKey.ps1`, `RELEASING.md`, the tests `UpdateTests`. Removed: the empty project `eWeb.Workspaces`.

## Brought forward on request

- Moving background of the new tab page that follows the mouse, drawn by the graphics card. It rests when nothing happens.
- Advanced settings: hardware acceleration, graphics backend, video decoding, background pages, processes, cache, script compiler, proxy, HTTP/3.
- Network sniffer (Ctrl+Shift+E) with HLS and DASH playlists, segments and media files, HAR, cURL and ffmpeg export.
- Add-ons: `eweb://extensions`, five built-in ones, installation from files, folders and a catalogue, toolbar buttons. See [ADDONS.md](ADDONS.md).
- Files for publishing the source: licence, README, contribution rules, build workflow.

New: `src/eWeb.Extensions`, `addons`, `src/eWeb.Chromium/NetworkAgent.cs`, `AddonHost.cs`, `AddonView.cs`, `src/eWeb.Core/NetworkLog.cs`, `HlsPlaylist.cs`, `NetworkExport.cs`, `Addons.cs`, `src/eWeb.UI/Controls/ParticleField.cs`, `tools`.
## Build and test results

| Check | Result |
| --- | --- |
| `dotnet build eWeb.sln -c Release -p:Platform=x64` | 0 errors, 0 warnings |
| `dotnet test --solution eWeb.sln -c Release -p:Platform=x64` | 820 of 820 passed (699 unit, 121 with real Chromium) |
| Shield on live sites | onet.pl: 22 requests blocked, theverge.com: 10. Both pages worked |
| Release app driven by script | Navigation, full screen from inside a page, find, palette, menus, settings, private window, restore after restart and after a killed process, second start, clean exit |

## Known limitations

- WebSocket connections and elements inside frames of other sites escape Shield. See [FILTERS.md](FILTERS.md).
- The first pages opened in a new profile load before the filter lists have arrived, which took about 3 seconds here.
- Client certificates are refused, not managed.
- Downloads cannot be slowed down and do not continue after eWeb closes, because WebView2 offers neither.
- Encrypted DNS and loading ahead are written into Chromium's own preference files before it starts, because WebView2 has no interface for them. A future engine could ignore them; tests would show it.
- Chromium's developer tools open in a window of their own. WebView2 cannot dock them.
- Proxies of the SOCKS kind cannot use a password. With a configuration script, eWeb's own requests take only the first proxy it names.
- Backups hold no cookies, website data or add-ons. Without a password, everything except the vault in them can be read.
- Importing was not tried with the live profiles on the development PC, only with files of a test profile and rebuilt ones.
- Safe mode was tested in the engine and as a command line switch, not after a real crash of the graphics driver.
- The energy saver was tested without a battery, because the development PC has none.
- Windows Hello has not been tried with a real sign-in. The floating video key was not tried with a real film.
- Of the advanced engine settings, tests check what Chromium is started with, not how fast it becomes.
- The GitHub workflow has never run, because the source is not published yet.
- Dragging tabs with the mouse was implemented but not checked by a person or a test. Moving a tab through the menu command is tested.
- The sign for a camera in use was not tried with a real camera.
- Mica and Acrylic were not seen, because transparency effects are off on the development PC. Interface texts are English only, without localization files.
- Not tested: Windows 10, high-DPI displays, touch, screen readers, a PC without the WebView2 Runtime.
- A page that does not answer within five seconds of being closed stays in memory until eWeb closes. WebView2 keeps it.
- Updates were tested with a simulated server and the installer by hand: installing, installing over it and removing. Replacing a running version through `/update` was not tried, nor was "Go back".
- The installer is not signed with a certificate, so Windows SmartScreen warns about it.
- eWeb does not open HTML files from the PC, so it is not offered for them.

## Remaining

- Localization. All texts are English and still in the code.
- Performance measurements.
- Publishing the source, an update source and a code-signing certificate, which need decisions and accounts of the owner.