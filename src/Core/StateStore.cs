using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Skarmtidstimer.Core;

internal enum TimerStatus { Idle, Running, Paused }

/// <summary>Timerns sparade läge. EndUtc gäller vid Running, RemainingMs vid Paused.</summary>
internal sealed record TimerState(TimerStatus Status, DateTime EndUtc, long RemainingMs, long TotalMs)
{
    public static readonly TimerState Idle = new(TimerStatus.Idle, DateTime.MinValue, 0, 0);

    /// <summary>Används när state.json är manipulerad: tiden räknas som slut (fail-closed).</summary>
    public static readonly TimerState Tampered = new(TimerStatus.Running, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), 0, 0);
}

/// <summary>
/// Läser och skriver state.json (sluttiden). Filen har en HMAC-signatur så att
/// en ändring i t.ex. Anteckningar upptäcks – då räknas tiden som slut.
/// Nyckeln är inbyggd + datorns MachineGuid; det stoppar ändringar för hand,
/// men inte någon som kan baklängeskonstruera programmet. Det verkliga skyddet
/// är filrättigheterna (se README).
/// </summary>
internal static class StateStore
{
    private sealed class Dto
    {
        public string Status { get; set; } = "Idle";
        public string EndUtc { get; set; } = "";
        public long RemainingMs { get; set; }
        public long TotalMs { get; set; }
        public string SavedUtc { get; set; } = "";
        public string Mac { get; set; } = "";
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly Lazy<byte[]> Key = new(CreateKey);

    public enum LoadKind { Ok, Missing, Busy, Invalid }

    public static (LoadKind Kind, TimerState State) Load()
    {
        string path = AppPaths.StateFile;
        string text;
        try
        {
            if (!File.Exists(path)) return (LoadKind.Missing, TimerState.Idle);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            text = sr.ReadToEnd();
        }
        catch (FileNotFoundException) { return (LoadKind.Missing, TimerState.Idle); }
        catch (IOException) { return (LoadKind.Busy, TimerState.Idle); }
        catch (UnauthorizedAccessException)
        {
            // Om läsrätt tagits bort: behandla som manipulerad.
            return (LoadKind.Invalid, TimerState.Tampered);
        }

        try
        {
            var dto = JsonSerializer.Deserialize<Dto>(text, Json);
            if (dto is null) return (LoadKind.Invalid, TimerState.Tampered);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(dto.Mac), ComputeMac(dto)))
                return (LoadKind.Invalid, TimerState.Tampered);

            var status = Enum.Parse<TimerStatus>(dto.Status);
            var end = string.IsNullOrEmpty(dto.EndUtc)
                ? DateTime.MinValue
                : DateTime.Parse(dto.EndUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
            return (LoadKind.Ok, new TimerState(status, end, Math.Max(0, dto.RemainingMs), Math.Max(0, dto.TotalMs)));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return (LoadKind.Invalid, TimerState.Tampered);
        }
    }

    public static void Save(TimerState state)
    {
        var dto = new Dto
        {
            Status = state.Status.ToString(),
            EndUtc = state.Status == TimerStatus.Running ? state.EndUtc.ToString("o", CultureInfo.InvariantCulture) : "",
            RemainingMs = state.RemainingMs,
            TotalMs = state.TotalMs,
            SavedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
        };
        dto.Mac = Convert.ToBase64String(ComputeMac(dto));
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dto, Json));

        WriteShared(AppPaths.StateFile, bytes);
    }

    /// <summary>Nyckel för HMAC-signaturen (inbyggd del + datorns MachineGuid).</summary>
    internal static byte[] MacKey => Key.Value;

    /// <summary>
    /// Skriver en delad fil på plats (kräver bara skrivrätt till filen, inte till mappen).
    /// FileShare.None gör att andra sessioner väntar i stället för att läsa en halv fil.
    /// </summary>
    internal static void WriteShared(string path, byte[] bytes)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                fs.SetLength(0);
                fs.Write(bytes);
                fs.Flush(true);
                return;
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                last = ex;
                Thread.Sleep(50);
            }
            catch (DirectoryNotFoundException)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
            }
        }
        throw last ?? new IOException("Kunde inte spara " + Path.GetFileName(path));
    }

    /// <summary>Används av installationen (--init-state): skapar en giltig fil om den saknas eller är trasig.</summary>
    public static void EnsureInitialized()
    {
        var (kind, _) = Load();
        if (kind is LoadKind.Missing or LoadKind.Invalid)
            Save(TimerState.Idle);
        BudgetStore.EnsureInitialized();
    }

    private static byte[] ComputeMac(Dto d)
    {
        string canonical = $"v1|{d.Status}|{d.EndUtc}|{d.RemainingMs}|{d.TotalMs}|{d.SavedUtc}";
        return HMACSHA256.HashData(Key.Value, Encoding.UTF8.GetBytes(canonical));
    }

    private static byte[] CreateKey()
    {
        string machine = "";
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machine = k?.GetValue("MachineGuid") as string ?? "";
        }
        catch
        {
            // Ingen MachineGuid – använd bara den inbyggda delen.
        }
        return SHA256.HashData(Encoding.UTF8.GetBytes("Skarmtidstimer/state/7f3c9a1e-b2d4-4c55-9e61-0d8a2f6b4c13/" + machine));
    }
}
