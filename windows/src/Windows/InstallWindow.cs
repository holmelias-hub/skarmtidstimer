using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>Installationsguiden i Skarmtidstimer-Setup.exe: barnens konton, kod från telefonen, installera.</summary>
public sealed class InstallWindow : Window
{
    private readonly StackPanel _accounts = new();
    private readonly TextBlock _accountsInfo = Muted("Letar efter konton …");
    private readonly TextBox _code = new() { MaxLength = 12, CharacterCasing = CharacterCasing.Upper, Height = 54 };
    private readonly CheckBox _protected = new() { FontSize = 14, Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _install = new() { Margin = new Thickness(0, 18, 0, 0) };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, Height = 190, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 0),
    };
    private readonly TextBlock _status = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly List<CheckBox> _boxes = new();
    private bool _done;

    internal int ExitCode { get; private set; } = 1;

    public InstallWindow()
    {
        string? installed = SetupRunner.InstalledVersion;
        bool update = installed is not null;
        Title = update ? "Uppdatera Skärmtidstimer" : "Installera Skärmtidstimer";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "BgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/Skarmtidstimer.ico")); } catch { }

        var root = new StackPanel { Margin = new Thickness(28) };
        root.Children.Add(new TextBlock { Text = Title, FontSize = 26, FontWeight = FontWeights.SemiBold });
        root.Children.Add(Muted(update
            ? $"Installerad version: {installed}. Den här filen: {SetupRunner.ThisVersion}. Lösenord, koppling och inställningar behålls."
            : $"Version {SetupRunner.ThisVersion}. Programmet uppdaterar sig självt varje dag efter installationen."));

        var kids = Card("Barnens konton");
        ((StackPanel)kids.Child).Children.Add(Muted("Här stängs Aktivitetshanteraren av, och dagsgränsen från telefonen gäller bara de här kontona."
            + (update ? " Lämna tomt för att behålla som det är." : "")));
        ((StackPanel)kids.Child).Children.Add(_accountsInfo);
        ((StackPanel)kids.Child).Children.Add(_accounts);
        root.Children.Add(kids);

        var phone = Card("Koppla till telefonappen");
        var paired = DeviceConfig.Load();
        ((StackPanel)phone.Child).Children.Add(Muted(paired is not null
            ? $"Datorn är kopplad till {paired.ChildName}. Skriv en ny kod bara om du vill koppla om."
            : "Öppna appen i telefonen, välj barnet → Inställningar → Koppla en dator, och skriv koden här. Kan lämnas tomt."));
        _code.SetResourceReference(StyleProperty, "BigTextBox");
        _code.Margin = new Thickness(0, 10, 0, 0);
        ((StackPanel)phone.Child).Children.Add(_code);
        root.Children.Add(phone);

        _protected.Content = "Skyddat läge (Windows-tjänst som startar om programmet om det avslutas)";
        _protected.IsChecked = Service.TimerService.IsInstalled();
        root.Children.Add(_protected);

        _install.Content = update ? "Uppdatera" : "Installera";
        _install.SetResourceReference(StyleProperty, "PrimaryButton");
        _install.Click += async (_, _) => await InstallOrClose();
        root.Children.Add(_install);
        root.Children.Add(_status);
        root.Children.Add(_log);
        Content = root;

        Loaded += async (_, _) => await LoadAccounts(update);
    }

    private async Task LoadAccounts(bool update)
    {
        var names = await SetupRunner.ChildCandidatesAsync();
        _accountsInfo.Text = names.Count == 0
            ? "Inga vanliga konton hittades. Skapa barnets konto först (Inställningar → Konton → Familj och andra användare), och kör sedan installationen igen."
            : "";
        _accountsInfo.Visibility = names.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var n in names)
        {
            var cb = new CheckBox { Content = n, Tag = n, IsChecked = !update, FontSize = 17, Margin = new Thickness(0, 8, 0, 0) };
            _boxes.Add(cb);
            _accounts.Children.Add(cb);
        }
    }

    private async Task InstallOrClose()
    {
        if (_done) { Close(); return; }
        _install.IsEnabled = false;
        foreach (var cb in _boxes) cb.IsEnabled = false;
        _code.IsEnabled = false;
        _protected.IsEnabled = false;
        _log.Visibility = Visibility.Visible;
        _status.Text = "Installerar … Om du inte har valt föräldralösenord ännu öppnas ett fönster för det.";

        var children = _boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList();
        int code = await SetupRunner.InstallAsync(children, _code.Text, _protected.IsChecked == true,
            line => Dispatcher.BeginInvoke(() => { _log.AppendText(line + Environment.NewLine); _log.ScrollToEnd(); }));
        ExitCode = code;
        _done = true;
        _install.IsEnabled = true;
        _install.Content = "Stäng";
        _status.Text = code == 0
            ? "Klart! Barn som är inloggade behöver logga ut och in igen. Programmet uppdaterar sig självt från och med nu."
            : "Något gick fel – se texten nedan. Du kan köra installationen igen.";
        _status.SetResourceReference(ForegroundProperty, code == 0 ? "GreenBrush" : "ErrorTextBrush");
    }

    private static TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    private static Border Card(string heading)
    {
        var b = new Border { Margin = new Thickness(0, 16, 0, 0) };
        b.SetResourceReference(StyleProperty, "Card");
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeights.SemiBold });
        b.Child = p;
        return b;
    }
}
