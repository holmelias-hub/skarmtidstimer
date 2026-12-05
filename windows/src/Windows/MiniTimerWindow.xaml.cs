using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Skarmtidstimer.Core;
using Skarmtidstimer.Native;

namespace Skarmtidstimer.Windows;

/// <summary>Liten flytande timer som alltid ligger överst. Går att flytta men inte stänga.</summary>
public partial class MiniTimerWindow : Window
{
    private readonly DispatcherTimer _topmost = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private DateTime _blinkUntilUtc;
    private bool _blinkOn;
    private Brush? _normalCard;
    private bool _positioned;

    internal bool AllowClose { get; set; }
    internal event Action? OpenRequested;

    public MiniTimerWindow()
    {
        InitializeComponent();
        MouseLeftButtonDown += OnMouseDown;
        _normalCard = Card.Background;
        _blink.Tick += (_, _) => BlinkStep();
        _topmost.Tick += (_, _) => WindowHelper.KeepTopmost(new WindowInteropHelper(this).Handle);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { PlaceDefault(); _topmost.Start(); }
            else _topmost.Stop();
        };
    }

    private void PlaceDefault()
    {
        if (_positioned) return;
        _positioned = true;
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 12;
        Top = wa.Bottom - Height - 12;
    }

    internal void Update(TimerController t)
    {
        Clock.Fraction = t.DialFraction;
        TimeText.Text = t.State.Status == TimerStatus.Paused ? "Paus"
            : t.Budget?.Data.LocalUnlimited == true && !t.IsExpired ? "Fritt"
            : Units.Compact(t.Remaining);
    }

    /// <summary>Växlar mellan rött och vitt under angiven tid (förvarningarna).</summary>
    internal void Blink(TimeSpan duration)
    {
        if (duration < TimeSpan.FromSeconds(1)) duration = TimeSpan.FromSeconds(1);
        _blinkUntilUtc = DateTime.UtcNow + duration;
        if (_blink.IsEnabled) return;
        _blinkOn = false;
        _blink.Start();
        BlinkStep();
    }

    private void BlinkStep()
    {
        if (DateTime.UtcNow >= _blinkUntilUtc)
        {
            _blink.Stop();
            _blinkOn = false;
        }
        else
        {
            _blinkOn = !_blinkOn;
        }
        Card.Background = _blinkOn ? (Brush)FindResource("RedBrush") : _normalCard;
        TimeText.Foreground = _blinkOn ? Brushes.White : (Brush)FindResource("TextBrush");
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { OpenRequested?.Invoke(); return; }
        try { DragMove(); } catch (InvalidOperationException) { /* musknappen redan släppt */ }
        // Håll fönstret inom skärmarna.
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Left = Math.Clamp(Left, vs.Left, Math.Max(vs.Left, vs.Right - Width));
        Top = Math.Clamp(Top, vs.Top, Math.Max(vs.Top, vs.Bottom - Height));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) e.Cancel = true; // även Alt+F4
        base.OnClosing(e);
    }
}
