using System.Windows;
using System.Windows.Threading;
using Skarmtidstimer.Core;

namespace Skarmtidstimer.Windows;

/// <summary>Vänlig förvarning 5 minuter före slut, visas i 10 sekunder.</summary>
public partial class WarningWindow : Window
{
    private readonly DispatcherTimer _close = new() { Interval = TimeSpan.FromSeconds(10) };

    public WarningWindow(double fraction)
    {
        InitializeComponent();
        Headline.Text = $"5 {Units.Plural} kvar –";
        Clock.Fraction = fraction;
        Title = $"5 {Units.Plural} kvar – dags att avsluta och spara!";
        _close.Tick += (_, _) => Close();
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Top + 30;
            _close.Start();
        };
        Closed += (_, _) => _close.Stop();
    }
}
