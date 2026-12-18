using System.IO;
using System.Media;

namespace SamirUninstaller.Services;

public enum SoundKind { Click, Open, Done }

/// <summary>Plays the embedded sound effects (snd_click / snd_open / snd_done .wav).</summary>
public static class SoundService
{
    private static readonly Dictionary<SoundKind, byte[]> Cache = new();

    public static bool Enabled { get; set; } = AppSettings.Load().SoundEffects;

    public static void Play(SoundKind kind)
    {
        if (!Enabled) return;
        try
        {
            if (!Cache.TryGetValue(kind, out var data))
            {
                var name = kind switch
                {
                    SoundKind.Click => "snd_click.wav",
                    SoundKind.Open => "snd_open.wav",
                    _ => "snd_done.wav"
                };
                using var s = typeof(SoundService).Assembly.GetManifestResourceStream(name);
                if (s == null) return;
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                data = ms.ToArray();
                Cache[kind] = data;
            }

            var player = new SoundPlayer(new MemoryStream(data));
            player.Play(); // async
        }
        catch { /* sound is optional */ }
    }
}
