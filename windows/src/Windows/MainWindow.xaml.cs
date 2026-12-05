using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

public partial class MainWindow : Window
{
    private readonly TimerController _timer;
    private string? _configError;

    internal bool AllowClose { get; set; }

    internal MainWindow(TimerController timer)
    {
        _timer = timer;
        InitializeComponent();

        // Anpassa höjden till skärmen så att titelraden och knapparna alltid syns
        // (innehållet går att skrolla om skärmen är liten).
        var wa = SystemParameters.WorkArea;
        double max = Math.Max(300, wa.Height - 24);
        if (MinHeight > max) MinHeight = max;
        if (Height > max) Height = max;

        TestBanner.Visibility = Units.TestMode ? Visibility.Visible : Visibility.Collapsed;
        ChooseLabel.Text = _timer.Budget is null ? $"Välj antal {Units.Plural}" : $"Ge extra tid idag ({Units.Plural})";
        if (_timer.Budget is not null) { AmountBox.Text = "15"; Title = $"Skärmtidstimer – {_timer.Budget.Device.ChildName}"; }
        UnitText.Text = Units.Short;
        Activated += (_, _) => RefreshConfig();
        IsVisibleChanged += (_, _) => { if (IsVisible) { RefreshConfig(); Refresh(); } };
        HighlightQuick();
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
        if (_timer.Budget is { } budget) { RefreshBudget(budget); return; }
        var st = _timer.State.Status;
        Clock.Fraction = _timer.DialFraction;
        StatusText.Text = _timer.IsExpired ? "Tiden är slut"
            : st switch
            {
                TimerStatus.Running => Units.Remaining(_timer.Remaining),
                TimerStatus.Paused => "Pausad – " + Units.Remaining(_timer.Remaining),
                _ => "Ingen timer igång",
            };

        bool canStart = _configError is null;
        StartButton.IsEnabled = canStart;
        StartButton.Content = st == TimerStatus.Idle ? "Starta" : "Ändra tid";
        PauseButton.IsEnabled = canStart && st != TimerStatus.Idle && !_timer.IsExpired;
        PauseButton.Content = st == TimerStatus.Paused ? "Fortsätt" : "Pausa";
        StopButton.IsEnabled = canStart && st != TimerStatus.Idle;
    }

    private void RefreshBudget(BudgetTracker b)
    {
        Clock.Fraction = _timer.DialFraction;
        string name = string.IsNullOrEmpty(b.Data.ChildName) ? b.Device.ChildName : b.Data.ChildName;
        StatusText.Text = b.Tampered ? "Tiden är slut (filen med dagens tid är ändrad)"
            : b.Data.LocalUnlimited && !b.Expired ? $"{name}: fritt resten av dagen"
            : b.Expired ? $"{name}: tiden är slut för idag"
            : b.Data.Paused ? $"{name}: pausad – {Units.Remaining(b.Remaining)} idag"
            : $"{name}: {Units.Remaining(b.Remaining)} idag";
        SyncText.Text = b.SyncStatusText();
        SyncText.Visibility = Visibility.Visible;

        bool ok = _configError is null;
        StartButton.IsEnabled = ok;
        StartButton.Content = "Ge extra tid";
        PauseButton.IsEnabled = ok && !b.Expired;
        PauseButton.Content = b.Data.Paused ? "Fortsätt räkna" : "Pausa räkningen";
        StopButton.IsEnabled = ok && !b.Expired;
        StopButton.Content = "Lås nu";
    }

    // ---- Val av tid ----

    private int? ReadAmount()
    {
        if (int.TryParse(AmountBox.Text, out int n) && n >= Units.MinAmount && n <= Units.MaxAmount) return n;
        MessageBox.Show(this, $"Välj mellan {Units.MinAmount} och {Units.MaxAmount} {Units.Plural}.", "Skärmtidstimer",
            MessageBoxButton.OK, MessageBoxImage.Information);
        return null;
    }

    private void SetAmount(int n)
    {
        AmountBox.Text = Math.Clamp(n, Units.MinAmount, Units.MaxAmount).ToString();
    }

    private void Quick_Click(object sender, RoutedEventArgs e) => SetAmount(int.Parse((string)((Button)sender).Tag));
    private void Minus_Click(object sender, RoutedEventArgs e) => SetAmount((int.TryParse(AmountBox.Text, out int n) ? n : 30) - 5);
    private void Plus_Click(object sender, RoutedEventArgs e) => SetAmount((int.TryParse(AmountBox.Text, out int n) ? n : 30) + 5);

    private void AmountBox_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = !e.Text.All(char.IsDigit);

    private void AmountBox_TextChanged(object sender, TextChangedEventArgs e) => HighlightQuick();

    private void HighlightQuick()
    {
        if (QuickGrid is null) return;
        foreach (Button b in QuickGrid.Children)
        {
            bool selected = (string)b.Tag == AmountBox.Text;
            b.Background = selected ? (Brush)FindResource("RedBrush") : (Brush)FindResource("CardBrush");
            b.Foreground = selected ? Brushes.White : (Brush)FindResource("TextBrush");
            b.BorderBrush = selected ? (Brush)FindResource("RedBrush") : (Brush)FindResource("LineBrush");
        }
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
                $"Kunde inte spara sluttiden i {AppPaths.StateFile}.\n\n{ex.Message}\n\n" +
                "Kontrollera att installationen är gjord (installera.ps1) så att filen finns och har rätt behörighet.",
                "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        Refresh();
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        RefreshConfig();
        if (_configError is not null)
        {
            MessageBox.Show(this, _configError, "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (ReadAmount() is not int n) return;

        if (_timer.Budget is { } budget)
        {
            if (Ask($"Ge {Units.Count(n)} extra idag")) Run(() => budget.GiveExtra(n));
            return;
        }

        bool idle = _timer.State.Status == TimerStatus.Idle;
        if (!Ask(idle ? $"Starta timern på {Units.Count(n)}" : $"Ändra tiden till {Units.Count(n)}")) return;
        Run(() =>
        {
            if (idle) _timer.Start(Units.FromAmount(n));
            else _timer.SetRemaining(Units.FromAmount(n));
        });
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.Budget is { } budget)
        {
            bool paused = budget.Data.Paused;
            if (Ask(paused ? "Fortsätta räkna tiden" : "Pausa räkningen (t.ex. för skolarbete)")) Run(() => budget.SetPaused(!paused));
            return;
        }
        if (_timer.State.Status == TimerStatus.Paused)
        {
            if (Ask("Fortsätta timern")) Run(_timer.Resume);
        }
        else if (_timer.State.Status == TimerStatus.Running)
        {
            if (Ask("Pausa timern")) Run(_timer.Pause);
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_timer.Budget is { } budget)
        {
            if (Ask("Låsa datorn nu")) Run(budget.LockNow);
            return;
        }
        if (Ask("Stoppa timern")) Run(_timer.Stop);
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
