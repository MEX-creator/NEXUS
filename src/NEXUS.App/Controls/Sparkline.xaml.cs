using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace NEXUS.App.Controls;

/// <summary>
/// Minimal, dependency-free line chart. It plots the values it is given on a zero-based scale
/// and redraws on resize; it draws no gridlines or decoration so the data stays the focus.
/// </summary>
public sealed partial class Sparkline : UserControl
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values),
        typeof(IReadOnlyList<double>),
        typeof(Sparkline),
        new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke),
        typeof(Brush),
        typeof(Sparkline),
        new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum),
        typeof(double),
        typeof(Sparkline),
        new PropertyMetadata(0d, OnVisualPropertyChanged));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText),
        typeof(string),
        typeof(Sparkline),
        new PropertyMetadata("Collecting data…", OnVisualPropertyChanged));

    public Sparkline()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => Redraw();
    }

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>Fixed upper bound for the y axis; 0 selects the data maximum.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Sparkline sparkline)
        {
            sparkline.Redraw();
        }
    }

    private void Redraw()
    {
        PlotCanvas.Children.Clear();
        var values = Values;
        var width = ActualWidth;
        var height = ActualHeight;

        if (values is null || values.Count < 2 || width <= 4 || height <= 4)
        {
            EmptyLabel.Visibility = Visibility.Visible;
            EmptyLabel.Text = EmptyText;
            return;
        }

        EmptyLabel.Visibility = Visibility.Collapsed;

        var maximum = Maximum > 0 ? Maximum : Math.Max(values.Max(), 1);
        var stepX = width / (values.Count - 1);
        var points = new PointCollection();
        for (var i = 0; i < values.Count; i++)
        {
            var value = Math.Clamp(values[i], 0, maximum);
            var x = i * stepX;
            var y = height - (value / maximum * height);
            points.Add(new Point(x, y));
        }

        var strokeBrush = Stroke ?? (Brush)Application.Current.Resources["AccentBrush"];
        var fillBrush = (Brush)Application.Current.Resources["ChartFillBrush"];

        var area = new Polygon
        {
            Fill = fillBrush,
            Opacity = 0.85
        };

        foreach (var point in points)
        {
            area.Points.Add(point);
        }

        area.Points.Add(new Point(width, height));
        area.Points.Add(new Point(0, height));
        PlotCanvas.Children.Add(area);

        PlotCanvas.Children.Add(new Polyline
        {
            Points = points,
            Stroke = strokeBrush,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        });
    }
}
