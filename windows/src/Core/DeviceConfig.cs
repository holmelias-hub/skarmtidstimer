using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Skarmtidstimer.Core;

/// <summary>
/// enhet.json – finns bara när datorn är kopplad till telefonappen.
/// Skrivs av administratören (--koppla), barnen får bara läsa.
/// </summary>
internal sealed class DeviceConfig
{
    public const string DefaultUrl = "https://yotpgbwjaafuhplfyzjw.supabase.co";
    public const string DefaultKey = "sb_publishable_qLlyKIGKJU44VHrD9BaOWA_TeRd7Lpp";

    public int Version { get; set; } = 1;
    public string? Url { get; set; }
    public string? Key { get; set; }
    public string DeviceId { get; set; } = "";
    public string Token { get; set; } = "";
    public string ChildName { get; set; } = "";
    /// <summary>SID för de Windows-konton som räknas som barnet. Tom lista = alla konton utan administratörsrätt.</summary>
    public List<string> Accounts { get; set; } = new();

    [JsonIgnore] public string ApiUrl => string.IsNullOrWhiteSpace(Url) ? DefaultUrl : Url!.TrimEnd('/');
    [JsonIgnore] public string ApiKey => string.IsNullOrWhiteSpace(Key) ? DefaultKey : Key!;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string FilePath => Path.Combine(AppPaths.DataDir, "enhet.json");

    public static DeviceConfig? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var c = JsonSerializer.Deserialize<DeviceConfig>(File.ReadAllText(FilePath), Json);
            if (c is null || string.IsNullOrWhiteSpace(c.Token)) return null;
            return c;
        }
        catch (Exception ex)
        {
            Log.Write("enhet.json kunde inte läsas: " + ex.Message);
            return null;
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
    }

    /// <summary>Gäller dagsgränsen för den inloggade användaren?</summary>
    public bool AppliesToCurrentUser()
    {
        using var id = WindowsIdentity.GetCurrent();
        string sid = id.User?.Value ?? "";
        if (Accounts.Count > 0) return Accounts.Contains(sid, StringComparer.OrdinalIgnoreCase);
        return !IsAdministratorAccount(id);
    }

    public static string? ToSid(string accountName)
    {
        try
        {
            return new NTAccount(accountName).Translate(typeof(SecurityIdentifier)).Value;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    /// <summary>Sant även för administratörer som kör med UAC-filtrerad (icke-upphöjd) behörighet.</summary>
    private static bool IsAdministratorAccount(WindowsIdentity id)
    {
        if (new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)) return true;
        const int TokenElevationType = 18, TokenElevationTypeDefault = 1;
        return GetTokenInformation(id.Token, TokenElevationType, out int type, sizeof(int), out _)
               && type != TokenElevationTypeDefault;
    }
}

internal sealed record SyncResult(
    string ChildName, int WeekdayMinutes, int WeekendMinutes, string Day,
    int ExtraMinutes, bool Locked, DateTime? ChangedAtUtc, long UsedSeconds, long MySeconds);

internal sealed class ApiException(string message, bool notPaired) : Exception(message)
{
    public bool NotPaired { get; } = notPaired;
}

/// <summary>Anrop till Supabase (två databasfunktioner).</summary>
internal static class SyncClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<SyncResult> SyncAsync(DeviceConfig dev, string day, long seconds)
    {
        using var doc = await CallAsync(dev.ApiUrl, dev.ApiKey, "device_sync",
            new { p_token = dev.Token, p_day = day, p_seconds = seconds }).ConfigureAwait(false);
        var r = doc.RootElement;
        DateTime? changed = r.TryGetProperty("changed_at", out var c) && c.ValueKind == JsonValueKind.String
            ? c.GetDateTime().ToUniversalTime() : null;
        return new SyncResult(
            r.GetProperty("child_name").GetString() ?? "",
            r.GetProperty("weekday_minutes").GetInt32(),
            r.GetProperty("weekend_minutes").GetInt32(),
            r.GetProperty("day").GetString() ?? day,
            r.GetProperty("extra_minutes").GetInt32(),
            r.GetProperty("locked").GetBoolean(),
            changed,
            r.GetProperty("used_seconds").GetInt64(),
            r.GetProperty("my_seconds").GetInt64());
    }

    public static async Task<(string DeviceId, string Token, string ChildName)> PairAsync(string url, string key, string code, string name)
    {
        using var doc = await CallAsync(url, key, "device_pair", new { p_code = code, p_name = name }).ConfigureAwait(false);
        var r = doc.RootElement;
        return (r.GetProperty("device_id").GetString() ?? "", r.GetProperty("token").GetString() ?? "", r.GetProperty("child_name").GetString() ?? "");
    }

    private static async Task<JsonDocument> CallAsync(string url, string key, string function, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url.TrimEnd('/')}/rest/v1/rpc/{function}")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("apikey", key);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var resp = await Http.SendAsync(req).ConfigureAwait(false);
        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string msg = text;
            try
            {
                using var err = JsonDocument.Parse(text);
                if (err.RootElement.TryGetProperty("message", out var m)) msg = m.GetString() ?? text;
            }
            catch (JsonException) { }
            bool notPaired = msg.Contains("inte kopplad", StringComparison.OrdinalIgnoreCase);
            throw new ApiException($"{(int)resp.StatusCode}: {msg}", notPaired);
        }
        return JsonDocument.Parse(text);
    }
}
