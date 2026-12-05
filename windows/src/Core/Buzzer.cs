using System.IO;
using System.Media;

namespace Skarmtidstimer.Core;

/// <summary>
/// Kort brummande ljudsignal vid förvarningarna. Ljudet skapas i minnet
/// (samma signal som Linux-versionen), så ingen ljudfil behövs.
/// </summary>
internal static class Buzzer
{
    private static byte[]? _wav;
    private static SoundPlayer? _player; // hålls kvar medan ljudet spelas

    public static void Play()
    {
        Log.Write("Ljudsignal.");
        try
        {
            _wav ??= CreateWav();
            _player?.Dispose();
            _player = new SoundPlayer(new MemoryStream(_wav, writable: false));
            _player.Play(); // asynkront
        }
        catch (Exception ex)
        {
            Log.Write("Ljudsignalen kunde inte spelas: " + ex.Message);
        }
    }

    /// <summary>0,6 s mjukt klippt sinus (150 Hz) som pulserar 30 gånger i sekunden.</summary>
    internal static byte[] CreateWav(double seconds = 0.6, double freq = 150, int rate = 22050)
    {
        int n = (int)(seconds * rate);
        int ramp = (int)(0.02 * rate);
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(n * 2);
            double norm = Math.Tanh(3);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / rate;
                double tone = Math.Tanh(3 * Math.Sin(2 * Math.PI * freq * t)) / norm;
                double pulse = 0.65 + 0.35 * Math.Sin(2 * Math.PI * 30 * t);
                double edge = Math.Min(1.0, Math.Min((double)i / ramp, (double)(n - 1 - i) / ramp));
                w.Write((short)(0.45 * 32767 * tone * pulse * edge));
            }
        }
        return ms.ToArray();
    }
}
