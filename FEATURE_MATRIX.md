# Feature matrix

- **Tested:** implemented and covered by automated tests.
- **Implemented:** works, checked by hand or not yet covered by a test.
- **Partial:** some of the specified behaviour works.
- **Engine-dependent:** planned, but limited by what WebView2 exposes. Must be checked in its phase.
- **Planned:** not started.
- **Unsupported:** cannot be delivered as specified.

| Feature | Status | Notes |
| --- | --- | --- |
| Chromium startup and shutdown | Tested | |
| Page sandbox | Tested | Measured at run time |
| Navigation, back and forward | Tested | |
| Reload and stop | Implemented | |
| Address and search detection | Tested | Six engines and custom ones |
| Address bar suggestions, calculator, `@` commands | Tested |  |
| Look-alike address warning | Tested | |
| Certificate rejection | Tested | |
| Certificate details | Implemented | In the site panel of the address bar |
| Load error panel | Tested | |
| Page crash recovery | Tested | |
| Structured logs with rotation | Implemented | |
| Midnight Glass styling | Implemented | Mica and Acrylic could not be looked at, because transparency effects are off on the development PC |
| Custom window chrome | Implemented | |
| Tabs: pin, mute, duplicate, reopen, bulk close, unload | Tested | |
| Tabs: detach and move between windows | Tested | Dragging with the mouse itself is not covered by a test |
| Tab previews, memory and process of a tab | Tested | Memory is an estimate, because pages can share a process |
| Tab groups, stacks, nesting, selection, grouping rules | Tested | Dragging with the mouse itself is not covered by a test |
| Tabs at the top, bottom, left or right | Tested | |
| Split view with two to four panels | Tested | |
| Sleeping and unloading of unused tabs | Tested | |
| Camera and microphone signs | Implemented | Read from Windows' own record for the engine, not from the page. Not tried with a real camera |
| User agent and permissions for one tab | Tested | Sites can still recognise the engine in other ways |
| Workspaces | Tested | They sort tabs. Only profiles keep cookies apart |
| Saved tab collections | Tested | |
| Command palette, find in page, shortcuts | Tested | Shortcuts can be changed |
| Animation levels | Tested | |
| Private windows | Tested | |
| Profiles, guest and disposable sessions | Tested | |
| Settings with search, levels and reset | Tested | Categories appear with their features |
| Profile database, migrations, damage recovery | Tested | |
| Session restore and crash recovery | Tested |  |
| Localization | Planned | All texts are English |
| Website permissions | Tested | Per site, for once, a time or good |
| Popup blocker | Tested | On by default, with exceptions per site. Not for tabs that a page fills without an address, or clicks that lead the current tab elsewhere |
| USB, Bluetooth and serial devices | Unsupported | WebView2 gives no way to ask the user |
| Request blocking, exceptions, own rules | Tested | Syntax in [FILTERS.md](FILTERS.md) |
| WebSocket blocking | Unsupported | WebView2 does not report these connections |
| Element hiding and text operators | Partial | Tested. Not inside frames of other sites |
| Filter list subscriptions and updates | Tested | 18 lists offered, others by address |
| Scriptlets and style injection from lists | Unsupported | Lists must not run code in pages |
| Protection levels and site exceptions | Tested | Disabled, Standard, Balanced, Strict, Custom |
| Tracking parameter removal, referrer limits, opt-out signal (GPC) | Tested | The signal is a header only. There is no `navigator.globalPrivacyControl` |
| Third-party cookie and storage limits | Engine-dependent | Uses WebView2's tracking prevention, for a whole profile rather than per site |
| Privacy dashboard | Tested | Saved data is an estimate and labelled as one |
| Canvas, graphics card, hardware and WebRTC protection | Partial | Tested, experimental, off by default. Workers not covered |
| Audio, font, screen and time zone protection | Unsupported | No reliable way through WebView2 |
| Password vault, addresses, cards, autofill | Tested | |
| Windows Hello | Implemented | Not tried with a real sign-in |
| Cookie and storage manager | Tested | |
| Blocking every cookie | Unsupported | WebView2 has no switch for it. Third-party cookies can be blocked after a restart |
| Moving background of the new tab page | Implemented | |
| History: recording, expiry, search, days, sites, deletion | Tested | |
| Named and automatic sessions, export and import | Tested | Files are not encrypted |
| Bookmarks: folders, tags, favorites, search, duplicates, broken links, pictures | Tested | Dragging with the mouse itself is not covered by a test |
| Bookmark import and export | Tested | HTML files as other browsers write them |
| Downloads: pause, resume, queue, retry, sorting, checksum | Tested | |
| Download speed limit | Unsupported | WebView2 offers no way to slow one download |
| Downloads that continue after eWeb closes | Unsupported | WebView2 forgets them. They can be started again |
| Reading list with saved text, reader mode | Tested | Text only, no pictures |
| Side panel | Tested | Bookmarks, history, downloads, reading list |
| Theme studio, own themes, import, export, switching by time or with Windows | Tested | |
| Layout editor, presets, own layouts | Tested | Dragging with the mouse itself is not covered by a test |
| New tab dashboard with widgets | Tested | Weather asks Open-Meteo, only if added |
| Darken websites, own CSS per site | Tested | Main page only, not frames of other sites |
| Translation | Partial | Through Google's website or an own LibreTranslate server. The LibreTranslate part is tested against a stand-in |
| Sharing with a QR code | Tested | |
| Picture in picture | Tested | Not for videos inside frames |
| Mouse gestures and rocker | Tested | With gestures on, websites do not receive drags with the right button |
| Performance, network and proxy settings | Tested | Engine settings apply after a restart. SOCKS proxies cannot use a password |
| Encrypted DNS, loading ahead | Tested | Written into Chromium's preferences, because WebView2 has no interface for them |
| HTTPS first, HTTPS only | Tested | Done by eWeb for pages, not for files inside them. Devices in the local network are left alone |
| Connection test, received data per server | Tested | Made by eWeb, so a page can take another way, such as HTTP/3 |
| Task manager, resource history | Tested | Measured by Windows for each process. The share of one tab is not known when pages share a process |
| Memory saver, energy saver | Tested | Not tried on a real battery |
| Simulated devices, slow network and processor, blocked addresses | Tested | Slower scripts are an approximation by Chromium |
| Page source | Tested | As long as Chromium keeps it |
| Remote debugging | Tested | Off by default, only on this PC |
| Docked developer tools | Unsupported | WebView2 only offers them in a window of their own |
| Network sniffer, HAR, cURL and ffmpeg export | Tested | Contents only as long as Chromium keeps them. No protected (DRM) video |
| Developer tools | Implemented | Chromium's own window |
| Add-ons, Manifest V3 | Tested | Limits in [ADDONS.md](ADDONS.md). No Chrome Web Store compatibility is promised |
| Add-ons, Manifest V2 | Unsupported | Removed from Chromium |
| Add-on catalogue | Tested | No public catalogue exists yet |
| Experiments page with 17 engine features, risk, state and restart | Tested | Four were seen to change what pages can do, and one to add features. The others were checked to exist in Chromium 158 |
| Safe mode, and turning experiments off after a failed start | Tested | `--safe-mode`, or the button on the experiments page |
| Backups by hand and automatic, encrypted, by parts, with integrity check | Tested | Without cookies, site data and add-ons |
| Restoring chosen parts, also from older versions | Tested | Replaces at the next start. The vault is merged |
| Import of bookmarks, history, search engines and settings from Chrome, Edge, Brave, Vivaldi and Firefox | Tested | With files of a real Chromium and rebuilt ones. No search engines from Firefox |
| Import of passwords | Tested | From the CSV file that the other browser exports |
| Synchronization | Planned | Design only, see [SYNC.md](SYNC.md) |
| Installer, portable version | Implemented | Installed, replaced and removed by hand. Not signed with a certificate |
| Signed updates | Partially supported | Tested with a simulated server. Needs an update source, see [RELEASING.md](RELEASING.md) |
| Default browser | Implemented | Registered by the installer for http and https. The user chooses it in Windows. HTML files are unsupported |
| Diagnostic report | Tested | |
| Recovery after crashes of Chromium | Tested | |
| CefSharp engine | Unsupported | Cannot run Chromium's sandbox. Replaced by WebView2 |
