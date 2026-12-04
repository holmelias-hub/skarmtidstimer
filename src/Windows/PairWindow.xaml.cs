using System.Windows;
using System.Windows.Input;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>Skarmtidstimer.exe --koppla: kopplar datorn till ett barn i telefonappen.</summary>
public partial class PairWindow : Window
{
    private readonly List<string> _accounts;

    internal PairWindow(List<string> accounts)
    {
        _accounts = accounts;
        InitializeComponent();
        NameBox.Text = Environment.MachineName;
        AccountsText.Text = accounts.Count > 0
            ? $"Dagsgränsen gäller {accounts.Count} valda Windows-konton."
            : "Dagsgränsen gäller alla Windows-konton utan administratörsrätt.";
        Loaded += (_, _) => CodeBox.Focus();
    }

    private void CodeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Pair_Click(sender, e);
    }

    private async void Pair_Click(object sender, RoutedEventArgs e)
    {
        if (CodeBox.Text.Trim().Length < 4) { MessageText.Text = "Skriv in koden från telefonen."; return; }
        PairButton.IsEnabled = false;
        MessageText.Text = "Kopplar …";
        string? error = await Pairing.PairAsync(CodeBox.Text, NameBox.Text, _accounts);
        if (error is null)
        {
            var dev = DeviceConfig.Load();
            MessageBox.Show(this, $"Klart! Datorn är kopplad till {dev?.ChildName}.\n\nBarnet behöver logga ut och in igen (eller starta om datorn).",
                "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            return;
        }
        MessageText.Text = error;
        PairButton.IsEnabled = true;
    }
}

internal static class Pairing
{
    /// <summary>Returnerar null om det gick bra, annars ett felmeddelande.</summary>
    public static async Task<string?> PairAsync(string code, string name, List<string> accounts)
    {
        var old = DeviceConfig.Load();
        string url = old?.Url ?? Environment.GetEnvironmentVariable("SKARMTIDSTIMER_API_URL") ?? "";
        string key = old?.Key ?? "";
        var dev = new DeviceConfig
        {
            Url = string.IsNullOrWhiteSpace(url) ? null : url,
            Key = string.IsNullOrWhiteSpace(key) ? null : key,
            Accounts = accounts.Count > 0 ? accounts : old?.Accounts ?? new List<string>(),
        };
        try
        {
            var (id, token, child) = await SyncClient.PairAsync(dev.ApiUrl, dev.ApiKey, code, name);
            dev.DeviceId = id;
            dev.Token = token;
            dev.ChildName = child;
            dev.Save();
            StateStore.EnsureInitialized();
            Log.Write($"Datorn kopplad till {child} (enhet {id}).");
            return null;
        }
        catch (ApiException ex)
        {
            Log.Write("Koppling misslyckades: " + ex.Message);
            return ex.Message.Contains("Koden", StringComparison.Ordinal)
                ? "Koden är fel eller har gått ut. Skapa en ny kod i telefonen."
                : "Kunde inte koppla: " + ex.Message;
        }
        catch (UnauthorizedAccessException)
        {
            return "Saknar behörighet att skriva i " + AppPaths.DataDir + ". Kör som administratör.";
        }
        catch (Exception ex)
        {
            Log.Write("Koppling misslyckades: " + ex);
            return "Ingen kontakt med servern. Kontrollera internetanslutningen. (" + ex.Message + ")";
        }
    }
}
