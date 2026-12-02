using System.Windows;
using System.Windows.Input;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>Skarmtidstimer.exe --set-password: skapar config.json med en saltad PBKDF2-hash.</summary>
public partial class SetPasswordWindow : Window
{
    private const int MinLength = 6;

    public SetPasswordWindow()
    {
        InitializeComponent();
        InfoText.Text = $"Lösenordet sparas som en saltad hash (PBKDF2-SHA256) i {AppPaths.ConfigFile}. " +
                        $"Minst {MinLength} tecken. Välj något barnen inte kan gissa.";
        Loaded += (_, _) => Pw1.Focus();
    }

    private void Pw2_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Save_Click(sender, e);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Pw1.Password.Length < MinLength) { MessageText.Text = $"Lösenordet måste ha minst {MinLength} tecken."; return; }
        if (Pw1.Password != Pw2.Password) { MessageText.Text = "Lösenorden är inte lika."; return; }

        SaveButton.IsEnabled = false;
        MessageText.Text = "Sparar …";
        string pw = Pw1.Password;
        try
        {
            var cfg = await Task.Run(() => PasswordHasher.Create(pw));
            ConfigStore.Save(cfg);
            StateStore.EnsureInitialized();
            Log.Write("Nytt föräldralösenord sparat.");
            MessageBox.Show(this, "Lösenordet är sparat.", "Skärmtidstimer", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (UnauthorizedAccessException)
        {
            MessageText.Text = "Saknar behörighet att skriva i " + AppPaths.DataDir + ". Kör som administratör.";
            SaveButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            MessageText.Text = "Kunde inte spara: " + ex.Message;
            SaveButton.IsEnabled = true;
        }
    }
}
