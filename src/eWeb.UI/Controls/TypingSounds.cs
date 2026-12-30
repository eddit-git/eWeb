using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using eWeb.Core;

namespace eWeb.UI.Controls;

/// <summary>
/// Synthesizes subtle, low-volume Opera GX-style typing sounds in memory and plays them with zero latency.
/// </summary>
internal static class TypingSounds
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;
    private const int SampleRate = 44_100;

    private static readonly ConcurrentDictionary<(TypingSoundStyle Style, int VolumeBucket, KeyKind Kind, int Variant), PinnedSound> Cache = new();
    private static int _counter;

    private enum KeyKind { Normal, Space, Backspace, Enter }

    [DllImport("winmm.dll", SetLastError = false)]
    private static extern bool PlaySound(nint pszSound, nint hmod, uint fdwSound);

    public static void Play(TypingSoundStyle style, int volumePercent, Key key)
    {
        if (style == TypingSoundStyle.Off || volumePercent <= 0) return;
        var kind = key switch
        {
            Key.Space => KeyKind.Space,
            Key.Back or Key.Delete => KeyKind.Backspace,
            Key.Enter or Key.Return => KeyKind.Enter,
            _ => KeyKind.Normal,
        };
        var bucket = Math.Clamp((volumePercent + 2) / 5 * 5, 5, 100);
        var variant = kind == KeyKind.Normal ? (Interlocked.Increment(ref _counter) & 0x7FFFFFFF) % 3 : 0;
        var sound = Cache.GetOrAdd((style, bucket, kind, variant), static k => new PinnedSound(SynthesizeWav(k.Style, k.VolumeBucket / 100.0, k.Kind, k.Variant)));
        _ = PlaySound(sound.Pointer, 0, SndMemory | SndAsync | SndNoDefault);
    }

    private static byte[] SynthesizeWav(TypingSoundStyle style, double volume, KeyKind kind, int variant)
    {
        // Calibrated to stay genuinely quiet and pleasant even at higher slider values.
        var gain = volume * 0.24;
        var durationMs = style switch
        {
            TypingSoundStyle.CreamyThock => kind == KeyKind.Space ? 34 : 26,
            TypingSoundStyle.SoftMechanical => kind == KeyKind.Space ? 30 : 22,
            TypingSoundStyle.CrispClick => 18,
            _ => 20,
        };
        var sampleCount = SampleRate * durationMs / 1000;
        var samples = new short[sampleCount];

        // Deterministic micro-variation per key variant so fast typing sounds natural instead of robotic.
        var pitchMul = variant switch { 1 => 1.045, 2 => 0.96, _ => 1.0 };
        if (kind == KeyKind.Space) pitchMul *= 0.78;
        else if (kind == KeyKind.Backspace) pitchMul *= 0.88;
        else if (kind == KeyKind.Enter) pitchMul *= 0.72;

        var rng = new Random((int)style * 97 + (int)kind * 31 + variant * 13 + 7);
        double lp = 0;

        for (var i = 0; i < sampleCount; i++)
        {
            var t = (double)i / SampleRate;
            var attack = Math.Min(1.0, t / 0.0012);
            double signal;

            switch (style)
            {
                case TypingSoundStyle.CreamyThock:
                {
                    var bodyEnv = Math.Exp(-t * 155.0);
                    var bodyFreq = (210.0 - 70.0 * Math.Min(1.0, t / 0.015)) * pitchMul;
                    var body = Math.Sin(2.0 * Math.PI * bodyFreq * t) * bodyEnv * 0.85;
                    var overtone = Math.Sin(2.0 * Math.PI * bodyFreq * 2.1 * t) * Math.Exp(-t * 280.0) * 0.22;
                    var rawNoise = rng.NextDouble() * 2.0 - 1.0;
                    lp += 0.18 * (rawNoise - lp);
                    var transient = lp * Math.Exp(-t * 420.0) * 0.55;
                    signal = body + overtone + transient;
                    break;
                }
                case TypingSoundStyle.SoftMechanical:
                {
                    var clickEnv = Math.Exp(-t * 520.0);
                    var thockEnv = Math.Exp(-t * 190.0);
                    var click = Math.Sin(2.0 * Math.PI * 1650.0 * pitchMul * t) * clickEnv * 0.35;
                    var thock = Math.Sin(2.0 * Math.PI * 290.0 * pitchMul * t) * thockEnv * 0.70;
                    var rawNoise = rng.NextDouble() * 2.0 - 1.0;
                    lp += 0.28 * (rawNoise - lp);
                    signal = click + thock + lp * Math.Exp(-t * 460.0) * 0.45;
                    break;
                }
                case TypingSoundStyle.CrispClick:
                {
                    var env = Math.Exp(-t * 560.0);
                    var hi = Math.Sin(2.0 * Math.PI * 2400.0 * pitchMul * t) * env * 0.40;
                    var mid = Math.Sin(2.0 * Math.PI * 620.0 * pitchMul * t) * Math.Exp(-t * 320.0) * 0.45;
                    var rawNoise = rng.NextDouble() * 2.0 - 1.0;
                    lp += 0.40 * (rawNoise - lp);
                    signal = hi + mid + lp * Math.Exp(-t * 600.0) * 0.35;
                    break;
                }
                default: // MinimalTap
                {
                    var env = Math.Exp(-t * 240.0);
                    var tone = Math.Sin(2.0 * Math.PI * 420.0 * pitchMul * t) * env * 0.65;
                    var sub = Math.Sin(2.0 * Math.PI * 195.0 * pitchMul * t) * Math.Exp(-t * 180.0) * 0.35;
                    signal = tone + sub;
                    break;
                }
            }

            // Gentle fade-out at the end to prevent any DC pop.
            var tail = i > sampleCount - 64 ? (sampleCount - i) / 64.0 : 1.0;
            var value = Math.Clamp(signal * attack * tail * gain, -0.95, 0.95);
            samples[i] = (short)(value * short.MaxValue);
        }

        using var ms = new MemoryStream(44 + samples.Length * 2);
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8);
        bw.Write(36 + samples.Length * 2);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(samples.Length * 2);
        foreach (var s in samples) bw.Write(s);
        return ms.ToArray();
    }

    private sealed class PinnedSound
    {
        private readonly GCHandle _handle;
        public PinnedSound(byte[] wav) => _handle = GCHandle.Alloc(wav, GCHandleType.Pinned);
        public nint Pointer => _handle.AddrOfPinnedObject();
    }
}
