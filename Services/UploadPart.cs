using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using NAudio.Vorbis;
using NAudio.Wave;
using System.IO.Compression;
using System.Text;

namespace MdModManager.Services;

public sealed partial class UploadPart(string name, long bytes) : ObservableObject, IDisposable
{
    public string Name { get; } = name;
    public string Size => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1048576 => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes / 1048576d:0.##} MB"
    };
    private string Stem => Path.GetFileNameWithoutExtension(Name).ToLowerInvariant();
    public bool IsAudio => Stem == "demo" || Stem.StartsWith("music", StringComparison.Ordinal);
    public string Kind => Stem switch
    {
        "demo" => "DEMO",
        "music" => "BGM",
        "video" => "MV",
        _ when IsAudio => "BGM " + Stem[5..],
        _ => Path.GetExtension(Name)[1..].ToUpperInvariant()
    };

    private WaveOutEvent? _output;
    private WaveStream? _reader;
    private MemoryStream? _input;
    private DispatcherTimer? _timer;
    private bool _updating;
    [ObservableProperty] private bool _playing;
    [ObservableProperty] private bool _loaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Stamp))] private double _seconds;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Stamp))] private double _duration = 1;
    public string Stamp => $"{TimeSpan.FromSeconds(Seconds):mm\\:ss} / {TimeSpan.FromSeconds(Duration):mm\\:ss}";

    partial void OnSecondsChanged(double value)
    {
        if (!_updating && _reader != null)
            _reader.CurrentTime = TimeSpan.FromSeconds(value);
    }

    // Read only the chosen track from the previously validated package, without extracting files to disk.
    internal MemoryStream ReadTrack(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package, false), ZipArchiveMode.Read, false, Encoding.UTF8);
        var entry = zip.GetEntry(Name);
        if (!IsAudio || entry == null || entry.Length != bytes || bytes > 52428800)
            throw new InvalidDataException();
        using var input = entry.Open();
        var data = new byte[(int)bytes];
        input.ReadExactly(data);
        return new MemoryStream(data, false);
    }

    internal void Start(MemoryStream input, Action stopped)
    {
        _input = input;
        _reader = Path.GetExtension(Name).ToLowerInvariant() switch
        {
            ".ogg" => new VorbisWaveReader(input),
            ".mp3" => new Mp3FileReader(input),
            ".wav" => new WaveFileReader(input),
            _ => new StreamMediaFoundationReader(input, new MediaFoundationReader.MediaFoundationReaderSettings())
        };
        var output = _output = new WaveOutEvent();
        var volume = Ioc.Default.GetService<IConfigService>()?.Config.ChartPreviewVolume ?? 0.5;
        output.Init(PreviewAudio.WithVolume(_reader, volume));
        output.PlaybackStopped += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_output == output) stopped();
        });
        Duration = Math.Max(0.1, _reader.TotalTime.TotalSeconds);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) =>
        {
            if (_reader == null) return;
            _updating = true;
            try { Seconds = Math.Min(Duration, _reader.CurrentTime.TotalSeconds); }
            finally { _updating = false; }
        };
        Loaded = true;
        Toggle();
    }

    internal void Toggle()
    {
        if (_output == null) return;
        if (Playing) { _output.Pause(); _timer?.Stop(); }
        else { _output.Play(); _timer?.Start(); }
        Playing = !Playing;
    }

    public void Dispose()
    {
        _timer?.Stop();
        _timer = null;
        var output = _output;
        _output = null;
        output?.Dispose();
        _reader?.Dispose();
        _reader = null;
        _input?.Dispose();
        _input = null;
        Playing = Loaded = false;
        Seconds = 0;
    }
}
