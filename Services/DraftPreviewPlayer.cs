using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using NAudio.Vorbis;
using NAudio.Wave;

namespace MdModManager.Services;

// A single playback owner prevents an old PlaybackStopped callback closing a newer preview.
internal sealed class DraftPreviewPlayer : IDisposable
{
    private WaveOutEvent? _device;
    private WaveStream? _stream;

    public void Play(string path, Action ended)
    {
        Dispose();
        try
        {
            _stream = Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase)
                ? new VorbisWaveReader(path)
                : new AudioFileReader(path);
            var output = _device = new WaveOutEvent();
            var volume = Ioc.Default.GetService<IConfigService>()?.Config.ChartPreviewVolume ?? 0.5;
            output.Init(PreviewAudio.WithVolume(_stream, volume));
            output.PlaybackStopped += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_device != output) return;
                Dispose();
                ended();
            });
            output.Play();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var device = _device;
        _device = null;
        device?.Dispose();
        _stream?.Dispose();
        _stream = null;
    }
}
