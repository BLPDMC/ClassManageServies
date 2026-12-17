using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ClassManageServies.Controls;

/// <summary>
/// 轻量矢量图标控件：按 24×24 坐标系用前景色描边绘制几何图形，
/// 前景色继承自父控件 Foreground，不依赖字体图标或图片资源。
/// </summary>
public sealed class Icon : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(Icon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(Icon), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(1.6, FrameworkPropertyMetadataOptions.AffectsRender));

    public Icon()
    {
        IsHitTestVisible = false;
        if (double.IsNaN(Width)) Width = 16;
        if (double.IsNaN(Height)) Height = 16;
    }

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsNaN(Width) ? 16 : Width;
        var h = double.IsNaN(Height) ? 16 : Height;
        return new Size(w, h);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var geo = Data;
        if (geo is null) return;
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double scale = Math.Min(w, h) / 24.0;
        var pen = new Pen(Foreground ?? Brushes.Gray, Thickness / scale * 0.72)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(null, pen, geo);
        dc.Pop();
    }
}
