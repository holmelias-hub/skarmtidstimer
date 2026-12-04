using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Skarmtidstimer.Core;
using Skarmtidstimer.Native;
using static Skarmtidstimer.Native.NativeMethods;

namespace Skarmtidstimer.Windows;

/// <summary>Slutrutan. Ett fönster per bildskärm; bara det på huvudskärmen har lösenordsfältet.</summary>
public partial class LockWindow : Window
{
    private readonly DispatcherTimer _lockoutTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private RECT _bounds;
    private bool _busy;
    private System.Windows.Controls.Button? _firstChoice;

    internal bool IsPrimary { get; }
    internal bool AllowClose { get; set; }
    internal IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>
    /// Anropas när rätt lösenord har angetts (eller nödutgången i testläge).
    /// Andra argumentet: 0 = vanlig upplåsning, &gt;0 = extra tid, -1 = fritt resten av dagen.
    /// </summary>
    internal event Action<LockWindow, int>? UnlockRequested;

    /// <summary>Dagsgräns: efter rätt lösenord väljer föräldern hur mycket extra tid barnet får.</summary>
    internal bool OfferExtraTime { get; set; }

    internal LockWindow(bool isPrimary, RECT bounds)
    {
        IsPrimary = isPrimary;
        _bounds = bounds;
        InitializeComponent();
        Left = bounds.Left;
        Top = bounds.Top;
        Width = Math.Max(bounds.Width, 200);
        Height = Math.Max(bounds.Height, 200);

        UnlockPanel.Visibility = isPrimary ? Visibility.Visible : Visibility.Collapsed;
#if TESTLAGE
        // Nödutgången skapas bara i testbygget och finns inte i release-exe:n.
        if (isPrimary)
        {
            var emergency = new System.Windows.Controls.Button
            {
                Content = "Nödutgång (testläge)",
                Style = (Style)FindResource("BigButton"),
                Margin = new Thickness(0, 12, 0, 0),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xF1, 0xBF)),
            };
            emergency.Click += Emergency_Click;
            UnlockStack.Children.Add(emergency);
        }
#endif
        _lockoutTimer.Tick += (_, _) => UpdateLockout();
        Activated += (_, _) =>
        {
            if (!IsPrimary) return;
            if (_firstChoice is not null) { _firstChoice.Focus(); Keyboard.Focus(_firstChoice); }
            else { Pw.Focus(); Keyboard.Focus(Pw); }
        };
        Loaded += (_, _) => { Place(_bounds); if (IsPrimary) { UpdateLockout(); _lockoutTimer.Start(); } };
        Closed += (_, _) => _lockoutTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Place(_bounds);
    }

    /// <summary>Placerar fönstret exakt över skärmen (fysiska pixlar, fungerar med olika DPI).</summary>
    internal void Place(RECT bounds)
    {
        _bounds = bounds;
        var h = Handle;
        if (h != IntPtr.Zero)
            SetWindowPos(h, HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_SHOWWINDOW | SWP_NOACTIVATE);
    }

    internal bool IsPlacedCorrectly()
    {
        var h = Handle;
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r)) return true;
        return r.Left == _bounds.Left && r.Top == _bounds.Top && r.Right == _bounds.Right && r.Bottom == _bounds.Bottom;
    }

    internal void ShowMessage(string text) => MessageText.Text = text;

    private void UpdateLockout()
    {
        if (_busy) return;
        var left = PasswordGate.LockoutRemaining;
        UnlockButton.IsEnabled = left == TimeSpan.Zero;
        Pw.IsEnabled = left == TimeSpan.Zero;
        if (left > TimeSpan.Zero) MessageText.Text = PasswordGate.WaitMessage(left);
        else if (MessageText.Text.StartsWith("Vänta", StringComparison.Ordinal)) { MessageText.Text = ""; Pw.Focus(); }
    }

    private void Pw_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Unlock_Click(sender, e);
    }

    private async void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !UnlockButton.IsEnabled) return;
        _busy = true;
        UnlockButton.IsEnabled = false;
        MessageText.Text = "Kontrollerar …";
        // PBKDF2 körs på en bakgrundstråd så att UI-tråden (och tangentbordshooken) inte fryser.
        var (result, message) = await PasswordGate.CheckAsync(Pw.Password);
        _busy = false;
        Pw.Clear();
        if (result == GateResult.Ok)
        {
            MessageText.Text = "";
            if (OfferExtraTime) ShowExtraChoices();
            else UnlockRequested?.Invoke(this, 0);
            return;
        }
        MessageText.Text = message;
        UnlockButton.IsEnabled = true;
        UpdateLockout();
        Pw.Focus();
    }

    private void ShowExtraChoices()
    {
        _lockoutTimer.Stop();
        UnlockStack.Children.Clear();
        UnlockStack.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = "Hur mycket extra tid?",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        });
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = 3 };
        foreach (int m in new[] { 15, 30, 60 })
        {
            var b = new System.Windows.Controls.Button
            {
                Content = $"+{m} {Units.Short}",
                Style = (Style)FindResource("BigButton"),
                Margin = new Thickness(4, 0, 4, 0),
                MinHeight = 60,
                Name = $"Extra{m}",
            };
            int minutes = m;
            b.Click += (_, _) => UnlockRequested?.Invoke(this, minutes);
            grid.Children.Add(b);
            _firstChoice ??= b;
        }
        UnlockStack.Children.Add(grid);
        var rest = new System.Windows.Controls.Button
        {
            Content = "Fritt resten av dagen",
            Style = (Style)FindResource("PrimaryButton"),
            Margin = new Thickness(4, 12, 4, 0),
            Name = "RestOfDay",
        };
        rest.Click += (_, _) => UnlockRequested?.Invoke(this, -1);
        UnlockStack.Children.Add(rest);
        UnlockStack.Children.Add(MessageText);
        // Fokus på +15 så att föräldern kan välja med tangentbordet (Tab, mellanslag).
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (_firstChoice is null) return;
            _firstChoice.Focus();
            Keyboard.Focus(_firstChoice);
        });
    }

#if TESTLAGE
    private void Emergency_Click(object sender, RoutedEventArgs e)
    {
        Log.Write("Nödutgång använd (testläge).");
        UnlockRequested?.Invoke(this, OfferExtraTime ? 15 : 0);
    }
#endif

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose) e.Cancel = true;
        base.OnClosing(e);
    }
}
