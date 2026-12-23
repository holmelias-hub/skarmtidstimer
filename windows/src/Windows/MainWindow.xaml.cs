using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>
/// Föräldrafönstret: dagens tid för barnet, paus och lås nu (allt kräver lösenordet).
/// På ett konto som inte begränsas visas bara om datorn är kopplad till telefonappen.
/// </summary>
public partial class MainWindow : Window
{
    private readonly TimerController _timer;
    private string? _configError;

    internal bool AllowClose { get; set; }

    internal MainWindow(TimerController timer)
    {
        _timer = timer;
        InitializeComponent();

        // Anpassa höjden till skärmen så att titelraden och knapparna alltid syns.
        var wa = SystemParameters.WorkArea;
        double max = Math.Max(300, wa.Height - 24);
        if (MinHeight > max) MinHeight = max;
        if (Height > max) Height = max;

        TestBanner.Visibility = Units.TestMode ? Visibility.Visible : Visibility.Collapsed;
        Title = $"Skärmtidstimer {Updater.Current}";
        if (_timer.Budget is { } b) Title += $" – {b.Device.ChildName}";
        else
        {
            ParentPanel.Visibility = Visibility.Collapsed;
            InfoPanel.Visibility = Visibility.Visible;
        }
        Activated += (_, _) => RefreshConfig();
        IsVisibleChanged += (_, _) => { if (IsVisible) { RefreshConfig(); Refresh(); } };
    }

    private void RefreshConfig()
    {
        _configError = ConfigStore.Load().Error;
        ConfigErrorText.Text = _configError ?? "";
        ConfigErrorBox.Visibility = _configError is null ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    public void Refresh()
    {
        if (!IsVisible) return;
        Clock.Fraction = _timer.DialFraction;
        if (_timer.Budget is not { } b)
        {
            var dev = DeviceConfig.Load();
            StatusText.Text = dev is null ? "Datorn är inte kopplad till telefonappen" : $"Kopplad till {dev.ChildName}";
            InfoText.Text = dev is null
                ? "Koppla datorn för att styra skärmtiden från telefonen. Öppna appen, välj barnet → Inställningar → Koppla en dator."
                : $"Dagsgränsen gäller barnets konto. Det här kontot ({Environment.UserName}) begränsas inte.";
            PairButton.Content = dev is null ? "Koppla till telefonappen" : "Koppla om";
            return;
        }

        string name = string.IsNullOrEmpty(b.Data.ChildName) ? b.Device.ChildName : b.Data.ChildName;
        StatusText.Text = b.Tampered ? "Tiden är slut (filen med dagens tid är ändrad)"
            : b.Expired ? $"{name}: tiden är slut för idag"
            : b.ToiletActive ? $"{name}: toabesök – {Units.Remaining(b.Remaining)} idag"
            : b.Data.Paused ? $"{name}: pausad – {Units.Remaining(b.Remaining)} idag"
            : $"{name}: {Units.Remaining(b.Remaining)} idag";
        SyncText.Text = b.SyncStatusText();
        SyncText.Visibility = Visibility.Visible;

        bool ok = _configError is null;
        PauseButton.IsEnabled = ok && !b.Expired;
        PauseButton.Content = b.Data.Paused ? "Fortsätt räkna" : "Pausa räkningen";
        LockButton.IsEnabled = ok && !b.Expired;
    }

    // ---- Föräldraåtgärder ----

    private bool Ask(string action) => PasswordDialog.Ask(this, action);

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Write("Kunde inte spara: " + ex);
            MessageBox.Show(this,
                $"Kunde inte spara dagens tid i {BudgetStore.FilePath}.\n\n{ex.Message}\n\n" +
                "Kör Skarmtidstimer-Setup.exe igen så att filen finns och har rätt behörighet.",
                "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        Refresh();
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.Budget is not { } budget) return;
        bool paused = budget.Data.Paused;
        if (Ask(paused ? "Fortsätta räkna tiden" : "Pausa räkningen (t.ex. för skolarbete)")) Run(() => budget.SetPaused(!paused));
    }

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.Budget is { } budget && Ask("Låsa datorn nu")) Run(budget.LockNow);
    }

    private void Pair_Click(object sender, RoutedEventArgs e)
    {
        // Kopplingen kräver administratör; programmet frågar själv (UAC).
        try { Process.Start(new ProcessStartInfo(AppPaths.ExePath, "--koppla") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("Kunde inte starta kopplingen: " + ex.Message); }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Stängning döljer bara fönstret; programmet fortsätter räkna i bakgrunden.
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
