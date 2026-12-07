using System.Windows.Threading;

namespace Skarmtidstimer.Core;

/// <summary>
/// Dagens tid från telefonappen (BudgetTracker) som en nedräkning: tick fyra gånger i sekunden,
/// förvarningar och slut. Utan Budget (datorn inte kopplad, eller kontot är inte barnets) räknas inget.
/// </summary>
internal sealed class TimerController
{
    private readonly DispatcherTimer _timer;
    private TimeSpan _prevRemaining;

    /// <summary>Satt när datorn är kopplad till telefonappen och den inloggade är barnet.</summary>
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
        if (Budget is not null)
        {
            Budget.Tick();
            _prevRemaining = Remaining;
            _timer.Start();
        }
        Tick?.Invoke();
    }

    public TimeSpan Remaining => Budget?.Remaining ?? TimeSpan.Zero;

    public bool IsExpired => Budget?.Expired ?? false;

    /// <summary>Föräldern har pausat räkningen.</summary>
    public bool IsPaused => Budget is { Data.Paused: true } && !IsExpired;

    /// <summary>Andel av urtavlan (60 enheter) som ska vara röd.</summary>
    public double DialFraction => Math.Clamp(Remaining / Units.FullDial, 0, 1);

    private void OnTimer()
    {
        var b = Budget!;
        b.Tick();

        var now = Remaining;
        // Ingen förvarning när räkningen är pausad eller hela dagens tid är kortare än varningen.
        bool running = !b.Data.Paused && now > TimeSpan.Zero;
        if (running && b.Allowed > Units.WarningAt && _prevRemaining > Units.WarningAt && now <= Units.WarningAt)
            WarningDue?.Invoke();
        if (running && b.Allowed > Units.FinalWarningAt && _prevRemaining > Units.FinalWarningAt && now <= Units.FinalWarningAt)
            FinalWarningDue?.Invoke();
        _prevRemaining = now;
        Tick?.Invoke();
    }
}
