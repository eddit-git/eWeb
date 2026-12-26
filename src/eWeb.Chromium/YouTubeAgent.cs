using System.Runtime.InteropServices;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Dedicated YouTube ad skipper, SponsorBlock client and enhancer.
/// Leaves all browser/JS prototypes (fetch, XHR, JSON.parse, Response) 100% native so BotGuard (282054944)
/// and YouTube's 3037019 throttling never trigger, while blacking out and instantly finishing video ads on frame 0.
/// </summary>
internal sealed class YouTubeAgent(ISettingsService settings)
{
    private bool _installed;

    public static bool IsYouTube(Uri? address) =>
        address is { Scheme: "http" or "https" } &&
        (address.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
         address.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase) ||
         address.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase));

    public static bool IsYouTubeSetting(SettingDefinition setting) =>
        setting == BrowserSettings.YouTubeAdBlock ||
        setting == BrowserSettings.YouTubeHideShorts ||
        setting == BrowserSettings.YouTubeHideBloat ||
        setting == BrowserSettings.YouTubeHideEndCards ||
        setting == BrowserSettings.YouTubeHideComments ||
        setting == BrowserSettings.YouTubeAudioOnly ||
        setting == BrowserSettings.YouTubeSponsorBlock ||
        setting == BrowserSettings.YouTubeBarColor;

    public async Task InstallAsync(CoreWebView2 core)
    {
        if (_installed) return;
        _installed = true;
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BuildBootstrapScript());
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    public async Task ApplyAsync(CoreWebView2 core)
    {
        try
        {
            var cfg = SerializeConfig();
            await core.ExecuteScriptAsync($"window.__ewebYtApply && window.__ewebYtApply({cfg});");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private string SerializeConfig() => JsonSerializer.Serialize(new
    {
        adBlock = settings.Get(BrowserSettings.YouTubeAdBlock),
        hideShorts = settings.Get(BrowserSettings.YouTubeHideShorts),
        hideBloat = settings.Get(BrowserSettings.YouTubeHideBloat),
        hideEndCards = settings.Get(BrowserSettings.YouTubeHideEndCards),
        hideComments = settings.Get(BrowserSettings.YouTubeHideComments),
        audioOnly = settings.Get(BrowserSettings.YouTubeAudioOnly),
        sponsorBlock = settings.Get(BrowserSettings.YouTubeSponsorBlock),
        barColor = settings.Get(BrowserSettings.YouTubeBarColor),
    });

    private string BuildBootstrapScript() => $$"""
(() => {
    if (!/(^|\.)youtube\.com$|(^|\.)youtu\.be$/i.test(location.hostname)) return;
    if (window.__ewebYtLoaded) return;
    window.__ewebYtLoaded = true;

    let cfg = {{SerializeConfig()}};

    // 1. Dynamic CSS: hides feed ads, blacks out in-player ads on frame 0 (opacity:0 preserves layout metrics),
    // and applies enhancer options (Shorts, bloat, end cards, comments, audio-only, bar color).
    const buildCss = () => {
        const parts = [];
        if (cfg.adBlock) {
            parts.push(`
                #movie_player.ad-showing video,
                #movie_player.ad-interrupting video,
                #movie_player.ad-showing .ytp-ad-player-overlay,
                #movie_player.ad-showing .ytp-ad-player-overlay-layout,
                #movie_player.ad-showing .ytp-ad-action-interstitial,
                #movie_player.ad-showing .ytp-ad-image-overlay,
                .ytp-ad-overlay-container {
                    opacity: 0 !important;
                    pointer-events: none !important;
                }
                ytd-ad-slot-renderer,
                ytd-in-feed-ad-layout-renderer,
                ytd-promoted-sparkles-web-renderer,
                ytd-promoted-sparkles-text-search-renderer,
                ytd-display-ad-renderer,
                ytd-action-companion-ad-renderer,
                ytd-companion-slot-renderer,
                ytd-rich-item-renderer:has(> #content > ytd-ad-slot-renderer),
                #masthead-ad,
                #player-ads,
                ytd-enforcement-message-view-model,
                tp-yt-paper-toast:has(a[href*="3037019"]) {
                    display: none !important;
                }
            `);
        }
        if (cfg.hideShorts) {
            parts.push(`
                ytd-rich-shelf-renderer[is-shorts], ytd-reel-shelf-renderer,
                ytd-mini-guide-entry-renderer[aria-label="Shorts"],
                a[title="Shorts"] {
                    display: none !important;
                }
            `);
        }
        if (cfg.hideBloat) {
            parts.push(`
                ytd-banner-promo-renderer, ytd-statement-banner-renderer, ytd-mealbar-promo-renderer,
                ytd-merch-shelf-renderer, ytd-brand-video-shelf-renderer,
                yt-mealbar-promo-renderer {
                    display: none !important;
                }
            `);
        }
        if (cfg.hideEndCards) {
            parts.push(`
                .ytp-ce-element, .ytp-cards-teaser, .ytp-cards-button {
                    display: none !important;
                }
            `);
        }
        if (cfg.hideComments) {
            parts.push(`
                #comments, ytd-comments {
                    display: none !important;
                }
            `);
        }
        if (cfg.audioOnly) {
            parts.push(`
                #movie_player video, .html5-video-container, .ytp-cued-thumbnail-overlay, .ytp-gradient-top {
                    display: none !important;
                    visibility: hidden !important;
                }
                ytd-watch-flexy #player-container-outer,
                ytd-watch-flexy #player-container-inner,
                ytd-watch-flexy #movie_player {
                    height: 68px !important;
                    min-height: 68px !important;
                    max-height: 68px !important;
                    padding-top: 0 !important;
                    background: #141822 !important;
                    border-radius: 12px !important;
                }
                ytd-watch-flexy #movie_player::before {
                    content: "Audio-only mode (video rendering disabled)";
                    position: absolute;
                    top: 8px;
                    left: 16px;
                    font-size: 12px;
                    color: rgba(255,255,255,0.65);
                    pointer-events: none;
                    z-index: 10;
                }
                ytd-watch-flexy .ytp-chrome-bottom {
                    opacity: 1 !important;
                    bottom: 0 !important;
                }
            `);
        }
        if (cfg.barColor && /^#[0-9a-fA-F]{6}$/.test(cfg.barColor)) {
            parts.push(`
                .ytp-play-progress, .ytp-scrubber-button, .ytp-swatch-background-color {
                    background-color: ${cfg.barColor} !important;
                }
                .ytp-play-progress {
                    box-shadow: 0 0 8px ${cfg.barColor}88 !important;
                }
            `);
        }
        return parts.join('\n');
    };

    const applyCss = () => {
        let style = document.getElementById('eweb-yt-style');
        if (!style) {
            style = document.createElement('style');
            style.id = 'eweb-yt-style';
            (document.head || document.documentElement).appendChild(style);
        }
        style.textContent = buildCss();
    };

    const applyAudioQuality = () => {
        if (!cfg.audioOnly) return;
        const player = document.getElementById('movie_player');
        if (player && typeof player.setPlaybackQualityRange === 'function') {
            try { player.setPlaybackQualityRange('tiny', 'tiny'); } catch {}
        }
    };

    window.__ewebYtApply = (next) => {
        cfg = Object.assign(cfg, next || {});
        applyCss();
        applyAudioQuality();
    };

    // 2. Event-driven AdSkipper engine (zero prototype tampering, instant mute + end-seek + skip click).
    const SKIP_SELECTORS = [
        '.ytp-skip-ad-button',
        '.ytp-ad-skip-button',
        '.ytp-ad-skip-button-modern',
        '.ytp-ad-skip-button-slot button',
        '.ytp-skip-ad button',
        '.ytp-ad-action-interstitial-slot button',
        '.ytp-ad-overlay-close-button'
    ].join(',');

    let wasMutedBeforeAd = null;
    let lastAdSrc = '';
    let mainVideoSrc = '';
    let observedPlayer = null;
    let lastUserInteraction = 0;
    let autoResumeUntil = Date.now() + 3000;

    window.addEventListener('keydown', (e) => {
        if (e.code === 'Space' || e.key === 'k' || e.key === 'K' || e.key === 'MediaPlayPause') {
            lastUserInteraction = Date.now();
        }
    }, true);
    window.addEventListener('pointerdown', (e) => {
        if (e.target && e.target.closest && e.target.closest('#movie_player')) {
            lastUserInteraction = Date.now();
        }
    }, true);

    const clickSkipButtons = (player) => {
        const buttons = player.querySelectorAll(SKIP_SELECTORS);
        for (const btn of buttons) {
            if (btn.offsetParent === null) continue;
            try { btn.click(); } catch {}
        }
    };

    const neutralizeAd = () => {
        if (!cfg.adBlock) return;
        const player = document.getElementById('movie_player');
        if (!player) return;
        const video = player.querySelector('video');
        const isAd = player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting');

        if (!isAd) {
            if (video && video.currentSrc) mainVideoSrc = video.currentSrc;
            if (wasMutedBeforeAd !== null) {
                if (video) {
                    video.muted = wasMutedBeforeAd;
                    if (video.playbackRate > 2) video.playbackRate = 1;
                    autoResumeUntil = Date.now() + 2500;
                    if (video.paused && !video.ended && Date.now() - lastUserInteraction > 500) {
                        video.play().catch(() => {});
                    }
                }
                wasMutedBeforeAd = null;
                lastAdSrc = '';
            }
            return;
        }

        // Ad is active: CSS already holds opacity: 0 so nothing flashes on screen.
        if (video) {
            if (wasMutedBeforeAd === null) wasMutedBeforeAd = video.muted;
            video.muted = true;

            const src = video.currentSrc || '';
            const hasAdOverlay = !!player.querySelector('.ytp-ad-player-overlay, .ytp-ad-player-overlay-layout, .ytp-ad-action-interstitial, .ytp-ad-text');
            const isAdStream = (src && src !== mainVideoSrc) || hasAdOverlay;

            if (isAdStream && Number.isFinite(video.duration) && video.duration > 0.2 && video.duration < 900) {
                if (video.currentTime < video.duration - 0.15 && lastAdSrc !== src + ':' + video.duration) {
                    lastAdSrc = src + ':' + video.duration;
                    try { video.currentTime = Math.max(0, video.duration - 0.05); } catch {}
                }
                if (video.paused) video.play().catch(() => {});
            } else if (isAdStream && video.playbackRate !== 16) {
                try { video.playbackRate = 16; } catch {}
            }
        }

        clickSkipButtons(player);
    };

    const ensureObserver = () => {
        const player = document.getElementById('movie_player');
        if (!player || player === observedPlayer) return;
        observedPlayer = player;
        try {
            const mo = new MutationObserver(neutralizeAd);
            mo.observe(player, { attributes: true, attributeFilter: ['class'], subtree: false });
            const adModule = player.querySelector('.ytp-ad-module');
            if (adModule) {
                const sub = new MutationObserver(neutralizeAd);
                sub.observe(adModule, { childList: true, subtree: true });
            }
        } catch {}
        neutralizeAd();
        applyAudioQuality();
    };

    // Capture media lifecycle events so the exact millisecond ad metadata arrives, we jump past it,
    // and if YouTube programmatically pauses the main video right after load or ad-skip, we resume it immediately.
    for (const evt of ['loadedmetadata', 'durationchange', 'canplay', 'playing', 'timeupdate']) {
        document.addEventListener(evt, (e) => {
            if (e.target && e.target.tagName === 'VIDEO') {
                if (evt === 'timeupdate') checkSponsorSkip();
                neutralizeAd();
            }
        }, true);
    }

    document.addEventListener('pause', (e) => {
        if (!cfg.adBlock || !e.target || e.target.tagName !== 'VIDEO') return;
        if (Date.now() > autoResumeUntil || Date.now() - lastUserInteraction <= 500) return;
        if (location.pathname !== '/watch' || e.target.ended) return;
        if (document.visibilityState === 'hidden' && !cfg.audioOnly) return;
        const player = document.getElementById('movie_player');
        if (!player || !player.contains(e.target)) return;
        if (player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting')) return;
        e.target.play().catch(() => {});
    }, true);

    const dismissPopups = () => {
        if (cfg.audioOnly) {
            const confirmBtn = document.querySelector('yt-confirm-dialog-renderer #confirm-button button');
            if (confirmBtn) confirmBtn.click();
        }
        if (!cfg.adBlock) return;
        const enforcement = document.querySelector('ytd-enforcement-message-view-model');
        if (enforcement) {
            const modal = enforcement.closest('tp-yt-paper-dialog');
            if (modal) modal.remove();
            const backdrop = document.querySelector('tp-yt-iron-overlay-backdrop');
            if (backdrop) backdrop.remove();
            const video = document.querySelector('#movie_player video');
            if (video && video.paused) video.play().catch(() => {});
        }
    };

    // 3. Built-in SponsorBlock (privacy-preserving SHA-256 prefix lookup via native fetch).
    const sbCache = new Map();
    let sbVideoId = '';
    let sbSegments = [];
    let sbLastSkip = 0;

    const getVideoId = () => {
        try {
            const u = new URL(location.href);
            if (u.pathname === '/watch') return u.searchParams.get('v') || '';
            const m = u.pathname.match(/^\/shorts\/([a-zA-Z0-9_-]{11})/);
            return m ? m[1] : '';
        } catch { return ''; }
    };

    const showSkipToast = (label) => {
        const player = document.getElementById('movie_player');
        if (!player) return;
        let toast = document.getElementById('eweb-sb-toast');
        if (!toast) {
            toast = document.createElement('div');
            toast.id = 'eweb-sb-toast';
            toast.style.cssText = 'position:absolute;bottom:64px;right:18px;z-index:9999;padding:7px 12px;border-radius:8px;background:rgba(15,23,42,0.88);color:#F8FAFC;font-size:12px;font-weight:600;border:1px solid rgba(56,189,248,0.45);pointer-events:none;transition:opacity 0.25s;';
            player.appendChild(toast);
        }
        toast.textContent = label;
        toast.style.opacity = '1';
        clearTimeout(toast._t);
        toast._t = setTimeout(() => { toast.style.opacity = '0'; }, 2400);
    };

    const loadSponsorSegments = async (vid) => {
        if (!vid || !cfg.sponsorBlock) { sbSegments = []; return; }
        if (sbCache.has(vid)) { sbSegments = sbCache.get(vid); return; }
        sbCache.set(vid, []);
        try {
            const buf = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(vid));
            const prefix = Array.from(new Uint8Array(buf)).slice(0, 2).map(b => b.toString(16).padStart(2, '0')).join('');
            const cats = encodeURIComponent('["sponsor","selfpromo","interaction","intro","outro"]');
            const res = await fetch(`https://sponsor.ajay.app/api/skipSegments/${prefix}?categories=${cats}`);
            if (!res.ok) return;
            const list = await res.json();
            const match = Array.isArray(list) ? list.find(x => x && x.videoID === vid) : null;
            const segs = (match && Array.isArray(match.segments)) ? match.segments : [];
            sbCache.set(vid, segs);
            if (sbVideoId === vid) sbSegments = segs;
        } catch {}
    };

    function checkSponsorSkip() {
        if (!cfg.sponsorBlock) return;
        const vid = getVideoId();
        if (vid !== sbVideoId) {
            sbVideoId = vid;
            sbSegments = [];
            if (vid) loadSponsorSegments(vid);
            return;
        }
        if (sbSegments.length === 0) return;
        const player = document.getElementById('movie_player');
        if (player && (player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting'))) return;
        const video = player && player.querySelector('video');
        if (!video || video.paused) return;
        const t = video.currentTime;
        const now = Date.now();
        if (now - sbLastSkip < 1200) return;
        for (const s of sbSegments) {
            const seg = s && s.segment;
            if (seg && seg.length === 2 && t >= seg[0] && t < seg[1] - 0.4) {
                video.currentTime = seg[1];
                sbLastSkip = now;
                showSkipToast('Skipped ' + (s.category || 'sponsor'));
                break;
            }
        }
    }

    if (document.documentElement) applyCss();
    else document.addEventListener('DOMContentLoaded', applyCss, { once: true });

    window.addEventListener('yt-navigate-finish', () => {
        if (location.pathname === '/watch') autoResumeUntil = Date.now() + 3500;
        ensureObserver();
        applyAudioQuality();
        checkSponsorSkip();
    });

    setInterval(() => {
        ensureObserver();
        dismissPopups();
    }, 1000);
})();
""";
}
