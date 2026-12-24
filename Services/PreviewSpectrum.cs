using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Dsp;
using NAudio.Wave;

namespace MdModManager.Services;

// The device reads ahead. Keep a short history so the visualizer samples the
// audible cursor instead of the end of the last buffer submitted to WaveOut.
internal sealed class PreviewSpectrum
{
    private const int Size = 2048;
    private const int Mask = 65535;
    private readonly float[] _history = new float[Mask + 1];
    private readonly Complex[] _bins = new Complex[Size];
    private static readonly float[] Window = Enumerable.Range(0, Size)
        .Select(i => (float)FastFourierTransform.HannWindow(i, Size)).ToArray();
    private static readonly int[] Edges = [35, 80, 125, 185, 265, 375, 510, 710, 960, 1300, 1800, 2550, 3600, 5100, 7300, 10500, 15000];
    private int _written;
    private int _rate;
    private readonly Stopwatch _clock = new();
    private IWavePosition? _position;
    public float[] Levels { get; } = new float[Edges.Length - 1];
    public bool Playing => _clock.IsRunning;
    public double Seconds => _clock.Elapsed.TotalSeconds;

    public IWaveProvider Tap(IWaveProvider source)
    {
        _rate = source.WaveFormat.SampleRate;
        return new MonitorProvider(source, this);
    }

    public void Start(IWavePlayer output)
    {
        _position = output as IWavePosition;
        _clock.Restart();
    }

    public void Stop()
    {
        _clock.Stop();
        _position = null;
    }

    private sealed class MonitorProvider(IWaveProvider source, PreviewSpectrum spectrum) : IWaveProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            int bytes = source.Read(buffer, offset, count);
            var data = buffer.AsSpan(offset, bytes);
            var frames = bytes / WaveFormat.BlockAlign;
            var channels = WaveFormat.Channels;
            var start = spectrum._written;
            if (WaveFormat.BitsPerSample == 16)
            {
                var samples = MemoryMarshal.Cast<byte, short>(data);
                for (int i = 0; i < frames; i++)
                    spectrum._history[(start + i) & Mask] = (samples[i * channels] + samples[(i + 1) * channels - 1]) / 65536f;
            }
            else if (WaveFormat.BitsPerSample == 32 && WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat)
            {
                var samples = MemoryMarshal.Cast<byte, float>(data);
                for (int i = 0; i < frames; i++)
                    spectrum._history[(start + i) & Mask] = (samples[i * channels] + samples[(i + 1) * channels - 1]) * .5f;
            }
            Volatile.Write(ref spectrum._written, start + frames);
            return bytes;
        }
    }

    public void Update()
    {
        if (!Playing || _rate == 0) return;
        var time = Seconds;
        if (_position != null)
        {
            try { time = _position.GetPosition() / (double)_position.OutputWaveFormat.AverageBytesPerSecond; }
            catch (Exception) { _position = null; } // Some drivers do not expose a clock.
        }
        int written = Volatile.Read(ref _written);
        int end = Math.Clamp((int)(time * _rate), Math.Max(0, written - _history.Length + Size), written);
        for (int i = 0; i < Size; i++)
        {
            _bins[i].X = _history[(end - Size + i) & Mask] * Window[i];
            _bins[i].Y = 0;
        }
        FastFourierTransform.FFT(true, 11, _bins);
        for (int band = 0; band < Levels.Length; band++)
        {
            int low = (Edges[band] * Size + _rate - 1) / _rate;
            int high = Math.Min(Size / 2, (Edges[band + 1] * Size + _rate - 1) / _rate);
            float power = 0;
            for (int i = low; i < high; i++)
                power += _bins[i].X * _bins[i].X + _bins[i].Y * _bins[i].Y;
            float value = Math.Clamp((10 * MathF.Log10(power + 1e-9f) + 62 + band * 0.65f) / 46, 0, 1);
            Levels[band] += (value - Levels[band]) * (value > Levels[band] ? 0.78f : 0.22f);
        }
    }
}
