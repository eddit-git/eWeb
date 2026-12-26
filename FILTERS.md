# Filter syntax

eWeb Shield reads lists written for Adblock Plus, EasyList, AdGuard and uBlock Origin, and hosts files. A rule with any part that eWeb does not understand is skipped as a whole, because half of a rule could block too much. `eweb://shield` shows how many rules of each list were skipped.

## Request rules

| Syntax | Meaning |
| --- | --- |
| `\|\|ads.example^` | The host and everything below it |
| `\|https://…`, `…/ad.js\|` | Start and end of the address |
| `*`, `^` | Any text, and a separator or the end |
| `/banner[0-9]+/` | Regular expression |
| `ads.example`, `0.0.0.0 ads.example` | The host, as in a hosts file |
| `@@…` | Exception |

Options after `$`, separated by commas:

| Options | Notes |
| --- | --- |
| `script`, `image`, `stylesheet`, `xmlhttprequest`, `subdocument`, `media`, `font`, `ping`, `object`, `other`, `popup`, `document`, `all` | With their usual short forms, and `~` to exclude |
| `websocket` | Read, but has no effect. See below |
| `third-party`, `first-party`, `3p`, `1p` | |
| `domain=`, `from=` | With `~`, and `name.*` for every ending |
| `denyallow=` | |
| `match-case`, `important`, `badfilter` | |
| `elemhide`, `generichide`, `specifichide`, `document` | In exceptions: what to leave alone on a page |
| `redirect=`, `rewrite=` | The request is blocked. No replacement is offered |

A rule without a kind covers everything except popups and whole pages. Lists of malicious sites cover those too.

Skipped: `csp`, `permissions`, `removeparam`, `replace`, `header`, `redirect-rule`, `app`, `cname` and every option not listed above.

## Hiding rules

| Syntax | Meaning |
| --- | --- |
| `example.com##.banner` | Hides elements that match the CSS selector |
| `##.banner` | The same on every site |
| `example.com#@#.banner` | Exception |
| `:has()`, `:not()`, `:is()` | Handled by Chromium itself |
| `:has-text()`, `:-abp-contains()`, `:contains()` | Text or `/expression/` |
| `:min-text-length()`, `:matches-css()`, `:upward()`, `:nth-ancestor()` | |

Rules with the operators of the last two rows must name a site.

Skipped: scriptlets (`##+js`, `#%#`), style injection (`#$#`, `:style()`), page source filters (`##^`), `:xpath()`, `:remove()`, `:matches-path()`, `:matches-attr()`, `:-abp-properties()`, and text operators inside `:has()` or `:not()`.

## Limits of the engine

- WebView2 does not show WebSocket connections to the application, so they cannot be blocked. Checked with WebView2 Runtime 158.
- Elements are hidden in the page and in frames of the same site. Frames of other sites run in processes that the hiding script cannot reach, though requests made by those frames are blocked.

## Lists

eWeb ships no list. It downloads the enabled ones from their authors over HTTPS when a profile starts for the first time, then at the interval the list asks for, at least 6 hours and at most 14 days apart. The licence of each is shown next to it. On by default: EasyList, EasyPrivacy, Peter Lowe's list, URLhaus, and the regional list for the language of Windows. The [Public Suffix List](https://publicsuffix.org/) (MPL 2.0) is downloaded the same way to tell which addresses belong to one site.
