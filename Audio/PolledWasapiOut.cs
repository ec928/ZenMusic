using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Runtime.InteropServices;

namespace ZenMusic.Audio;

/// <summary>
/// Shared-mode WASAPI output that keeps a deep buffer and refills it every few milliseconds.
/// NAudio's polled player sleeps for half the buffer, so one late wakeup — a hardware volume
/// step stalls the HDMI device — drains a 120 ms buffer and the track stutters.
/// </summary>
internal sealed class PolledWasapiOut : IWavePlayer, IWavePosition
{
    public const int SharedLatencyMilliseconds = 200;
    public const int PollMilliseconds = 5;

    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDevice _device;
    private AudioClient? _client;
    private AudioRenderClient? _render;
    private IWaveProvider? _source;
    private Thread? _thread;
    private volatile PlaybackState _state;
    private int _bufferFrames;
    private int _bytesPerFrame;
    private byte[] _readBuffer = Array.Empty<byte>();
    private float _volume = 1f;
    private bool _disposed;

    public PolledWasapiOut(string? deviceId)
    {
        _enumerator = new MMDeviceEnumerator();
        _device = string.IsNullOrEmpty(deviceId)
            ? _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console)
            : _enumerator.GetDevice(deviceId);
    }

    public WaveFormat OutputWaveFormat { get; private set; } = new(44100, 16, 2);

    public PlaybackState PlaybackState => _state;

    public event EventHandler<StoppedEventArgs>? PlaybackStopped;

    /// <summary>Stored only. Setting it must not write the endpoint: that is the volume wheel.</summary>
    public float Volume
    {
        get => _volume;
        set => _volume = value;
    }

    public void Init(IWaveProvider waveProvider)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state != PlaybackState.Stopped)
            throw new InvalidOperationException("Cannot initialize while playing.");

        _source = waveProvider;
        OutputWaveFormat = waveProvider.WaveFormat;
        _bytesPerFrame = Math.Max(1, OutputWaveFormat.BlockAlign);

        _client?.Dispose();
        _client = _device.AudioClient;
        var flags = AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
        long duration = SharedLatencyMilliseconds * 10_000L;
        _client.Initialize(AudioClientShareMode.Shared, flags, duration, 0, OutputWaveFormat, Guid.Empty);
        _bufferFrames = _client.BufferSize;
        _readBuffer = new byte[Math.Max(_bytesPerFrame, _bufferFrames * _bytesPerFrame)];
        _render = _client.AudioRenderClient;
    }

    public void Play()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_client == null || _source == null)
            throw new InvalidOperationException("Playback output is not initialized.");
        if (_state == PlaybackState.Playing) return;

        if (_state == PlaybackState.Stopped)
        {
            _state = PlaybackState.Playing;
            _thread = new Thread(PlayThread)
            {
                IsBackground = true,
                Priority = ThreadPriority.Highest,
                Name = "ZenMusic WASAPI"
            };
            _thread.Start();
        }
        else
        {
            _state = PlaybackState.Playing;
        }
    }

    public void Pause()
    {
        if (_state == PlaybackState.Playing)
            _state = PlaybackState.Paused;
    }

    public void Stop()
    {
        Thread? thread = _thread;
        _state = PlaybackState.Stopped;
        if (thread != null && thread.IsAlive && Thread.CurrentThread != thread)
            thread.Join();
        _thread = null;
    }

    public long GetPosition()
    {
        AudioClient? client = _client;
        if (client == null || _state == PlaybackState.Stopped) return 0;
        try
        {
            ulong pos = _state == PlaybackState.Playing
                ? client.AudioClockClient.AdjustedPosition
                : ReadClock(client);
            return (long)pos * OutputWaveFormat.AverageBytesPerSecond / (long)client.AudioClockClient.Frequency;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _render = null;
        _client?.Dispose();
        _client = null;
        _device.Dispose();
        _enumerator.Dispose();
    }

    private void PlayThread()
    {
        Exception? error = null;
        AudioClient? client = _client;
        AudioRenderClient? render = _render;
        IntPtr mmcssHandle = IntPtr.Zero;
        try
        {
            uint taskIndex = 0;
            try { mmcssHandle = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex); } catch { }

            if (client == null || render == null || _source == null) return;

            bool started = false;
            if (!WriteAvailable(render, _bufferFrames))
            {
                client.Start();
                started = true;
                while (_state != PlaybackState.Stopped)
                {
                    if (_state == PlaybackState.Playing)
                    {
                        int available = _bufferFrames - client.CurrentPadding;
                        if (available > 0 && WriteAvailable(render, available))
                            break;
                    }
                    Thread.Sleep(PollMilliseconds);
                }
            }

            if (started && _state == PlaybackState.Playing)
                Thread.Sleep(SharedLatencyMilliseconds);
            if (started)
                client.Stop();
            _state = PlaybackState.Stopped;
        }
        catch (Exception ex)
        {
            error = ex;
            _state = PlaybackState.Stopped;
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                try { AvRevertMmThreadCharacteristics(mmcssHandle); } catch { }
            }
        }

        PlaybackStopped?.Invoke(this, new StoppedEventArgs(error));
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [DllImport("avrt.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    /// <summary>Writes up to <paramref name="frameCount"/> frames. True when the source has ended.</summary>
    private bool WriteAvailable(AudioRenderClient render, int frameCount)
    {
        int frames = ReadFrames(frameCount);
        if (frames <= 0) return true;

        IntPtr dest = render.GetBuffer(frames);
        Marshal.Copy(_readBuffer, 0, dest, frames * _bytesPerFrame);
        render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
        // A short read still submitted audio. The next call observes the real end.
        return false;
    }

    private int ReadFrames(int frameCount)
    {
        IWaveProvider? source = _source;
        if (source == null || frameCount <= 0) return 0;

        int got = 0;
        while (got < frameCount)
        {
            int read = source.Read(_readBuffer, got * _bytesPerFrame, (frameCount - got) * _bytesPerFrame);
            if (read <= 0) break;
            int whole = read / _bytesPerFrame;
            got += whole;
            if (whole * _bytesPerFrame != read) break;
        }
        return got;
    }

    private static ulong ReadClock(AudioClient client)
    {
        client.AudioClockClient.GetPosition(out ulong pos, out _);
        return pos;
    }
}
