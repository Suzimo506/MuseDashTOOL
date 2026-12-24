using NAudio.Wave;

namespace MdModManager.Services;

internal static class PreviewAudio
{
    // Keep the volume control local to the stream, after loudness compensation.
    internal static IWaveProvider WithVolume(IWaveProvider source, double volume) =>
        new LeveledPreview(source.ToSampleProvider(), (float)Math.Clamp(volume, 0, 1)).ToWaveProvider16();

    private sealed class LeveledPreview(ISampleProvider source, float volume) : ISampleProvider
    {
        public WaveFormat WaveFormat => source.WaveFormat;

        // Fixed 100 ms windows, independent of the device's buffer size. Decode
        // one window ahead so gain can fall BEFORE a louder passage starts.
        private readonly int _channels = source.WaveFormat.Channels;
        private float[] _current = new float[source.WaveFormat.SampleRate / 10 * source.WaveFormat.Channels];
        private float[] _next = new float[source.WaveFormat.SampleRate / 10 * source.WaveFormat.Channels];
        private int _offset, _count, _nextCount, _hold;
        private float _gain = 1;
        private bool _started, _hasSignal;

        public int Read(float[] buffer, int offset, int count)
        {
            int written = 0;
            while (written < count)
            {
                if (_offset == _count && !PrepareWindow()) break;
                int take = Math.Min(count - written, _count - _offset);
                Array.Copy(_current, _offset, buffer, offset + written, take);
                _offset += take;
                written += take;
            }
            return written;
        }

        private int Fill(float[] samples)
        {
            int total = 0;
            while (total < samples.Length)
            {
                int read = source.Read(samples, total, samples.Length - total);
                if (read == 0) break;
                total += read;
            }
            return total;
        }

        private bool PrepareWindow()
        {
            if (!_started)
            {
                _nextCount = Fill(_next);
                _gain = TargetGain(_next.AsSpan(0, _nextCount)) ?? 1;
                _started = true;
            }
            if (_nextCount == 0) return false;
            (_current, _next) = (_next, _current);
            _count = _nextCount;
            _offset = 0;
            _nextCount = Fill(_next);
            bool firstSignal = !_hasSignal;
            float target = TargetGain(_next.AsSpan(0, _nextCount)) ?? _gain;
            // Hold for one second after a peak, then recover at most ~1 dB/s.
            // Never chase a beat or raise the noise floor during pauses.
            if (firstSignal || target <= _gain) _hold = 10;
            else if (_hold > 0) { _hold--; target = _gain; }
            else target = Math.Min(target, _gain * 1.012f);

            for (int i = 0; i < _count; i += _channels)
            {
                float gain = _gain + (target - _gain) * i / _count;
                for (int j = i; j < Math.Min(i + _channels, _count); j++)
                {
                    float sample = _current[j] * gain;
                    // Smoothly limit isolated transients before applying the user's volume.
                    float excess = Math.Abs(sample) - .9f;
                    if (excess > 0)
                        sample = MathF.CopySign(1 - .1f / (1 + 10 * excess), sample);
                    _current[j] = sample * volume;
                }
            }
            _gain = target;
            return true;
        }

        private float? TargetGain(ReadOnlySpan<float> samples)
        {
            if (samples.IsEmpty) return null;
            double energy = 0;
            foreach (float sample in samples) energy += sample * sample;
            float rms = (float)Math.Sqrt(energy / samples.Length);
            if (rms < .005f) return null;
            _hasSignal = true;
            return Math.Min(2, .15f / rms);
        }
    }
}
