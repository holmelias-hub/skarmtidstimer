using System.Windows.Threading;

namespace Skarmtidstimer.Core;

/// <summary>
/// Håller reda på nedräkningen. Läser om state.json med jämna mellanrum så att
/// alla inloggade sessioner (t.ex. syskons konton) följer samma timer.
/// </summary>
internal sealed class TimerController
{
    private readonly DispatcherTimer _timer;
    private DateTime _lastPollUtc = DateTime.MinValue;
    private (bool Exists, DateTime Write, long Length) _lastStamp;
    private int _invalidReads;
    private TimeSpan _prevRemaining;

    public TimerState State { get; private set; } = TimerState.Idle;

    /// <summary>Satt när datorn är kopplad till telefonappen och den inloggade är barnet (dagsgräns).</summary>
    public BudgetTracker? Budget { get; }

    public event Action? Tick;
    public event Action? WarningDue;
    public event Action? FinalWarningDue;

    public TimerController()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => OnTimer();
        try
        {
            Budget = BudgetTracker.TryCreate();
        }
        catch (Exception ex)
        {
            Log.Write("Dagsgränsen kunde inte startas: " + ex);
        }
    }

    public void Begin()
    {
        if (Budget is not null) { Budget.Tick(); State = BudgetState(); }
        else Reload(force: true);
        _prevRemaining = Remaining;
        _timer.Start();
        Tick?.Invoke();
    }

    public TimeSpan Remaining => Budget is not null ? Budget.Remaining : State.Status switch
    {
        TimerStatus.Running => Max0(State.EndUtc - DateTime.UtcNow),
        TimerStatus.Paused => TimeSpan.FromMilliseconds(State.RemainingMs),
        _ => TimeSpan.Zero,
    };

    public bool IsExpired => Budget?.Expired ?? (State.Status == TimerStatus.Running && DateTime.UtcNow >= State.EndUtc);

    /// <summary>Dagsgränsen visas som en timer som går (eller är pausad) hela dagen.</summary>
    private TimerState BudgetState()
    {
        var b = Budget!;
        long total = (long)Math.Min(b.Allowed.TotalMilliseconds, TimeSpan.FromHours(24).TotalMilliseconds);
        if (b.Data.Paused && !b.Expired)
            return new TimerState(TimerStatus.Paused, DateTime.MinValue, (long)b.Remaining.TotalMilliseconds, total);
        return new TimerState(TimerStatus.Running, DateTime.UtcNow + b.Remaining, 0, total);
    }

    /// <summary>Andel av urtavlan (60 enheter) som ska vara röd.</summary>
    public double DialFraction => Math.Clamp(Remaining / Units.FullDial, 0, 1);

    // ---- Föräldraåtgärder (lösenordet är redan kontrollerat av UI:t) ----

    public void Start(TimeSpan duration) =>
        Apply(new TimerState(TimerStatus.Running, DateTime.UtcNow + duration, 0, (long)duration.TotalMilliseconds));

    public void SetRemaining(TimeSpan duration)
    {
        if (State.Status == TimerStatus.Paused)
            Apply(new TimerState(TimerStatus.Paused, DateTime.MinValue, (long)duration.TotalMilliseconds, (long)duration.TotalMilliseconds));
        else
            Start(duration);
    }

    public void Pause()
    {
        if (State.Status != TimerStatus.Running || IsExpired) return;
        Apply(State with { Status = TimerStatus.Paused, RemainingMs = (long)Remaining.TotalMilliseconds });
    }

    public void Resume()
    {
        if (State.Status != TimerStatus.Paused) return;
        Apply(State with { Status = TimerStatus.Running, EndUtc = DateTime.UtcNow + TimeSpan.FromMilliseconds(State.RemainingMs), RemainingMs = 0 });
    }

    public void Stop() => Apply(TimerState.Idle);

    private void Apply(TimerState next)
    {
        StateStore.Save(next); // kastar vid fel – UI:t visar meddelandet
        State = next;
        _invalidReads = 0;
        _lastStamp = Stamp();
        _prevRemaining = Remaining;
        Log.Write($"Ny status: {next.Status}, kvar {Remaining}");
        Tick?.Invoke();
    }

    private void OnTimer()
    {
        if (Budget is not null)
        {
            Budget.Tick();
            State = BudgetState();
        }
        else if (DateTime.UtcNow - _lastPollUtc > TimeSpan.FromSeconds(2))
            Reload(force: false);

        var now = Remaining;
        if (State.Status == TimerStatus.Running
            && State.TotalMs > Units.WarningAt.TotalMilliseconds   // ingen förvarning för korta timers
            && _prevRemaining > Units.WarningAt
            && now <= Units.WarningAt
            && now > TimeSpan.Zero)
        {
            WarningDue?.Invoke();
        }
        if (State.Status == TimerStatus.Running
            && State.TotalMs > Units.FinalWarningAt.TotalMilliseconds
            && _prevRemaining > Units.FinalWarningAt
            && now <= Units.FinalWarningAt
            && now > TimeSpan.Zero)
        {
            FinalWarningDue?.Invoke();
        }
        _prevRemaining = now;
        Tick?.Invoke();
    }

    private void Reload(bool force)
    {
        _lastPollUtc = DateTime.UtcNow;
        var stamp = Stamp();
        if (!force && stamp == _lastStamp && _invalidReads == 0) return;

        var (kind, state) = StateStore.Load();
        switch (kind)
        {
            case StateStore.LoadKind.Busy:
                return; // försök igen nästa gång
            case StateStore.LoadKind.Invalid:
                // Kan vara en halvskriven fil från en annan session – kräv tre misslyckanden i rad.
                if (++_invalidReads < 3 && !force) return;
                if (State != TimerState.Tampered)
                    Log.Write("state.json är ogiltig eller manipulerad – tiden räknas som slut.");
                State = state;
                break;
            default:
                _invalidReads = 0;
                State = state;
                break;
        }
        _lastStamp = stamp;
    }

    private static (bool, DateTime, long) Stamp()
    {
        try
        {
            var fi = new FileInfo(AppPaths.StateFile);
            return fi.Exists ? (true, fi.LastWriteTimeUtc, fi.Length) : (false, DateTime.MinValue, 0);
        }
        catch
        {
            return (false, DateTime.MinValue, -1);
        }
    }

    private static TimeSpan Max0(TimeSpan t) => t > TimeSpan.Zero ? t : TimeSpan.Zero;
}
