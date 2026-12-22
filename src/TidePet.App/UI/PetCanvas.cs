using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TidePet.Simulation;

namespace TidePet.UI;

/// <summary>
/// 绘制层（方案 §PetCanvas.cs）：精灵帧、旋转、镜像、压扁、底部裁切、亮度、透明度、眩晕星；
/// 无角色素材时用代码绘制占位团子。
/// </summary>
internal sealed class PetCanvas : FrameworkElement
{
    private PetRenderSnapshot _snapshot;
    private ImageSource? _source;
    private int _frameIndex;
    private int _frameWidth;
    private int _frameHeight;
    private int _frameCount;
    private bool _procedural = true;
    private ImageBrush? _frameBrush;
    private int _frameBrushIndex = -1;

    public PetCanvas()
    {
        // 帧条按缩放后绘制时统一用高质量重采样，避免每帧切换属性触发重绘。
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    /// <summary>1 物理像素 = 多少 DIP（= 1/DPI 缩放，200% 时为 0.5）。快照尺寸是物理像素，绘制前先换算。</summary>
    internal double DipPerPixel { get; set; } = 1.0;

    /// <summary>锚点（底边中心）在窗口内的位置（DIP）。由 PetWindow 按旋转后包围盒定位后写入，默认窗口底边中心。</summary>
    internal double AnchorDipX { get; set; } = double.NaN;

    internal double AnchorDipY { get; set; } = double.NaN;

    internal void UpdateSnapshot(PetRenderSnapshot snapshot)
    {
        _snapshot = snapshot;
        _frameIndex = snapshot.FrameIndex;
        InvalidateVisual();
    }

    internal void SetFrame(ImageSource? source, int frameWidth, int frameHeight, int frameCount, bool procedural)
    {
        _source = source;
        _frameWidth = frameWidth;
        _frameHeight = frameHeight;
        _frameCount = frameCount;
        _procedural = procedural || source is null;
        _frameBrush = null;
        _frameBrushIndex = -1;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        drawingContext.PushOpacity(Math.Clamp(_snapshot.Opacity, 0.05, 1.0));

        double crop = Math.Clamp(_snapshot.BottomCropRatio, 0d, 0.6d);
        if (crop > 0.001)
        {
            drawingContext.PushClip(new RectangleGeometry(new Rect(0, 0, w, h * (1d - crop))));
        }

        // 锚点默认在窗口底边中心；旋转/竖向爬行时由 PetWindow 传入实际的锚点位置（旋转后包围盒定位）。
        double anchorX = double.IsNaN(AnchorDipX) ? w / 2 : AnchorDipX;
        double anchorY = double.IsNaN(AnchorDipY) ? h : AnchorDipY;
        TransformGroup transforms = new();
        transforms.Children.Add(new ScaleTransform(_snapshot.FlipHorizontal ? -1d : 1d, 1d, anchorX, anchorY));
        transforms.Children.Add(new ScaleTransform(
            Math.Max(0.1d, _snapshot.SquashX),
            Math.Max(0.1d, _snapshot.SquashY),
            anchorX,
            anchorY));
        transforms.Children.Add(new RotateTransform(_snapshot.RotationDeg, anchorX, anchorY));
        drawingContext.PushTransform(transforms);

        // 角色本体只占窗口中间一块：宽高取快照的物理像素 × DipPerPixel，水平居中、底边对齐窗口底（锚点=底边中心）。
        // 窗口四周留着 BoundsMarginPx 余量，供旋转、压扁和眩晕星溢出，不再把整块矩形容器都画成身体。
        double dipPerPx = DipPerPixel > 0d ? DipPerPixel : 1d;
        double bodyW = _snapshot.RenderWidth * dipPerPx;
        double bodyH = _snapshot.RenderHeight * dipPerPx;
        Rect body;
        if (bodyW <= 0d || bodyH <= 0d)
        {
            body = new Rect(0, 0, w, h);
        }
        else
        {
            body = new Rect(anchorX - (bodyW / 2d), anchorY - bodyH, bodyW, bodyH);
        }

        if (_procedural)
        {
            DrawPlaceholderBody(drawingContext, body);
        }
        else
        {
            DrawClipFrame(drawingContext, body);
        }

        drawingContext.Pop();

        if (crop > 0.001)
        {
            drawingContext.Pop();
        }

        if (_snapshot.DizzyIntensity > 0)
        {
            DrawDizzyStars(drawingContext, w, h);
        }

        drawingContext.Pop();
    }

    private void DrawPlaceholderBody(DrawingContext dc, Rect body)
    {
        double brightness = Math.Clamp(_snapshot.Brightness, 0.3d, 1.4d);
        Color bodyColor = ScaleColor(Color.FromRgb(0xFF, 0x9E, 0xC4), brightness);
        Color accentColor = ScaleColor(Color.FromRgb(0xFF, 0x7A, 0xA2), brightness);
        Color eyeColor = Color.FromRgb(0x22, 0x22, 0x2A);

        double ellipseHeight = body.Height * 0.9d;
        double ellipseWidth = body.Width * 0.86d;
        double centerX = body.X + (body.Width / 2d);
        double centerY = body.Bottom - (ellipseHeight / 2d);

        dc.DrawEllipse(
            new SolidColorBrush(bodyColor),
            null,
            new Point(centerX, centerY),
            ellipseWidth / 2d,
            ellipseHeight / 2d);

        // 腮红
        double blushRadius = Math.Max(2d, ellipseWidth * 0.06d);
        Point leftBlush = new(centerX - (ellipseWidth * 0.24d), centerY + (ellipseHeight * 0.2d));
        Point rightBlush = new(centerX + (ellipseWidth * 0.24d), centerY + (ellipseHeight * 0.2d));
        SolidColorBrush blush = new(accentColor);
        dc.DrawEllipse(blush, null, leftBlush, blushRadius, blushRadius);
        dc.DrawEllipse(blush, null, rightBlush, blushRadius, blushRadius);

        // 眼睛
        double eyeRadius = Math.Max(2d, ellipseWidth * 0.07d);
        double eyeOffset = ellipseWidth * 0.16d;
        double eyeY = centerY - (ellipseHeight * 0.08d);
        SolidColorBrush eye = new(eyeColor);
        dc.DrawEllipse(eye, null, new Point(centerX - eyeOffset, eyeY), eyeRadius, eyeRadius);
        dc.DrawEllipse(eye, null, new Point(centerX + eyeOffset, eyeY), eyeRadius, eyeRadius);
    }

    private void DrawClipFrame(DrawingContext dc, Rect body)
    {
        if (_source is null)
        {
            return;
        }

        int frameWidth = Math.Max(1, _frameWidth);
        int frameHeight = Math.Max(1, _frameHeight);
        int index = Math.Clamp(_frameIndex, 0, Math.Max(0, _frameCount - 1));
        Rect sourceRect = new(index * frameWidth, 0, frameWidth, frameHeight);

        double scale = Math.Min(body.Width / frameWidth, body.Height / frameHeight);
        double drawWidth = frameWidth * scale;
        double drawHeight = frameHeight * scale;
        double x = body.X + ((body.Width - drawWidth) / 2d);
        double y = body.Bottom - drawHeight;
        Rect dest = new(x, y, drawWidth, drawHeight);

        // 用带 Viewbox 的 ImageBrush 绘制当前帧：不每帧新建 CroppedBitmap（每帧新位图会让托管堆与解码缓冲持续膨胀），
        // 只在换帧时重建一次画刷。
        if (_frameBrush is null || _frameBrushIndex != index)
        {
            _frameBrush = new ImageBrush(_source)
            {
                Stretch = Stretch.Fill,
                Viewbox = sourceRect,
                ViewboxUnits = BrushMappingMode.Absolute,
            };
            _frameBrushIndex = index;
        }

        dc.DrawRectangle(_frameBrush, null, dest);

        double brightness = Math.Clamp(_snapshot.Brightness, 0.3d, 1.4d);
        if (Math.Abs(brightness - 1d) > 0.01d)
        {
            SolidColorBrush overlay = brightness > 1d
                ? new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((brightness - 1d) * 180d, 0d, 200d), 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb((byte)Math.Clamp((1d - brightness) * 180d, 0d, 200d), 0, 0, 0));
            ImageBrush mask = new(_source)
            {
                Stretch = Stretch.Fill,
                Viewbox = sourceRect,
                ViewboxUnits = BrushMappingMode.Absolute,
            };
            dc.PushOpacityMask(mask);
            dc.DrawRectangle(overlay, null, dest);
            dc.Pop();
        }
    }

    private void DrawDizzyStars(DrawingContext dc, double w, double h)
    {
        double phase = _snapshot.DizzyPhaseRad;
        double radius = Math.Max(12d, w * 0.2d);
        Point center = new(w / 2d, Math.Max(10d, h * 0.1d));
        SolidColorBrush starBrush = new(Color.FromRgb(0xFF, 0xD9, 0x66));

        for (int i = 0; i < 3; i++)
        {
            double angle = phase + (i * Math.PI * 2d / 3d);
            Point position = new(
                center.X + (Math.Cos(angle) * radius),
                center.Y + (Math.Sin(angle) * radius * 0.4d));
            DrawStar(dc, starBrush, position, Math.Max(2.5d, w * 0.04d));
        }
    }

    private static void DrawStar(DrawingContext dc, Brush brush, Point center, double size)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            for (int i = 0; i < 10; i++)
            {
                double angle = (-Math.PI / 2d) + (i * Math.PI / 5d);
                double r = i % 2 == 0 ? size : size * 0.42d;
                Point point = new(center.X + (Math.Cos(angle) * r), center.Y + (Math.Sin(angle) * r));
                if (i == 0)
                {
                    context.BeginFigure(point, isFilled: true, isClosed: true);
                }
                else
                {
                    context.LineTo(point, isStroked: false, isSmoothJoin: false);
                }
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    private static Color ScaleColor(Color color, double factor) => Color.FromRgb(
        (byte)Math.Clamp(color.R * factor, 0d, 255d),
        (byte)Math.Clamp(color.G * factor, 0d, 255d),
        (byte)Math.Clamp(color.B * factor, 0d, 255d));
}