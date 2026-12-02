namespace Skarmtidstimer.Core;

internal enum GateResult { Ok, Wrong, LockedOut, ConfigError }

/// <summary>
/// Kontrollerar föräldralösenordet och ger en växande väntetid efter
/// för många felaktiga försök (3 fel → 30 s, sedan 60 s, 120 s … max 5 min).
/// Körs på en bakgrundstråd eftersom PBKDF2 tar en stund.
/// </summary>
internal static class PasswordGate
{
    private const int MaxAttempts = 3;
    private static readonly object Sync = new();
    private static int _failures;
    private static int _lockouts;
    private static DateTime _lockedUntilUtc = DateTime.MinValue;

    public static TimeSpan LockoutRemaining
    {
        get
        {
            lock (Sync)
            {
                var left = _lockedUntilUtc - DateTime.UtcNow;
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }
    }

    public static string WaitMessage(TimeSpan left) =>
        $"Vänta {(int)Math.Ceiling(left.TotalSeconds)} sekunder innan du försöker igen.";

    public static Task<(GateResult Result, string Message)> CheckAsync(string password) =>
        Task.Run(() => Check(password));

    private static (GateResult, string) Check(string password)
    {
        var left = LockoutRemaining;
        if (left > TimeSpan.Zero)
            return (GateResult.LockedOut, WaitMessage(left));

        var load = ConfigStore.Load();
        if (load.Config is null)
            return (GateResult.ConfigError, load.Error ?? "Inställningsfilen saknas.");

        bool ok;
        try { ok = PasswordHasher.Verify(load.Config, password); }
        catch (Exception ex) { return (GateResult.ConfigError, "Inställningsfilen är trasig: " + ex.Message); }

        lock (Sync)
        {
            if (ok)
            {
                _failures = 0;
                _lockouts = 0;
                return (GateResult.Ok, "");
            }

            _failures++;
            if (_failures >= MaxAttempts)
            {
                _failures = 0;
                _lockouts++;
                int seconds = Math.Min(30 * (1 << Math.Min(_lockouts - 1, 4)), 300);
                _lockedUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
                Log.Write($"För många felaktiga lösenordsförsök, väntetid {seconds} s.");
                return (GateResult.LockedOut, $"Fel lösenord för många gånger. Vänta {seconds} sekunder.");
            }

            int left2 = MaxAttempts - _failures;
            return (GateResult.Wrong, left2 == 1
                ? "Fel lösenord. 1 försök kvar innan en kort väntetid."
                : $"Fel lösenord. {left2} försök kvar innan en kort väntetid.");
        }
    }
}
