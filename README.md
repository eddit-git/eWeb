<p align="center">
  <img src="docs/social-preview.png" width="100%" alt="eWeb Browser Banner">
</p>

<h1 align="center">eWeb Browser</h1>

<p align="center">
  <strong>Your Web. Your Rules. Zero Bloat.</strong><br>
  A fast, privacy-first, open-source Chromium browser for Windows built on .NET 10 &amp; WPF.<br>
  Engineered with built-in ad &amp; tracker Shields, YouTube Ad-Skipper &amp; Enhancer, 400% Audio Mixer &amp; EQ, Low-Memory Architecture, AES-256-GCM Vault, and a Live HLS/DASH Stream Sniffer.
</p>

<p align="center">
  <a href="https://github.com/eddit-git/eWeb/actions/workflows/build.yml"><img src="https://github.com/eddit-git/eWeb/actions/workflows/build.yml/badge.svg" alt="Build Status"></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D4?style=flat-square" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/Runtime-.NET%2010%20WPF-512BD4?style=flat-square" alt=".NET 10 WPF">
  <img src="https://img.shields.io/badge/Engine-Chromium%20WebView2-1A73E8?style=flat-square" alt="Chromium WebView2">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-22C55E?style=flat-square" alt="MIT License"></a>
</p>

---

## Why eWeb Destroys Standard Chrome

Google Chrome and Microsoft Edge ship with heavy background updaters, forced telemetry, aggressive RAM consumption, and zero native ad/tracker protection unless you stack 6 different extensions that slow everything down.

**eWeb** pairs Chromium's full multi-process sandbox and automatic security updates (via WebView2) with a clean, ultra-responsive native **.NET 10 / WPF** shell that puts 100% of the control back in your hands.

| Feature / Capability | **eWeb** | Google Chrome | Microsoft Edge | Brave | Firefox |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Built-in Ad, Popup & Tracker Shield (18 Filter Lists)** | **Yes** | No | No | Yes | Trackers only |
| **Native YouTube Ad-Skipper + SponsorBlock + Enhancer** | **Yes** | No | No | Partial | No |
| **Built-in Audio Mixer (400% Boost, Bass/Treble EQ, Compressor)** | **Yes** | No | No | No | No |
| **Live Network & Stream Sniffer (MP4 / HLS / DASH + ffmpeg)** | **Yes** | No | No | No | No |
| **Low-Memory Architecture (V8 Size Opt + 3-Min Auto-Sleep)** | **Yes** | No | Partial | No | No |
| **Up to 4-Pane Split View + Workspaces + 4-Side Tab Strip** | **Yes** | No | 2-Pane only | No | No |
| **Native AES-256-GCM Encrypted Vault (DPAPI / Argon2id / Hello)** | **Yes** | Yes | Yes | Yes | Yes |
| **Zero Telemetry / Zero Forced Cloud Account** | **Yes** | No | No | Yes | Partial |
| **Chrome Web Store Manifest V3 Extensions** | **Yes** | Yes | Yes | Yes | No |

---

## Screenshots

### New Tab & Midnight Glass Shell
![eWeb New Tab Page](docs/new-tab.png)

### Live Theme Studio (11 Built-In Themes + Custom Live Editor)
![eWeb Themes](docs/themes.png)

---

## Core Modules & Power Features

### 1. eWeb Shield (Privacy & Ad Protection)
- **18 Built-in EasyList-Compatible Filter Subscriptions** + custom user rules and per-site exceptions.
- **5 Protection Presets:** Disabled, Standard, Balanced, Strict, and Custom.
- **Anti-Tracking Engine:** Automatic tracking parameter stripping (`utm_*`, `fbclid`, `gclid`, etc.), referrer limiting, GPC opt-out header, HTTPS-Only / HTTPS-First mode, and look-alike phishing domain warnings.
- **Popup Guard:** Native popup blocker enabled by default with granular per-site allowlists.
- **Fingerprint Defenses:** Experimental Canvas, WebGL/GPU, hardware concurrency, and WebRTC leak protection.

### 2. Dedicated YouTube Enhancer & SponsorBlock (`YouTubeAgent`)
- **Zero-Detection Ad Skipping:** Blacks out and finishes in-player ads on frame 0 while leaving native JS prototypes (`fetch`, `XHR`, `JSON.parse`) 100% untouched so YouTube throttling and BotGuard never trigger.
- **Built-in SponsorBlock Client:** Automatically skips sponsored segments, intros, outros, and self-promotions.
- **Clean YouTube UI Controls:** Toggle off Shorts, feed bloat, end cards, comments, enable Audio-Only mode, or customize the player progress bar color.

### 3. Built-in Audio Mixer & Enhancer (`AudioAgent`)
- **Volume Boost up to 400%:** Clean Web Audio API gain stage for quiet videos, streams, and calls.
- **Hardware-Style EQ:** Dedicated Bass (`lowshelf`, -12 dB to +18 dB) and Treble (`highshelf`, -12 dB to +12 dB) sliders.
- **Dynamic Range Compressor & Mono Mode:** Level out loud explosions vs quiet dialogue on any tab.
- **Zero Overhead When Idle:** Completely dormant at default settings (`100% / 0 dB / Off`) until you touch a slider.

### 4. Low-Memory Engine Architecture
- Disables heavy `BackForwardCache`, background prerendering, and unused Chromium subsystems out of the box.
- Tunes V8 (`--optimize-for-size`), automatically suspends idle tabs after 3 minutes, and trims process working sets.
- Built-in **Task Manager (`Shift+Esc`)** with live per-process CPU, GPU, and RAM telemetry.

### 5. Live Network & Media Stream Sniffer
- Captures live HTTP/HTTPS page requests directly inside the browser.
- Automatically detects **MP4**, **HLS (`.m3u8`)**, and **DASH (`.mpd`)** media streams.
- One-click export to **HAR**, **cURL**, or ready-to-run **`ffmpeg`** download commands.

### 6. Encrypted Vault & Multi-Profile Isolation
- Local **AES-256-GCM** encrypted storage for passwords, addresses, and cards secured with Windows DPAPI, Argon2id master password, or **Windows Hello**.
- Separate **Personal, Private, Guest, and Disposable** profiles, encrypted modular backups with integrity checks, and one-click import from **Chrome, Edge, Brave, Vivaldi, and Firefox**.

### 7. Power-User Productivity & Customization
- **Up to 4-Pane Split View**, tab groups, workspaces, and movable tab strip (Top, Bottom, Left, or Right).
- **11 Built-in Themes** (Midnight Glass, Deep Ocean, AMOLED Black, Cyber Violet, Crimson Noir, Nord, Dracula, and more) + Live Theme Studio, Layout Editor, per-site Dark Mode, and Custom CSS injection.
- **Manifest V3 Add-ons:** Install extensions directly from a Chrome Web Store URL/ID, `.crx`/`.zip`, or unpacked folder. Includes 5 bundled sample add-ons (`dark-pages`, `floating-video`, `free-copy`, `json-viewer`, `video-speed`).

---

## Build from Source

Requires Windows 10/11 (x64), Git, and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/eddit-git/eWeb.git
cd eWeb
dotnet build eWeb.sln -c Release -p:Platform=x64
dotnet test tests\eWeb.Tests\eWeb.Tests.csproj -c Release -p:Platform=x64
```

To package the installer and portable build:

```powershell
tools\New-Release.ps1 -Version 0.9.1
```

---

## Documentation

- [Feature Matrix](FEATURE_MATRIX.md)
- [Architecture Overview](ARCHITECTURE.md)
- [Security Model](SECURITY.md)
- [Filter Syntax](FILTERS.md)
- [Add-ons Guide](ADDONS.md)
- [Project Status](PROJECT_STATUS.md)

---

## Author & License

Developed and maintained by **[eddit-git](https://github.com/eddit-git)**.

Released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
