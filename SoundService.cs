using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Media;

namespace Rasura.Services;

public enum SoundKind { Click, Open, Done }

/// <summary>
/// Plays the embedded sound effects (snd_click / snd_open / snd_done .wav, "Quiet luxury" set).
/// Sounds can overlap (e.g. the clicks of the opening animation over the opening chime), so they are played
/// with WPF MediaPlayer from small cached files in %LocalAppData%\Rasura\Sounds.
/// Falls back to SoundPlayer (one sound at a time) if that is not possible.
/// </summary>
public static class SoundService
{
    private static readonly Dictionary<SoundKind, byte[]> Data = new();
    private static readonly Dictionary<SoundKind, string> Files = new();
    private static readonly List<MediaPlayer> Playing = new();   // keeps players alive until they finish
    private static readonly object Lock = new();

    public static bool Enabled { get; set; } = AppSettings.Load().SoundEffects;

    private static string SoundDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rasura", "Sounds");

    public static void Play(SoundKind kind)
    {
        if (!Enabled) return;
        try
        {
            var dispatcher = Application.Current?.Dispatcher;
            var file = EnsureFile(kind);
            if (dispatcher == null || file == null)
            {
                PlayFallback(kind);
                return;
            }

            dispatcher.InvokeAsync(() =>
            {
                try
                {
                    var player = new MediaPlayer { Volume = 1.0 };
                    void Done()
                    {
                        player.Close();
                        Playing.Remove(player);
                    }
                    player.MediaEnded += (_, _) => Done();
                    player.MediaFailed += (_, _) =>
                    {
                        Done();
                        PlayFallback(kind);
                    };
                    Playing.Add(player);
                    player.Open(new Uri(file, UriKind.Absolute));
                    player.Play();
                }
                catch { PlayFallback(kind); }
            });
        }
        catch { /* sound is optional */ }
    }

    private static string ResourceName(SoundKind kind) => kind switch
    {
        SoundKind.Click => "snd_click.wav",
        SoundKind.Open => "snd_open.wav",
        _ => "snd_done.wav"
    };

    private static byte[]? Load(SoundKind kind)
    {
        lock (Lock)
        {
            if (Data.TryGetValue(kind, out var cached)) return cached;
            using var s = typeof(SoundService).Assembly.GetManifestResourceStream(ResourceName(kind));
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return Data[kind] = ms.ToArray();
        }
    }

    /// <summary>Writes the sound to disk once (rewritten if it is missing or differs, e.g. after an update).</summary>
    private static string? EnsureFile(SoundKind kind)
    {
        var data = Load(kind);
        if (data == null) return null;
        lock (Lock)
        {
            try
            {
                var path = Path.Combine(SoundDir, ResourceName(kind));
                if (Files.TryGetValue(kind, out var known) && File.Exists(known)) return known;

                var existing = new FileInfo(path);
                if (!existing.Exists || existing.Length != data.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
                {
                    Directory.CreateDirectory(SoundDir);
                    File.WriteAllBytes(path, data);
                }
                Files[kind] = path;
                return path;
            }
            catch { return null; }
        }
    }

    private static void PlayFallback(SoundKind kind)
    {
        try
        {
            var data = Load(kind);
            if (data == null) return;
            new SoundPlayer(new MemoryStream(data)).Play();   // async, one sound at a time
        }
        catch { }
    }
}
