using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skarmtidstimer.Native;

namespace Skarmtidstimer.Core;

/// <summary>
/// Dagens skärmtid på den här datorn (usage.json). Sparas lokalt så att räkningen
/// fortsätter utan nät och efter omstart. Signeras som state.json – en ändrad fil
/// räknas som "tiden slut" (fail-closed).
/// </summary>
internal sealed class BudgetData
{
    public string Day { get; set; } = "";
    public long MyMs { get; set; }
    public long OthersSeconds { get; set; }
    public int WeekdayMinutes { get; set; } = 60;
    public int WeekendMinutes { get; set; } = 120;
    public int ServerExtraMinutes { get; set; }
    public bool ServerLocked { get; set; }
    public string ServerChangedUtc { get; set; } = "";
    // Används inte längre (extra tid vid datorn är borttagen) men finns kvar så att äldre filer har samma signatur.
    public int LocalExtraMinutes { get; set; }
    public bool LocalUnlimited { get; set; }
    public bool LocalLocked { get; set; }
    public string LocalChangedUtc { get; set; } = "";
    public bool Paused { get; set; }
    public string ChildName { get; set; } = "";
    public string LastSyncUtc { get; set; } = "";

    // Utelämnas när de är tomma, så att filer från äldre versioner har samma signatur.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ToiletCount { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? ToiletStartUtc { get; set; }

    public string Mac { get; set; } = "";

    public static BudgetData NewDay(string day, BudgetData? previous) => new()
    {
        Day = day,
        WeekdayMinutes = previous?.WeekdayMinutes ?? 60,
        WeekendMinutes = previous?.WeekendMinutes ?? 120,
        ChildName = previous?.ChildName ?? "",
        LastSyncUtc = previous?.LastSyncUtc ?? "",
    };
}

internal static class BudgetMath
{
    public static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool IsWeekend(string day)
    {
        var d = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    }

    public static int BaseMinutes(BudgetData b) => IsWeekend(b.Day) ? b.WeekendMinutes : b.WeekdayMinutes;

    public static TimeSpan Allowed(BudgetData b) =>
        Units.FromAmount(Math.Max(0, BaseMinutes(b) + b.ServerExtraMinutes + b.LocalExtraMinutes));

    public static TimeSpan Used(BudgetData b) => TimeSpan.FromMilliseconds(b.MyMs) + TimeSpan.FromSeconds(b.OthersSeconds);

    /// <summary>Senaste föräldraåtgärden avgör: lås/upplåsning i telefonen eller vid datorn.</summary>
    public static bool IsLocked(BudgetData b)
    {
        var server = ParseUtc(b.ServerChangedUtc);
        var local = ParseUtc(b.LocalChangedUtc);
        if (server is null && local is null) return false;
        if (local is null || (server is not null && server > local)) return b.ServerLocked;
        return b.LocalLocked;
    }

    public static TimeSpan Remaining(BudgetData b)
    {
        if (IsLocked(b)) return TimeSpan.Zero;
        var r = Allowed(b) - Used(b);
        return r > TimeSpan.Zero ? r : TimeSpan.Zero;
    }

    public static DateTime? ParseUtc(string s) =>
        string.IsNullOrEmpty(s) ? null : DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();

    public static string FormatUtc(DateTime t) => t.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
}

internal static class BudgetStore
{
    public static string FilePath => Path.Combine(AppPaths.DataDir, "usage.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static (StateStore.LoadKind Kind, BudgetData? Data) Load()
    {
        string text;
        try
        {
            if (!File.Exists(FilePath)) return (StateStore.LoadKind.Missing, null);
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            text = sr.ReadToEnd();
        }
        catch (FileNotFoundException) { return (StateStore.LoadKind.Missing, null); }
        catch (IOException) { return (StateStore.LoadKind.Busy, null); }
        catch (UnauthorizedAccessException) { return (StateStore.LoadKind.Invalid, null); }

        if (string.IsNullOrWhiteSpace(text)) return (StateStore.LoadKind.Missing, null); // skapad av installationen
        try
        {
            var d = JsonSerializer.Deserialize<BudgetData>(text, Json);
            if (d is null) return (StateStore.LoadKind.Invalid, null);
            var mac = Convert.FromBase64String(d.Mac);
            if (!CryptographicOperations.FixedTimeEquals(mac, ComputeMac(d))) return (StateStore.LoadKind.Invalid, null);
            if (d.MyMs < 0 || d.OthersSeconds < 0) return (StateStore.LoadKind.Invalid, null);
            BudgetMath.IsWeekend(d.Day); // kastar vid ogiltigt datum
            return (StateStore.LoadKind.Ok, d);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return (StateStore.LoadKind.Invalid, null);
        }
    }

    public static void Save(BudgetData d)
    {
        d.Mac = Convert.ToBase64String(ComputeMac(d));
        StateStore.WriteShared(FilePath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(d, Json)));
    }

    /// <summary>Installationen skapar filen (så att barnen kan få skrivrätt till just den).</summary>
    public static void EnsureInitialized()
    {
        var (kind, _) = Load();
        if (kind is StateStore.LoadKind.Missing or StateStore.LoadKind.Invalid)
            Save(BudgetData.NewDay(BudgetMath.Today(), null));
    }

    private static byte[] ComputeMac(BudgetData d)
    {
        string saved = d.Mac;
        d.Mac = "";
        string canonical = "budget-v1|" + JsonSerializer.Serialize(d, Json);
        d.Mac = saved;
        return HMACSHA256.HashData(StateStore.MacKey, Encoding.UTF8.GetBytes(canonical));
    }
}

/// <summary>
/// Räknar barnets aktiva tid och synkar med telefonappen. Körs på UI-tråden från TimerController.
/// Bara den session som används just nu räknar och synkar; andra sessioner läser filen.
/// </summary>
internal sealed class BudgetTracker
{
    public static TimeSpan SyncInterval => TimeSpan.FromSeconds(20);

    private readonly DeviceConfig _device;
    private readonly ActivityMonitor _activity = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastTickMs;
    private DateTime _lastSaveUtc = DateTime.MinValue, _lastReloadUtc = DateTime.MinValue, _nextSyncUtc = DateTime.MinValue;
    private bool _dirty;
    private bool _wasInUse = true;
    private Task<SyncResult>? _sync;
    private string _syncDay = "";
    private int _invalidReads;

    public BudgetData Data { get; private set; }
    public bool Tampered { get; private set; }
    public bool Counting { get; private set; }
    public string? SyncError { get; private set; }
    public bool NotPaired { get; private set; }
    public DeviceConfig Device => _device;

    private BudgetTracker(DeviceConfig device)
    {
        _device = device;
        Data = BudgetData.NewDay(BudgetMath.Today(), null);
        Reload(force: true);
        Log.Write($"Sessionen används just nu: {ActivityMonitor.SessionInUse()}, aktivitet: {_activity.IsActive()} ({_activity.LastReason}).");
    }

    /// <summary>Skapar räknaren om datorn är kopplad och den inloggade är barnet.</summary>
    public static BudgetTracker? TryCreate()
    {
        var dev = DeviceConfig.Load();
        if (dev is null) return null;
        if (!dev.AppliesToCurrentUser())
        {
            Log.Write("Datorn är kopplad, men den inloggade användaren räknas inte som barn.");
            return null;
        }
        Log.Write($"Dagsgräns aktiv för {dev.ChildName} (enhet {dev.DeviceId}).");
        return new BudgetTracker(dev);
    }

    public TimeSpan Remaining => Tampered ? TimeSpan.Zero : BudgetMath.Remaining(Data);
    public TimeSpan Allowed => Tampered ? TimeSpan.Zero : BudgetMath.Allowed(Data);
    public bool Expired => Remaining <= TimeSpan.Zero;
    public DateTime? LastSyncUtc => BudgetMath.ParseUtc(Data.LastSyncUtc);

    // ---- Toabesök: barnet pausar själv timern, högst Units.ToiletPerDay gånger per dag ----

    public bool ToiletActive => !string.IsNullOrEmpty(Data.ToiletStartUtc);
    public int ToiletsLeft => Math.Max(0, Units.ToiletPerDay - Data.ToiletCount);

    public TimeSpan ToiletRemaining
    {
        get
        {
            if (BudgetMath.ParseUtc(Data.ToiletStartUtc ?? "") is not DateTime start) return TimeSpan.Zero;
            var r = start + Units.ToiletPause - DateTime.UtcNow;
            return r > TimeSpan.Zero ? r : TimeSpan.Zero;
        }
    }

    /// <summary>Varför ett toabesök inte går att starta just nu, eller null om det går.</summary>
    public string? ToiletBlocker()
    {
        if (Tampered || Expired) return "Tiden är slut för i dag.";
        if (Data.Paused) return "Timern är redan pausad.";
        if (ToiletActive) return "Toabesöket pågår redan.";
        if (ToiletsLeft == 0) return $"Du har använt dina {Units.ToiletPerDay} toabesök i dag.";
        return null;
    }

    /// <summary>Startar ett toabesök. Returnerar ett felmeddelande, eller null om pausen startade.</summary>
    public string? StartToilet()
    {
        if (ToiletBlocker() is string why) return why;
        Data.ToiletCount++;
        Data.ToiletStartUtc = BudgetMath.FormatUtc(DateTime.UtcNow);
        Persist();
        Log.Write($"Toabesök {Data.ToiletCount} av {Units.ToiletPerDay}: timern pausas i högst {Units.ToiletPause}.");
        return null;
    }

    private void CheckToilet(DateTime now)
    {
        if (BudgetMath.ParseUtc(Data.ToiletStartUtc ?? "") is not DateTime start) { Data.ToiletStartUtc = null; return; }
        var gone = now - start;
        string? why = null;
        if (gone < TimeSpan.Zero || gone >= Units.ToiletPause) why = "pausen är slut";
        // Mus eller tangentbord efter första minuten: barnet är tillbaka.
        else if (gone >= Units.ToiletGrace && ActivityMonitor.InputIdle() < gone - Units.ToiletGrace) why = "mus eller tangentbord användes";
        if (why is null) return;
        Data.ToiletStartUtc = null;
        Persist();
        Log.Write($"Toabesök slut ({why}) efter {Units.MinSec(gone)}.");
    }

    public void Tick()
    {
        long nowMs = _clock.ElapsedMilliseconds;
        // Stora hopp (viloläge, frysning) räknas inte.
        long delta = Math.Clamp(nowMs - _lastTickMs, 0, 2000);
        _lastTickMs = nowMs;
        var now = DateTime.UtcNow;

        bool inUse = ActivityMonitor.SessionInUse();
        if (!inUse)
        {
            if (_wasInUse && _dirty) Persist();
            _wasInUse = false;
            Counting = false;
            if (now - _lastReloadUtc > TimeSpan.FromSeconds(2)) Reload(force: false);
            return;
        }
        if (!_wasInUse)
        {
            // Ett annat konto kan ha räknat medan den här sessionen var låst – läs in filen först.
            _wasInUse = true;
            Reload(force: false);
        }

        if (Tampered)
        {
            Counting = false;
            return;
        }

        string today = BudgetMath.Today();
        if (Data.Day != today)
        {
            Log.Write($"Ny dag {today} – dagens tid nollställs.");
            Data = BudgetData.NewDay(today, Data);
            _dirty = true;
            _nextSyncUtc = now;
        }

        if (ToiletActive) CheckToilet(now);

        Counting = !Data.Paused && !ToiletActive && !Expired && _activity.IsActive();
        if (Counting)
        {
            Data.MyMs += delta;
            _dirty = true;
        }

        if (_sync is { IsCompleted: true }) FinishSync();
        if (_sync is null && now >= _nextSyncUtc) StartSync(now);

        if (_dirty && now - _lastSaveUtc > TimeSpan.FromSeconds(5)) Persist();
    }

    // ---- Föräldraåtgärder vid datorn (lösenordet redan kontrollerat) ----

    /// <summary>
    /// Häver ett "lås nu" (från telefonen eller datorn). Ger aldrig extra tid: är dagens tid slut
    /// returneras ett meddelande och datorn förblir låst. En manipulerad usage.json återställs.
    /// </summary>
    public string? Unlock()
    {
        RecoverIfTampered();
        if (BudgetMath.Allowed(Data) - BudgetMath.Used(Data) <= TimeSpan.Zero)
        {
            Persist();
            Log.Write("Förälder: upplåsning nekad – dagens tid är slut.");
            return "Dagens tid är slut. Extra tid kan inte ges.";
        }
        if (BudgetMath.IsLocked(Data))
        {
            Data.LocalLocked = false;
            Data.LocalChangedUtc = BudgetMath.FormatUtc(DateTime.UtcNow);
        }
        Persist();
        Log.Write("Förälder: låste upp.");
        return null;
    }

#if TESTLAGE
    /// <summary>Nödutgången i testbygget: lägger till lite tid så att testdatorn aldrig fastnar.</summary>
    public void EmergencyTime()
    {
        RecoverIfTampered();
        var missing = BudgetMath.Used(Data) - BudgetMath.Allowed(Data);
        Data.LocalExtraMinutes += Math.Max(0, (int)Math.Ceiling(missing / Units.One)) + 15;
        Data.LocalLocked = false;
        Data.LocalChangedUtc = BudgetMath.FormatUtc(DateTime.UtcNow);
        Persist();
    }
#endif

    public void LockNow()
    {
        RecoverIfTampered();
        Data.LocalLocked = true;
        Data.LocalChangedUtc = BudgetMath.FormatUtc(DateTime.UtcNow);
        Persist();
        Log.Write("Förälder: lås nu.");
    }

    public void SetPaused(bool paused)
    {
        RecoverIfTampered();
        Data.Paused = paused;
        Persist();
    }

    public void SyncSoon() => _nextSyncUtc = DateTime.UtcNow;

    // ---- Intern ----

    private void RecoverIfTampered()
    {
        if (!Tampered) return;
        Tampered = false;
        _invalidReads = 0;
        // Börja om dagen – servern ger tillbaka redan rapporterad tid vid nästa synk.
        Data = BudgetData.NewDay(BudgetMath.Today(), Data);
    }

    private void Persist()
    {
        try
        {
            BudgetStore.Save(Data);
            _dirty = false;
            _lastSaveUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Log.Write("usage.json kunde inte sparas: " + ex.Message);
            _lastSaveUtc = DateTime.UtcNow; // försök igen om en stund
        }
    }

    private void Reload(bool force)
    {
        _lastReloadUtc = DateTime.UtcNow;
        var (kind, data) = BudgetStore.Load();
        switch (kind)
        {
            case StateStore.LoadKind.Ok:
                _invalidReads = 0;
                Tampered = false;
                Data = data!;
                break;
            case StateStore.LoadKind.Missing:
                break; // behåll det vi har; sparas vid nästa ändring
            case StateStore.LoadKind.Invalid:
                if (++_invalidReads >= 3 || force)
                {
                    if (!Tampered) Log.Write("usage.json är ogiltig eller manipulerad – tiden räknas som slut.");
                    Tampered = true;
                }
                break;
        }
    }

    private void StartSync(DateTime now)
    {
        _nextSyncUtc = now + SyncInterval;
        _syncDay = Data.Day;
        long seconds = Data.MyMs / 1000;
        _sync = Task.Run(() => SyncClient.SyncAsync(_device, _syncDay, seconds));
    }

    private void FinishSync()
    {
        var task = _sync!;
        _sync = null;
        if (task.IsFaulted)
        {
            var ex = task.Exception!.GetBaseException();
            NotPaired = ex is ApiException { NotPaired: true };
            if (SyncError != ex.Message) Log.Write("Synk misslyckades: " + ex.Message);
            SyncError = ex.Message;
            return;
        }
        var r = task.Result;
        SyncError = null;
        NotPaired = false;
        Data.ChildName = r.ChildName;
        Data.WeekdayMinutes = r.WeekdayMinutes;
        Data.WeekendMinutes = r.WeekendMinutes;
        Data.LastSyncUtc = BudgetMath.FormatUtc(DateTime.UtcNow);
        if (r.Day == Data.Day && _syncDay == Data.Day)
        {
            // Tid som redan rapporterats (t.ex. om usage.json raderats) går inte att bli av med.
            if (r.MySeconds * 1000 > Data.MyMs) Data.MyMs = r.MySeconds * 1000;
            Data.OthersSeconds = Math.Max(0, r.UsedSeconds - r.MySeconds);
            Data.ServerExtraMinutes = r.ExtraMinutes;
            Data.ServerLocked = r.Locked;
            Data.ServerChangedUtc = r.ChangedAtUtc is DateTime c ? BudgetMath.FormatUtc(c) : "";
        }
        _dirty = true;
    }

    /// <summary>Text till föräldern om kontakten med telefonappen.</summary>
    public string SyncStatusText()
    {
        if (NotPaired) return "Datorn är borttagen i telefonappen. Koppla den igen.";
        var last = LastSyncUtc;
        string when = last is null ? "aldrig" : last.Value.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        return SyncError is null && last is not null
            ? $"Styrs från telefonappen · senaste kontakt {when}"
            : $"Ingen kontakt med telefonappen (senast {when}) – senaste reglerna gäller.";
    }
}
