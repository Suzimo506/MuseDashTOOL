using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MdModManager.Services;

internal static class PreviewAudio
{
    // Keep gain local to this stream. WaveOut.Volume can carry over to the next
    // track and attenuate the zone's already volume-adjusted PCM a second time.
    internal static IWaveProvider WithVolume(IWaveProvider source, double volume) =>
        new VolumeSampleProvider(source.ToSampleProvider())
        {
            Volume = (float)Math.Clamp(volume, 0, 1)
        }.ToWaveProvider16();
}
