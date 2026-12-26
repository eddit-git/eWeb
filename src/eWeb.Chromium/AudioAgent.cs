using System.Runtime.InteropServices;
using System.Text.Json;
using eWeb.Core;
using Microsoft.Web.WebView2.Core;

namespace eWeb.Chromium;

/// <summary>
/// Web Audio API mixer and enhancer for any page (volume boost up to 400%, bass/treble EQ, compressor, mono).
/// Stays completely dormant at default settings (100% / 0 dB / off) so it adds zero overhead until used.
/// </summary>
internal sealed class AudioAgent(ISettingsService settings)
{
    private bool _installed;

    public static bool IsAudioSetting(SettingDefinition setting) =>
        setting == BrowserSettings.AudioGain ||
        setting == BrowserSettings.AudioBass ||
        setting == BrowserSettings.AudioTreble ||
        setting == BrowserSettings.AudioCompressor ||
        setting == BrowserSettings.AudioMono;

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
            await core.ExecuteScriptAsync($"window.__ewebAudioApply && window.__ewebAudioApply({SerializeConfig()});");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private string SerializeConfig() => JsonSerializer.Serialize(new
    {
        gain = settings.Get(BrowserSettings.AudioGain),
        bass = settings.Get(BrowserSettings.AudioBass),
        treble = settings.Get(BrowserSettings.AudioTreble),
        compressor = settings.Get(BrowserSettings.AudioCompressor),
        mono = settings.Get(BrowserSettings.AudioMono),
    });

    private string BuildBootstrapScript() => $$"""
(() => {
    if (window.__ewebAudioLoaded) return;
    window.__ewebAudioLoaded = true;

    let cfg = {{SerializeConfig()}};
    let ctx = null;
    const hooked = new WeakMap();

    const isDefault = () => cfg.gain === 100 && cfg.bass === 0 && cfg.treble === 0 && !cfg.compressor && !cfg.mono;

    const ensureCtx = () => {
        if (!ctx) {
            const Ctx = window.AudioContext || window.webkitAudioContext;
            if (!Ctx) return null;
            ctx = new Ctx();
        }
        if (ctx.state === 'suspended') ctx.resume().catch(() => {});
        return ctx;
    };

    const updateNode = (nodes) => {
        nodes.gain.gain.value = Math.max(0, Math.min(4, cfg.gain / 100));
        nodes.bass.gain.value = Math.max(-12, Math.min(18, cfg.bass));
        nodes.treble.gain.value = Math.max(-12, Math.min(12, cfg.treble));
        nodes.comp.threshold.value = cfg.compressor ? -24 : 0;
        nodes.comp.ratio.value = cfg.compressor ? 8 : 1;
        nodes.gain.channelCountMode = cfg.mono ? 'explicit' : 'max';
        nodes.gain.channelCount = cfg.mono ? 1 : 2;
    };

    const hookMedia = (el) => {
        if (!el || hooked.has(el) || isDefault()) return;
        const audio = ensureCtx();
        if (!audio) return;
        try {
            const source = audio.createMediaElementSource(el);
            const bass = audio.createBiquadFilter();
            bass.type = 'lowshelf';
            bass.frequency.value = 120;
            const treble = audio.createBiquadFilter();
            treble.type = 'highshelf';
            treble.frequency.value = 4000;
            const comp = audio.createDynamicsCompressor();
            const gain = audio.createGain();
            source.connect(bass);
            bass.connect(treble);
            treble.connect(comp);
            comp.connect(gain);
            gain.connect(audio.destination);
            const nodes = { source, bass, treble, comp, gain };
            hooked.set(el, nodes);
            updateNode(nodes);
        } catch {}
    };

    const applyAll = () => {
        document.querySelectorAll('video, audio').forEach(el => {
            if (hooked.has(el)) updateNode(hooked.get(el));
            else if (!isDefault()) hookMedia(el);
        });
    };

    window.__ewebAudioApply = (next) => {
        cfg = Object.assign(cfg, next || {});
        applyAll();
    };

    document.addEventListener('play', (e) => {
        if (e.target && (e.target.tagName === 'VIDEO' || e.target.tagName === 'AUDIO')) {
            if (!isDefault()) hookMedia(e.target);
        }
    }, true);
})();
""";
}
