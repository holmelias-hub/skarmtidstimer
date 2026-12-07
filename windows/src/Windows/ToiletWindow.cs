using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>
/// Visas när barnet klickar på mini-timern: "Toabesök" pausar dagens tid i högst 5 minuter.
/// Efter 1 minut startar tiden igen så fort musen eller tangentbordet används.
/// </summary>
public sealed class ToiletWindow : Window
{
    private readonly BudgetTracker _budget;
    private bool _closing;

    internal ToiletWindow(BudgetTracker budget, Window near)
    {
        _budget = budget;
        Title = "Toabesök";
        Width = 330;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = near.Left;
        Top = near.Top;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "Toabesök", FontSize = 22, FontWeight = FontWeights.SemiBold });

        string? blocked = budget.ToiletBlocker();
        if (blocked is null)
        {
            root.Children.Add(Text($"Timern pausas i {Units.Count(5)}. Efter {Units.Count(1)} startar den igen när du rör musen eller tangentbordet."));
            root.Children.Add(Text(budget.ToiletsLeft == 1 ? "Det här är sista toabesöket i dag." : $"Du har {budget.ToiletsLeft} toabesök kvar i dag.", muted: true));
            var start = MakeButton("Pausa för toabesök", "PrimaryButton");
            System.Windows.Automation.AutomationProperties.SetAutomationId(start, "ToaStart");
            start.Click += (_, _) => Start();
            root.Children.Add(start);
            var cancel = MakeButton("Avbryt", "ChoiceButton");
            cancel.Click += (_, _) => Close();
            root.Children.Add(cancel);
        }
        else
        {
            Log.Write("Toabesök nekat: " + blocked);
            root.Children.Add(Text(blocked));
            var close = MakeButton("Stäng", "ChoiceButton");
            close.Click += (_, _) => Close();
            root.Children.Add(close);
        }

        var card = new Border { Margin = new Thickness(8), Child = root };
        card.SetResourceReference(StyleProperty, "Card");
        Content = card;

        // Placeras bredvid mini-timern, inom skärmen.
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = Math.Clamp(near.Left + near.Width - Width, wa.Left, Math.Max(wa.Left, wa.Right - Width));
            double above = near.Top - ActualHeight;
            Top = above >= wa.Top ? above : Math.Min(near.Top + near.Height, Math.Max(wa.Top, wa.Bottom - ActualHeight));
        };
        Closing += (_, _) => _closing = true;
        Deactivated += (_, _) => { if (!_closing) Close(); };
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
    }

    private void Start()
    {
        string? why = _budget.StartToilet();
        if (why is null) { Close(); return; }
        Log.Write("Toabesök nekat: " + why);
        var root = (StackPanel)((Border)Content).Child;
        root.Children.Insert(1, Text(why));
    }

    private static TextBlock Text(string s, bool muted = false)
    {
        var t = new TextBlock { Text = s, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        if (muted) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    private static Button MakeButton(string text, string style)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        b.SetResourceReference(StyleProperty, style);
        return b;
    }
}
