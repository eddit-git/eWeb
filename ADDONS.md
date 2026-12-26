# Add-ons

eWeb runs extensions in Chromium's format, **Manifest V3**, in Chromium's own extension system. They have the same isolation and rights as in other Chromium browsers.

## Included

| Add-on | What it does | Keys |
| --- | --- | --- |
| Dark Pages | Darkens bright websites | Alt+Shift+D for the current site |
| Video Speed | Plays videos faster or slower | Alt+. Alt+, Alt+0 |
| Floating Video | Puts a video into a small window on top | Alt+P |
| JSON Viewer | Shows JSON as a tree | |
| Free Copy | Allows selecting, copying and right-clicking | Alt+Shift+C for the current site |

None is installed until you add it. Their source is in [addons](addons).

## Other add-ons

`eweb://extensions` installs a ZIP or CRX file. eWeb shows what the add-on may do before Chromium sees it. With developer mode in Settings, a folder can be loaded and reloaded.

## What does not work

Checked with WebView2 Runtime 158:

- Manifest V2 add-ons and Chrome themes are refused.
- Installing directly from the Chrome Web Store is not possible, and eWeb does not claim to be compatible with everything in it.
- eWeb draws the toolbar button itself. It opens the popup, but badges, changed icons and `action.onClicked` are not available.
- A popup that asks for the active tab gets itself, not the page. Add-ons that act on the current page from their popup therefore fail. Content scripts and service workers are not affected.
- Side panels, DevTools panels and new tab replacements are not shown.
- Add-ons do not run in private windows.
- Only add-ons from eWeb and from a catalogue have updates.

## Catalogues

A catalogue is a JSON file on an https address, entered in Settings, Add-ons:

```json
{
  "addons": [
    {
      "id": "my-addon",
      "name": "My add-on",
      "description": "What it does",
      "author": "You",
      "version": "1.0.0",
      "download": "my-addon-1.0.0.zip",
      "sha256": "64 hexadecimal digits"
    }
  ]
}
```

`download` can be relative to the catalogue. eWeb refuses a file whose hash differs. The hash proves that the file is the one the catalogue means. It does not prove that the add-on is harmless.

`tools\New-AddonCatalog.ps1` packs every folder in `addons` and writes such a file.
