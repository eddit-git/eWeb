<p align="center">
  <img src="docs/banner.png" width="100%" alt="eWeb Browser - Lightweight Privacy-First Windows Chromium Browser">
</p>

<h1 align="center">eWeb Browser</h1>

<p align="center">
  <strong>Lightweight, Privacy-First Windows Chromium Browser Built on .NET 10 and WPF.</strong><br>
  Engineered for low RAM consumption, zero telemetry, native ad and tracker shielding, zero-detection YouTube enhancement, live HTTP/HLS/DASH stream sniffing, 400% Web Audio EQ, and a local AES-256-GCM credential vault.
</p>

<p align="center">
  <a href="https://github.com/eddit-git/eWeb/actions/workflows/build.yml"><img src="https://github.com/eddit-git/eWeb/actions/workflows/build.yml/badge.svg" alt="Build Status"></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(x64)-0078D4?style=flat-square" alt="Windows 10 and 11 x64">
  <img src="https://img.shields.io/badge/Runtime-.NET%2010%20WPF-6366F1?style=flat-square" alt=".NET 10 WPF">
  <img src="https://img.shields.io/badge/Engine-Chromium%20WebView2-0EA5E9?style=flat-square" alt="Chromium WebView2">
  <img src="https://img.shields.io/badge/Tests-700%20Passing-10B981?style=flat-square" alt="700 Passing Unit Tests">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-22C55E?style=flat-square" alt="MIT License"></a>
</p>

<p align="center">
  <a href="#why-eweb">Why eWeb</a> &bull;
  <a href="#feature-overview">Feature Overview</a> &bull;
  <a href="#technical-architecture">Architecture</a> &bull;
  <a href="#screenshots">Screenshots</a> &bull;
  <a href="#keyboard-shortcuts">Shortcuts</a> &bull;
  <a href="#build-from-source">Build from Source</a>
</p>

---

## Why eWeb

Mainstream Chromium browsers bundle background updaters, cloud telemetry, bloated feature flags, and high baseline memory usage while still requiring half a dozen third-party extensions for ad blocking, YouTube control, audio boosting, and media inspection.

**eWeb** combines the security-hardened multi-process **Chromium WebView2** rendering engine with a native **.NET 10 / WPF** shell. All privacy filters, media tools, audio DSP, and encrypted storage run natively with zero background telemetry and full user control.

| Capability | **eWeb** | Google Chrome | Microsoft Edge | Brave | Firefox |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Built-in Ad, Popup and Tracker Shield (18 Filter Lists)** | **Yes** | No | No | Yes | Trackers only |
| **Zero-Tamper YouTube AdSkipper + SponsorBlock + Audio-Only** | **Yes** | No | No | Partial | No |
| **Built-in Audio Mixer (0-400% Boost, Bass/Treble EQ, Compressor)** | **Yes** | No | No | No | No |
| **Live Network and Stream Sniffer (HTTP, MP4, HLS, DASH, ffmpeg)** | **Yes** | No | No | No | No |
| **Web Dev and Security Audit Toolkit (DOM, Storage, Live CSS/JS)** | **Yes** | DevTools only | DevTools only | DevTools only | DevTools only |
| **Low-Memory Engine + Status Bar RAM Monitor + 1-Click Sleep** | **Yes** | No | Partial | No | No |
| **Smart Video Picture-in-Picture Overlay + Ctrl+I Shortcut** | **Yes** | Extension | Partial | No | Yes |
| **Up to 4-Pane Split View + Workspaces + 4-Side Tab Strip** | **Yes** | No | 2-Pane only | No | No |
| **Local AES-256-GCM Vault (DPAPI, Argon2id, Windows Hello)** | **Yes** | Yes | Yes | Yes | Yes |
| **1-Click Chrome Web Store Manifest V3 Extensions** | **Yes** | Yes | Yes | Yes | No |
| **Zero Telemetry / Zero Forced Cloud Account** | **Yes** | No | No | Yes | Partial |

---

## Feature Overview

<p align="center">
  <img src="docs/features-overview.png" width="100%" alt="eWeb Core Features: YouTube Shield, Network Sniffer, Audio Mixer, Low-Memory Engine">
</p>

### 1. eWeb Shield (Network and Cosmetic Privacy Engine)
- **18 Built-in EasyList-Compatible Filter Subscriptions** with custom user rules, element hiding, and per-site exceptions.
- **5 Protection Presets:** Disabled, Standard, Balanced, Strict, and Custom.
- **Tracker and URL Sanitization:** Strips tracking query parameters (`utm_*`, `fbclid`, `gclid`, etc.), limits cross-site referrers, sends the Global Privacy Control (`Sec-GPC: 1`) header, enforces HTTPS-First / HTTPS-Only upgrades, and flags IDN homograph phishing domains.
- **Smart Popup Guard:** Blocks unsolicited ad popups while permitting legitimate OAuth / SSO sign-in flows (Google, Microsoft, Apple, GitHub, Discord, Firebase, Facebook, Stripe) in isolated top-level dialog windows.
- **Fingerprinting Defenses:** Optional Canvas, WebGL/GPU, hardware concurrency, and WebRTC local IP leak protection.

### 2. YouTube Shield, Enhancer and SponsorBlock (`YouTubeAgent`)
- **Zero-Tamper AdSkipper Architecture:** Avoids modifying native browser prototypes (`fetch`, `XMLHttpRequest`, `JSON.parse`) so YouTube BotGuard and playback throttling are never triggered. Uses CSS blackout and capture-phase media lifecycle listeners to mute, finish, and skip in-player ads instantaneously.
- **Built-in SponsorBlock Client:** Queries the privacy-preserving SHA-256 hash-prefix SponsorBlock API to skip sponsor reads, intros, outros, and self-promotions automatically.
- **Audio-Only Background Mode:** Drops playback quality via the official player API (`tiny`) for listening to podcasts or music with minimal GPU/decode overhead.
- **UI De-Bloat Controls:** Independently hide Shorts shelves, feed clutter, end-screen cards, and comments, or customize the progress bar accent color.

### 3. Audio Mixer and DSP Enhancer (`AudioAgent`)
- **Web Audio API Processing Graph:** Clean real-time gain stage supporting **0% to 400% volume boost** on any tab.
- **Hardware-Style Equalizer:** Dedicated Bass (`lowshelf`, -12 dB to +18 dB) and Treble (`highshelf`, -12 dB to +12 dB) filters.
- **Vocal Compressor and Mono Downmix:** Evens out dynamic range between quiet dialogue and loud effects, with built-in presets and one-click reset.
- **Zero Idle Cost:** Remains completely dormant at default neutral values until adjusted.

### 4. Live Network and Media Stream Sniffer (`NetworkAgent`)
- **Real-Time CDP Capture:** Records HTTP/HTTPS requests, status codes, headers, and response payloads directly inside the shell with bounded per-target buffers.
- **Automatic Media Stream Detection:** Highlights **MP4**, **HLS (`.m3u8`)**, and **DASH (`.mpd`)** streams as they load.
- **One-Click Export:** Copy requests as **cURL**, export **HAR** archives, or generate ready-to-run **`ffmpeg`** stream download commands.

### 5. Web Dev and Security Audit Toolkit (`DevToolkitWindow`)
- **Page Security Audit:** Inspects CSP headers, mixed content, external scripts, forms, and page metadata at a glance.
- **DOM and HTML Exporter:** Captures live rendered DOM snapshots for offline analysis.
- **Storage Inspector:** View and clear `localStorage`, `sessionStorage`, and cookies per origin.
- **Live CSS and JS Override:** Inject and test custom stylesheets or scripts directly against the active tab.

### 6. Low-Memory Architecture and 1-Click RAM Cleaner
- **Lean Chromium Startup:** Disables heavy `BackForwardCache`, `Prerender2`, `OptimizationHints`, `MediaRouter`, and `AutofillServerCommunication` when Low-Memory Mode is enabled.
- **Aggressive Tab Suspension:** Background keep-alive pages are suspended immediately, idle tabs sleep automatically after 3 minutes, and tab preview bitmaps are released on sleep.
- **Live Status Bar RAM Monitor:** Displays real-time multi-process memory usage (`eWeb v0.9.1 · 210 MB`) in the status bar; clicking it sleeps all inactive background tabs across windows in one click without touching the active tab.
- **Built-in Task Manager (`Shift+Esc`):** Inspect per-process CPU, GPU, and private memory usage and terminate misbehaving renderer processes.

### 7. Smart Media, Downloads and Ergonomics
- **Minimalist Video Picture-in-Picture (`PipAgent`):** Displays a glassmorphic PiP toggle on any HTML5 `<video>` only during active pointer interaction and hides automatically with the player controls. Press **`Ctrl+I`** anytime to pop any video into a native OS-level always-on-top floating window.
- **Smart Download Manager:** Supports native **Drag and Drop** of completed files directly from the Downloads popup into Discord, Explorer, or the Desktop, one-click file path copy, SHA-256 checksum verification, pause/resume, and custom safety prompts.
- **Zero-Lag Omnibox with Subtle Typing Sounds:** Instant address bar input with zero animation lag and optional quiet, synthesized mechanical keyboard audio profiles (Creamy Thock, Soft Mechanical, Crisp Click, Minimal Tap) plus volume control.
- **Manifest V3 Extensions:** 1-click install directly from the Chrome Web Store, `.crx`/`.zip`, or unpacked folders, with toolbar pinning and 5 bundled extensions (`dark-pages`, `floating-video`, `free-copy`, `json-viewer`, `video-speed`).
- **Encrypted Vault and Multi-Profile Isolation:** Local **AES-256-GCM** encrypted storage secured via Windows DPAPI, Argon2id master password, or Windows Hello, plus Personal, Private, Guest, and Disposable profiles.

---

## Technical Architecture

eWeb enforces strict project separation across 15 modular .NET 10 assemblies. Only `eWeb.Chromium` references WebView2 types, keeping `eWeb.Core`, `eWeb.Security`, `eWeb.Privacy`, `eWeb.Vault`, and `eWeb.UI` decoupled and fully unit-testable.

```mermaid
flowchart TD
    App["eWeb.App (Win64 Entrypoint & Native Host)"] --> UI["eWeb.UI (WPF Midnight Glass Shell, MVVM)"]
    UI --> Core["eWeb.Core (Contracts, Settings, PopupRules)"]
    UI --> Chromium["eWeb.Chromium (WebView2 Engine & Agents)"]
    UI --> Privacy["eWeb.Privacy (EasyList Engine & Filter Compiler)"]
    UI --> Vault["eWeb.Vault (AES-256-GCM, Argon2id, DPAPI, Hello)"]
    UI --> Network["eWeb.Network (Download Queue & Transfer Manager)"]
    UI --> Extensions["eWeb.Extensions (MV3 CRX/Store Installer)"]
    Chromium --> Core
    Chromium --> Security["eWeb.Security (NavigationPolicy, ExternalPrograms, Safety)"]
    Chromium --> Agents["In-Page Agents: ShieldAgent, YouTubeAgent, AudioAgent, NetworkAgent, PipAgent"]
```

---

## Screenshots

### New Tab and Midnight Glass Shell
![eWeb New Tab Page](docs/new-tab.png)

### Live Theme Studio (11 Built-In Themes and Custom Live Editor)
![eWeb Themes](docs/themes.png)

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+L` / `Alt+D` | Focus address bar (supports `@tabs`, `@history`, `@bookmarks`, `@downloads`, `@settings`, `@extensions`) |
| `Ctrl+I` | Toggle always-on-top Picture-in-Picture for the active video |
| `Ctrl+Shift+P` | Open Command Palette |
| `Ctrl+T` / `Ctrl+W` | Open new tab / Close current tab |
| `Ctrl+Shift+T` | Reopen last closed tab |
| `Shift+Esc` | Open built-in Browser Task Manager |
| `F12` | Open Chromium DevTools |

---

## Build from Source

Requires Windows 10 or 11 (x64), Git, and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/eddit-git/eWeb.git
cd eWeb
dotnet build eWeb.sln -c Release -p:Platform=x64
dotnet test tests\eWeb.Tests\eWeb.Tests.csproj -c Release -p:Platform=x64
```

To package the Windows installer and portable release build:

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

## Author and License

Developed and maintained by **[eddit-git](https://github.com/eddit-git)**.

Released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
