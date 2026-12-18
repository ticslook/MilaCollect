using System.Diagnostics;
#if ANDROID
using Android.Media;
using Java.Nio;
#endif

namespace MilaCollect.Services;

/// <summary>
/// Gravação de áudio (AAC em .m4a, 64 kbps, mono), um gravador por vez.
/// Usa o MediaRecorder do Android. A gravação da entrevista inteira roda com um serviço em primeiro plano
/// (notificação), para continuar com a tela apagada ou com outro app aberto.
/// </summary>
public sealed class AudioRecorder
{
    public static AudioRecorder? Active { get; private set; }

    public string FilePath { get; }
    public bool IsPaused { get; private set; }
    public bool UsesForegroundService { get; }

    /// <summary>Disparado (na thread da interface) quando a duração máxima é atingida e a gravação para sozinha.</summary>
    public event Action? MaxDurationReached;

    private readonly Stopwatch _clock = new();
#if ANDROID
    private MediaRecorder? _recorder;
#endif

    private AudioRecorder(string path, bool foreground)
    {
        FilePath = path;
        UsesForegroundService = foreground;
    }

    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>Pausar/continuar exige Android 7 ou superior.</summary>
    public static bool CanPause =>
#if ANDROID
        OperatingSystem.IsAndroidVersionAtLeast(24);
#else
        false;
#endif

    public static AudioRecorder Start(string path, int maxSeconds, bool foreground)
    {
        Active?.Stop();
        var rec = new AudioRecorder(path, foreground);
#if ANDROID
        var ctx = Android.App.Application.Context;
        if (foreground) MilaCollect.Platforms.Android.InterviewRecordingService.Start(ctx);

        var r = OperatingSystem.IsAndroidVersionAtLeast(31) ? new MediaRecorder(ctx) : new MediaRecorder();
        try
        {
            r.SetAudioSource(AudioSource.Mic);
            r.SetOutputFormat(OutputFormat.Mpeg4);
            r.SetAudioEncoder(AudioEncoder.Aac);
            r.SetAudioEncodingBitRate(64000);
            r.SetAudioSamplingRate(44100);
            r.SetAudioChannels(1);
            r.SetOutputFile(path);
            if (maxSeconds > 0) r.SetMaxDuration(maxSeconds * 1000);
            r.Info += (s, e) =>
            {
                if (e.What == MediaRecorderInfo.MaxDurationReached)
                    MainThread.BeginInvokeOnMainThread(() => rec.MaxDurationReached?.Invoke());
            };
            r.Prepare();
            r.Start();
        }
        catch
        {
            r.Release();
            if (foreground) MilaCollect.Platforms.Android.InterviewRecordingService.Stop(ctx);
            throw;
        }
        rec._recorder = r;
#else
        throw new PlatformNotSupportedException("Gravação de áudio disponível só no Android.");
#endif
        rec._clock.Start();
        Active = rec;
        return rec;
    }

    public void Pause()
    {
#if ANDROID
        if (IsPaused || _recorder is null || !OperatingSystem.IsAndroidVersionAtLeast(24)) return;
        _recorder.Pause();
#endif
        _clock.Stop();
        IsPaused = true;
    }

    public void Resume()
    {
#if ANDROID
        if (!IsPaused || _recorder is null || !OperatingSystem.IsAndroidVersionAtLeast(24)) return;
        _recorder.Resume();
#endif
        _clock.Start();
        IsPaused = false;
    }

    /// <summary>Para e fecha o arquivo. Devolve a duração em segundos (0 se o arquivo ficou vazio/inválido).</summary>
    public int Stop()
    {
        _clock.Stop();
#if ANDROID
        if (_recorder != null)
        {
            try { _recorder.Stop(); } catch { /* parou sem dados: arquivo inválido */ }
            _recorder.Release();
            _recorder = null;
        }
        if (UsesForegroundService)
            MilaCollect.Platforms.Android.InterviewRecordingService.Stop(Android.App.Application.Context);
#endif
        if (Active == this) Active = null;
        var secs = AudioFiles.DurationSeconds(FilePath);
        return secs > 0 ? secs : 0;
    }
}

/// <summary>Toca um áudio por vez.</summary>
public static class AudioPlayer
{
    public static string? CurrentPath { get; private set; }
    public static event Action? StateChanged;
#if ANDROID
    private static MediaPlayer? _player;
#endif

    public static bool IsPlaying(string path) => CurrentPath == path;

    public static void Play(string path)
    {
        Stop();
#if ANDROID
        var p = new MediaPlayer();
        p.SetDataSource(path);
        p.Prepare();
        p.Completion += (s, e) => MainThread.BeginInvokeOnMainThread(Stop);
        p.Start();
        _player = p;
#endif
        CurrentPath = path;
        StateChanged?.Invoke();
    }

    public static void Stop()
    {
#if ANDROID
        if (_player != null)
        {
            try { _player.Stop(); } catch { }
            _player.Release();
            _player = null;
        }
#endif
        if (CurrentPath != null)
        {
            CurrentPath = null;
            StateChanged?.Invoke();
        }
    }
}

public static class AudioFiles
{
    public static int DurationSeconds(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0) return 0;
#if ANDROID
        try
        {
            using var mmr = new MediaMetadataRetriever();
            mmr.SetDataSource(path);
            var ms = mmr.ExtractMetadata(MetadataKey.Duration);
            return long.TryParse(ms, out var v) ? (int)Math.Round(v / 1000.0) : 0;
        }
        catch { return 0; }
#else
        return 0;
#endif
    }

    /// <summary>Junta dois .m4a (mesma configuração de gravação) em um só, sem recodificar.</summary>
    public static void Concatenate(string first, string second, string output)
    {
#if ANDROID
        var muxer = new MediaMuxer(output, MuxerOutputType.Mpeg4);
        int track = -1;
        long offset = 0;
        var buffer = ByteBuffer.Allocate(1 << 20)!;
        var info = new MediaCodec.BufferInfo();
        try
        {
            foreach (var input in new[] { first, second })
            {
                using var ex = new MediaExtractor();
                ex.SetDataSource(input);
                ex.SelectTrack(0);
                if (track < 0)
                {
                    track = muxer.AddTrack(ex.GetTrackFormat(0));
                    muxer.Start();
                }
                long last = offset;
                while (true)
                {
                    int size = ex.ReadSampleData(buffer, 0);
                    if (size < 0) break;
                    info.Set(0, size, ex.SampleTime + offset, MediaCodecBufferFlags.KeyFrame);
                    muxer.WriteSampleData(track, buffer, info);
                    last = info.PresentationTimeUs;
                    ex.Advance();
                }
                offset = last + 23220; // ~1 quadro AAC a 44,1 kHz
            }
        }
        finally
        {
            try { muxer.Stop(); } catch { }
            muxer.Release();
        }
#else
        File.Copy(first, output, true);
#endif
    }
}
