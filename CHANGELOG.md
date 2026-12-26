# Changelog

## 0.9.1 - 2026-12-13

### Added

- Popup blocker: tabs and windows you did not ask for stay closed, also when a click on the page opens them. A notice offers to open one anyway or to allow the site. The Shield menu counts them and has the same switch.

## 0.9.0 - 2026-12-12

### Added

- Installer, portable version, and signed updates for builds that have an update source.
- Help after crashes: advice when the graphics process fails, safe mode when eWeb cannot start, and a diagnostic report without personal data.
- Notice when a newer Chromium is ready.
- Back and forward between websites and built-in pages.
- Backups: by hand or automatic, encrypted if wanted, with a choice of what to restore.
- Import from Chrome, Edge, Brave, Vivaldi and Firefox.
- Experiments page with 17 features of Chromium, and a safe mode.
- Network page with presets, encrypted DNS, HTTPS first, proxies with passwords and scripts, and a connection test.
- Task manager with charts, memory saver and energy saver.
- Test bar for other devices, slow networks and slow processors, and a page for the source of websites.
- Optional remote debugging on this PC, off by default.
- Theme studio with eleven themes, own themes, import and export, and switching by time or with Windows.
- Layout editor with six presets: move the tabs and toolbar, choose and order buttons, save own layouts.
- New tab dashboard with widgets that can be moved, resized and removed.
- Side panel with notes, tasks and web pages.
- Darken websites, own CSS per site, translation, sharing with a QR code, picture in picture.
- Own keyboard shortcuts, mouse gestures, and choices for the middle button and the wheel on tabs.
- Workspaces, tab groups, stacks, nested tabs, grouping rules and saved collections.
- Tabs at the bottom, left or right, split view with up to four panels, tab previews.
- Unused tabs sleep or unload, and `eweb://tabs` shows the memory of each one.
- History page with search, days, sites and saved sessions, and a page for clearing browsing data.
- Bookmarks with folders, tags, favorites, a bar, duplicates, broken links, import and export.
- Download manager with pause, resume, a queue, warnings and checksums.
- Reading list that keeps the text of pages, reader mode, and a side panel.
- Add-ons in Chromium's format, with a catalogue, toolbar buttons and five included ones.
- Network sniffer for requests and streams, with HAR, cURL and ffmpeg export.
- Vault for passwords, addresses and cards, with filling, Windows Hello and encrypted backups.
- Pages for cookies, website storage and permissions.
- Settings for hardware acceleration, graphics, memory, cache, proxy and HTTP/3.
- New tab page with a background that follows the mouse.
- eWeb Shield: blocks ads, trackers and malicious sites with downloaded filter lists and your own rules, hides leftovers, and removes tracking parameters from addresses.
- Shield menu in the toolbar, `eweb://privacy` dashboard and `eweb://shield` page for lists, rules and sites.
- Experimental fingerprinting options, and a switch for SmartScreen.
- New window with tabs, command palette, find in page, menus and dialogs.
- Address bar suggestions from history, open tabs and, if turned on, the search engine. Calculations and `@` commands.
- Profiles, guest windows, disposable sessions and private windows.
- Settings page, history recording and session restore, including after a crash.
- Six search engines and custom ones.

### Fixed

- Closing a window while its page was still starting could leave Chromium running for a while and keep profile files locked.

## 0.1.0 - 2026-12-12

First working build (phase 1).

- Opens web pages in a sandboxed Chromium engine, with an address bar that also searches.
- Back, forward, reload and stop.
- Clear messages when a site is unavailable, has an untrusted certificate or stops working.
- Blocks popups, downloads, permission requests and attempts to open other programs until they can be managed.
- Uses Microsoft Edge WebView2 instead of CefSharp, which cannot run Chromium's sandbox.