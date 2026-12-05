using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

public partial class PasswordDialog : Window
{
    private readonly DispatcherTimer _lockoutTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _busy;

    /// <summary>Öppen dialog, så att den kan stängas om slutrutan visas.</summary>
    internal static PasswordDialog? Current { get; private set; }

    private PasswordDialog(string action)
    {
        InitializeComponent();
        ActionText.Text = action;
        _lockoutTimer.Tick += (_, _) => UpdateLockout();
        Loaded += (_, _) => { Pw.Focus(); UpdateLockout(); _lockoutTimer.Start(); };
        Closed += (_, _) => { _lockoutTimer.Stop(); if (Current == this) Current = null; };
    }

    /// <summary>Visar dialogen. True om rätt lösenord angavs.</summary>
    internal static bool Ask(Window? owner, string action)
    {
        var d = new PasswordDialog(action);
        if (owner is { IsVisible: true }) d.Owner = owner;
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Current = d;
        return d.ShowDialog() == true;
    }

    private void UpdateLockout()
    {
        if (_busy) return;
        var left = PasswordGate.LockoutRemaining;
        OkButton.IsEnabled = left == TimeSpan.Zero;
        Pw.IsEnabled = left == TimeSpan.Zero;
        if (left > TimeSpan.Zero) MessageText.Text = PasswordGate.WaitMessage(left);
        else if (MessageText.Text.StartsWith("Vänta", StringComparison.Ordinal)) { MessageText.Text = ""; Pw.Focus(); }
    }

    private void Pw_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Ok_Click(sender, e);
    }

    private async void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !OkButton.IsEnabled) return;
        _busy = true;
        OkButton.IsEnabled = false;
        MessageText.Text = "Kontrollerar …";
        var (result, message) = await PasswordGate.CheckAsync(Pw.Password);
        _busy = false;
        if (!IsLoaded) return;
        if (result == GateResult.Ok)
        {
            DialogResult = true;
            return;
        }
        Pw.Clear();
        MessageText.Text = message;
        OkButton.IsEnabled = true;
        UpdateLockout();
        Pw.Focus();
    }
}
