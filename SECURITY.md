# Security

This describes what the current build does. Anything not listed is not implemented.

## Reporting a problem

Please report security problems privately, with the "Report a vulnerability" button under Security in the GitHub repository, rather than in a public issue.

## Verified by automated tests

| Protection | Behaviour |
| --- | --- |
| Chromium sandbox | Page processes run below normal user integrity. Measured on live processes, and also shown on `eweb://about`. |
| Unsafe switches | No engine process runs with `--no-sandbox`, `--disable-web-security`, `--ignore-certificate-errors`, `--remote-debugging-port` or disabled site isolation. The debugging port exists only if the user turned it on. |
| Remote debugging | Off by default, asks before it is turned on, and listens on this PC only. A notice appears at every start while it is on. Backups cannot turn it on. |
| Experiments | A fixed list. Other switches cannot be entered, and none on the list weakens the protection of pages. Safe mode, or a start that ended within a minute, turns them all off. |
| HTTPS first or only | The encrypted address is tried before anything is sent without encryption. With HTTPS only, eWeb asks first. |
| Proxy accounts | Kept in memory until eWeb closes. Only the proxy or the page itself can ask for a name and password, not files from other servers inside a page. |
| eWeb's own requests | Take the proxy of the profile. If a configuration script fails they are not sent directly instead. |
| Backups | With a password the whole file is encrypted with AES-256-GCM and a key from Argon2id. Without one, the vault in it stays encrypted for the Windows account. Files are checked before use, and refused if they bring triggers, views or a damaged database. A copy of the current state is made before restoring. |
| Import from browsers | Reads copies of open files only. Encrypted passwords and cookies of other browsers are not touched. |
| Certificates | Pages with an untrusted certificate are cancelled before any request is sent. There is no bypass. |
| Addresses | Only `http`, `https` and `about:blank` open as pages. `file:`, `javascript:`, `data:`, `edge:` and others are blocked. |
| Popups | Blocked unless the user clicked. After a click, only the clicked link, the same site, and known sign-in, sharing and payment partners may open a tab. A tab that then turns to another site within 10 seconds is closed. The user can allow a site. Not covered: tabs that a page fills itself without an address, and a click that leads the current tab elsewhere. |
| Permissions | eWeb asks, and remembers decisions per site. Nothing is granted without an answer. USB, Bluetooth and serial devices are never available. |
| Vault | Records are encrypted with AES-256-GCM. The key is protected by Windows (DPAPI) or by a master password (Argon2id). Card security codes are never stored. |
| Filling | Only on the exact site an account was saved for, compared again in the engine, and not in frames of other sites. Forms are not sent unless the user chose that. |
| Add-ons | Nothing is installed without showing what it may do. Archives cannot write outside their folder and are limited in size. Files from a catalogue must match its SHA-256. They do not run in private windows. |
| Add-on pages | Websites cannot open them unless the add-on allows it. The popup window cannot be led to a website. |
| Sniffer | Runs inside eWeb without a debugging port. Cookies and authorization headers are never recorded. |
| Other programs | eWeb asks every time before a page opens another program. |
| Downloads | Files that can run code wait for a confirmation, with a reason if their name or type is misleading. Nothing is opened by itself or overwrites another file. |
| Bookmark and session files | Read as untrusted input. Addresses that could run script are left out, and sizes and depth are limited. |
| Reader mode | Shows checked plain text. Nothing from the page runs or loads. |
| Private downloads | Never stored, and forgotten when the last private window closes. |
| Application access | Host objects and web messages are off, so pages have no route into .NET. |
| Built-in pages | `eweb://` pages are native controls, not web content. Websites cannot navigate to them. |
| Private windows | Use an in-memory Chromium profile. Nothing is written to history, sessions or the profile's cookies. |
| Profiles | Separate data folders and Chromium processes. Tabs cannot move between profiles, or between private and normal windows. |
| Guest sessions | The whole folder is deleted on close, and at the next start if eWeb was killed. |
| Look-alike addresses | Hosts that mix alphabets or imitate Latin letters are shown in Punycode with a warning. |
| Search suggestions | Off by default. Never sent from private windows, for addresses or for `@` commands. |
| Ads and trackers | Blocked requests never reach the server, also from frames of other sites and workers. Rules are described in [FILTERS.md](FILTERS.md). |
| Malicious sites | Sites on the URLhaus list do not open, in addition to SmartScreen. |
| Shield script | Hides elements from an isolated world. The page can neither see nor call it, and the names it reports are treated as untrusted input. |
| Filter lists | Can only block requests and hide elements. Rules that insert scripts or styles are refused. Downloaded over HTTPS only, at most 30 MB each. |
| Shield statistics | Counted from real events in the profile database, kept for a chosen number of days. Private windows are never recorded. |
| Page tools | Darkening, own CSS and translation run in an isolated world the page cannot see or call. Own CSS is added only after the user confirms it for that site, and only to the main page. |
| Themes and layouts from files | Read as untrusted input, limited in size, and can only hold colors, numbers, names and known buttons. |
| Password and form data | The engine's own password saving and autofill are off. |

## Implemented but not covered by a test

- Translation sends the text or address of a page to the chosen service, and only after a confirmation that names it. The weather widget contacts Open-Meteo, and says so before it is added.
- Mouse gestures watch mouse buttons and movement through a Windows hook that exists only while an eWeb window is in front and gestures are on. Nothing is recorded.
- Workspaces sort tabs, they do not isolate them. Only profiles and private windows keep cookies apart. Permissions and a user agent chosen for one tab end with that tab.
- Requests for a client certificate are answered without sending one.
- Downloaded files get the mark that tells Windows they came from the internet, unless Windows is set not to keep it. That setting is active on the development PC, so the mark itself was not seen in a test.
- Checking bookmarks for broken links asks each site directly, without cookies, and only after a confirmation.
- Engine crash dumps stay on the PC instead of going to Microsoft.
- A second start of eWeb hands its address over through a named pipe that only the same Windows user can open. The address then passes the same checks as typed text.
- Log entries about pages keep only the address scheme, never the site name. Without a master password, programs that run in your Windows account can ask Windows to open the vault. The redaction function is unit tested, and a manual run confirmed no site names in the log.

## Microsoft services

- **SmartScreen is on.** It protects against known malicious sites by checking addresses with Microsoft. It can be turned off in Settings, Security.
- The WebView2 Runtime is proprietary, updates itself, and follows the Windows diagnostic data setting.

## Fingerprinting

These options are experimental, off by default, and do not make a browser anonymous. A changed value can itself make a browser stand out.

| Option | What it does |
| --- | --- |
| Canvas noise | Changes a few pixels of what pages read back, the same way until eWeb restarts |
| Graphics card | Reports a generic name |
| Hardware | Reports 4 processor cores and 8 GB of memory |
| WebRTC | Limits which network addresses a page can learn. Needs a restart |

Workers are not covered by the canvas and memory options. Fonts, audio, screen size and time zone are not protected.

## Not available yet

A code-signed build, and an update source. Updates themselves are only accepted with the signature of the maker of the build, over HTTPS, with the announced hash, and never to an older version. History, sessions and settings are stored unencrypted in the profile folder, as are Chromium's cookies and cache. Anyone using the same Windows account can read them.

eWeb is not ready to be anyone's everyday browser.
