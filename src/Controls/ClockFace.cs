using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Skarmtidstimer.Controls;

/// <summary>
/// Vit urtavla med minutmarkeringar och en röd cirkelsektor som visar tiden kvar.
/// Sektorn går från kl. 12 moturs; när tiden går flyttas kanten medurs mot noll,
/// så att barnen kan se tiden utan att läsa siffror. Hela tavlan = 60 minuter.
/// </summary>
public sealed class ClockFace : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(ClockFace),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowNumbersProperty = DependencyProperty.Register(
        nameof(ShowNumbers), typeof(bool), typeof(ClockFace),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0..1, andel av urtavlan som är röd.</summary>
    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    public bool ShowNumbers
    {
        get => (bool)GetValue(ShowNumbersProperty);
        set => SetValue(ShowNumbersProperty, value);
    }

    private static readonly Brush Red = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0x48, 0x3E)));
    private static readonly Brush FaceBrush = Brushes.White;
    private static readonly Brush RimBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)));
    private static readonly Brush TickBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x3C)));
    private static readonly Brush NumberBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    protected override Size MeasureOverride(Size available)
    {
        double w = double.IsInfinity(available.Width) ? 200 : available.Width;
        double h = double.IsInfinity(available.Height) ? 200 : available.Height;
        double s = Math.Min(w, h);
        return new Size(s, s);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 4) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = size / 2 - 1;

        // Mjuk skugga, mörk kant och vit tavla.
        dc.DrawEllipse(Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0, 0, 0))), null, new Point(c.X, c.Y + size * 0.012), r, r);
        double rim = Math.Max(size * 0.035, 2);
        dc.DrawEllipse(RimBrush, null, c, r, r);
        double face = r - rim;
        dc.DrawEllipse(FaceBrush, null, c, face, face);

        bool numbers = ShowNumbers && size >= 160;
        double tickOuter = face * 0.96;
        double longInner = face * (numbers ? 0.78 : 0.82);
        double shortInner = face * (numbers ? 0.83 : 0.89);
        double sectorR = face * (numbers ? 0.74 : 0.78);

        // Röd sektor.
        double f = Math.Clamp(Fraction, 0, 1);
        if (f >= 0.9999)
        {
            dc.DrawEllipse(Red, null, c, sectorR, sectorR);
        }
        else if (f > 0.0005)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(c, true, true);
                g.LineTo(PointAt(c, sectorR, 360 - f * 360), false, true);
                g.ArcTo(PointAt(c, sectorR, 0), new Size(sectorR, sectorR), 0, f > 0.5, SweepDirection.Clockwise, false, true);
            }
            geo.Freeze();
            dc.DrawGeometry(Red, null, geo);
        }

        // Minutmarkeringar (60 st, var femte längre).
        var longPen = new Pen(TickBrush, Math.Max(size * 0.014, 1.5)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var shortPen = new Pen(TickBrush, Math.Max(size * 0.006, 1)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        longPen.Freeze();
        shortPen.Freeze();
        for (int i = 0; i < 60; i++)
        {
            bool isLong = i % 5 == 0;
            if (!isLong && size < 70) continue;
            double a = i * 6;
            dc.DrawLine(isLong ? longPen : shortPen, PointAt(c, isLong ? longInner : shortInner, a), PointAt(c, tickOuter, a));
        }

        // Siffror: minuter kvar räknas moturs från kl. 12 (0, 5, 10 … 55).
        if (numbers)
        {
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            double numberR = face * 0.62;
            for (int m = 0; m < 60; m += 5)
            {
                var ft = new FormattedText(m.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, typeface, size * 0.055, NumberBrush, dpi);
                var p = PointAt(c, numberR, (360 - m * 6) % 360);
                // Rita siffran med vit "gloria" så att den syns även ovanpå den röda sektorn.
                var halo = ft.BuildGeometry(new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
                dc.DrawGeometry(null, new Pen(Brushes.White, size * 0.012), halo);
                dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
            }
        }

        // Mittknopp.
        dc.DrawEllipse(RimBrush, null, c, face * 0.08, face * 0.08);
        dc.DrawEllipse(Freeze(new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x6A))), null, c, face * 0.04, face * 0.04);
    }

    /// <summary>Punkt på radien r, vinkel i grader medurs från kl. 12.</summary>
    private static Point PointAt(Point c, double r, double degrees)
    {
        double rad = degrees * Math.PI / 180;
        return new Point(c.X + r * Math.Sin(rad), c.Y - r * Math.Cos(rad));
    }
}
