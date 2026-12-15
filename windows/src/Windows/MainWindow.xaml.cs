using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>
/// Föräldrafönstret: dagens tid för barnet, extra tid, paus och lås nu (allt kräver lösenordet).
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
        ChooseLabel.Text = $"Ge extra tid idag ({Units.Plural})";
        UnitText.Text = Units.Short;
        Title = $"Skärmtidstimer {Updater.Current}";
        if (_timer.Budget is { } b) Title += $" – {b.Device.ChildName}";
        else
        {
            ParentPanel.Visibility = Visibility.Collapsed;
            InfoPanel.Visibility = Visibility.Visible;
        }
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
            : b.Data.LocalUnlimited && !b.Expired ? $"{name}: fritt resten av dagen"
            : b.Expired ? $"{name}: tiden är slut för idag"
            : b.ToiletActive ? $"{name}: toabesök – {Units.Remaining(b.Remaining)} idag"
            : b.Data.Paused ? $"{name}: pausad – {Units.Remaining(b.Remaining)} idag"
            : $"{name}: {Units.Remaining(b.Remaining)} idag";
        SyncText.Text = b.SyncStatusText();
        SyncText.Visibility = Visibility.Visible;

        bool ok = _configError is null;
        ExtraButton.IsEnabled = ok;
        PauseButton.IsEnabled = ok && !b.Expired;
        PauseButton.Content = b.Data.Paused ? "Fortsätt räkna" : "Pausa räkningen";
        LockButton.IsEnabled = ok && !b.Expired;
    }

    // ---- Val av tid ----

    private int? ReadAmount()
    {
        if (int.TryParse(AmountBox.Text, out int n) && n >= Units.MinAmount && n <= Units.MaxAmount) return n;
        MessageBox.Show(this, $"Välj mellan {Units.MinAmount} och {Units.MaxAmount} {Units.Plural}.", "Skärmtidstimer",
            MessageBoxButton.OK, MessageBoxImage.Information);
        return null;
    }

    private void SetAmount(int n) => AmountBox.Text = Math.Clamp(n, Units.MinAmount, Units.MaxAmount).ToString();

    private void Quick_Click(object sender, RoutedEventArgs e) => SetAmount(int.Parse((string)((Button)sender).Tag));
    private void Minus_Click(object sender, RoutedEventArgs e) => SetAmount((int.TryParse(AmountBox.Text, out int n) ? n : 15) - 5);
    private void Plus_Click(object sender, RoutedEventArgs e) => SetAmount((int.TryParse(AmountBox.Text, out int n) ? n : 15) + 5);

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
                $"Kunde inte spara dagens tid i {BudgetStore.FilePath}.\n\n{ex.Message}\n\n" +
                "Kör Skarmtidstimer-Setup.exe igen så att filen finns och har rätt behörighet.",
                "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        Refresh();
    }

    private void Extra_Click(object sender, RoutedEventArgs e)
    {
        RefreshConfig();
        if (_configError is not null)
        {
            MessageBox.Show(this, _configError, "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (_timer.Budget is not { } budget || ReadAmount() is not int n) return;
        if (Ask($"Ge {Units.Count(n)} extra idag")) Run(() => budget.GiveExtra(n));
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
