using System.Windows;
using System.Windows.Media;

namespace Kalibr.App.Controls;

/// <summary>График истории показаний: линия и лёгкая заливка под ней. Пропуски (null) разрывают линию.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double?>), typeof(Sparkline), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(Sparkline), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty =
        DependencyProperty.Register(nameof(Capacity), typeof(int), typeof(Sparkline), new FrameworkPropertyMetadata(120, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty =
        DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double?>? Values
    {
        get => (IReadOnlyList<double?>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>Верх шкалы; NaN — по наибольшему значению.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>Сколько точек помещается по ширине (история заполняется справа налево).</summary>
    public int Capacity
    {
        get => (int)GetValue(CapacityProperty);
        set => SetValue(CapacityProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        IReadOnlyList<double?>? values = Values;
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 2)
        {
            return;
        }

        // Ось внизу на всю ширину: видно, где будет график, пока история не накопилась.
        Brush axisBrush = Stroke.CloneCurrentValue();
        axisBrush.Opacity = 0.18;
        axisBrush.Freeze();
        var axis = new Pen(axisBrush, 1);
        axis.Freeze();
        dc.DrawLine(axis, new Point(0, h - 0.5), new Point(w, h - 0.5));
        if (values == null || values.Count < 2)
        {
            return;
        }

        double max = double.IsNaN(Maximum) ? values.Max(v => v ?? 0) * 1.15 : Maximum;
        if (max <= 0)
        {
            max = 1;
        }

        double step = w / Math.Max(1, Capacity - 1);
        double x0 = w - (values.Count - 1) * step;
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (StreamGeometryContext lc = line.Open())
        using (StreamGeometryContext fc = fill.Open())
        {
            bool open = false;
            double firstX = 0;
            double lastX = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] is not double v)
                {
                    if (open)
                    {
                        fc.LineTo(new Point(lastX, h), false, false);
                        fc.LineTo(new Point(firstX, h), false, false);
                    }

                    open = false;
                    continue;
                }

                double x = x0 + i * step;
                double y = h - 1 - Math.Clamp(v / max, 0, 1) * (h - 2);
                var p = new Point(x, y);
                if (!open)
                {
                    lc.BeginFigure(p, false, false);
                    fc.BeginFigure(new Point(x, h), true, true);
                    fc.LineTo(p, false, false);
                    firstX = x;
                    open = true;
                }
                else
                {
                    lc.LineTo(p, true, true);
                    fc.LineTo(p, false, false);
                }

                lastX = x;
            }

            if (open)
            {
                fc.LineTo(new Point(lastX, h), false, false);
            }
        }

        line.Freeze();
        fill.Freeze();
        Brush fillBrush = Stroke.CloneCurrentValue();
        fillBrush.Opacity = 0.12;
        fillBrush.Freeze();
        var pen = new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(fillBrush, null, fill);
        dc.DrawGeometry(null, pen, line);
    }
}
