using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TidePet.Content;

namespace TidePet.UI;

internal sealed record ClipVisual(ImageSource Source, int FrameWidth, int FrameHeight, int FrameCount);

/// <summary>
/// 帧条解码与驻留：首次进入某动画时解码 PNG，缓存 Bitmap，
/// 闲置 5 秒释放；PNG 直接内存解码，不落临时文件（方案 §C2）。
/// </summary>
internal sealed class ClipImageCache
{
    private readonly ClipResidency<ClipVisual> _residency = new(idleSeconds: 5);

    internal ClipVisual? Resolve(CharacterPack pack, string clipId)
    {
        if (pack.IsPlaceholder || pack.PackDirectory.Length == 0 || string.IsNullOrEmpty(clipId))
        {
            return null;
        }

        ClipDefinition? clip = pack.Clips.FirstOrDefault(c => string.Equals(c.Id, clipId, StringComparison.Ordinal));
        if (clip is null || clip.IsProcedural || clip.File.Length == 0)
        {
            return null;
        }

        string path = Path.Combine(pack.PackDirectory, clip.File.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return null;
        }

        double nowSeconds = Environment.TickCount64 / 1000d;
        try
        {
            return _residency.GetOrLoad(clipId, nowSeconds, () => LoadImage(path, clip));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            // 解码失败回退到占位绘制，不崩主循环。
            return null;
        }
    }

    internal void EvictIdle(string? keepClipId) =>
        _ = _residency.EvictIdle(Environment.TickCount64 / 1000d, keepClipId);

    private static ClipVisual LoadImage(string path, ClipDefinition clip)
    {
        BitmapImage image = new();
        image.BeginInit();
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        image.EndInit();
        image.Freeze();
        return new ClipVisual(image, clip.FrameWidth, clip.FrameHeight, clip.FrameCount);
    }
}
