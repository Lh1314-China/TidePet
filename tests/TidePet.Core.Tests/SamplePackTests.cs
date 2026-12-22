using System;
using System.IO;
using System.Linq;
using TidePet.Content;
using Xunit;

namespace TidePet.Core.Tests;

/// <summary>
/// 角色包接口的端到端校验：直接加载仓库内 tools/gen_sample_pack.py 生成的示例包（磁盘真实文件），
/// 验证"引擎 ⇄ 角色包"的契约（§4.1）在真实 JSON + 真实 PNG 上成立。
/// </summary>
public sealed class SamplePackTests
{
    [Fact]
    public void SamplePack_LoadsFromDisk_WithRequiredCategories()
    {
        string? root = FindRepositoryRoot();
        Assert.NotNull(root);

        string packDirectory = Path.Combine(root!, "characters", "sample_pack");
        if (!Directory.Exists(packDirectory))
        {
            // 示例包由 tools/gen_sample_pack.py 生成；未生成时不判定失败。
            return;
        }

        (CharacterPack? pack, _) = CharacterPackLoader.LoadFromDirectory(packDirectory);
        Assert.NotNull(pack);

        CharacterPack loaded = pack!;
        Assert.Equal("sample_pack", loaded.Id);
        Assert.Equal(160, loaded.StandingHeightPx);
        Assert.False(loaded.IsPlaceholder);

        Assert.NotNull(loaded.CrawlClip);
        Assert.True(loaded.GetByCategory(ClipCategory.Music).Count >= CharacterPackLoader.RequiredMusicClips);

        for (int tier = 1; tier <= CharacterPackLoader.RequiredToastClips; tier++)
        {
            Assert.NotNull(loaded.GetToast(tier));
        }

        foreach (int tier in Enumerable.Range(1, CharacterPackLoader.RequiredResultClips / 2))
        {
            Assert.NotNull(loaded.GetResult(tier, "good"));
            Assert.NotNull(loaded.GetResult(tier, "bad"));
        }

        foreach (ClipDefinition clip in loaded.Clips)
        {
            string clipPath = Path.Combine(packDirectory, clip.File.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(clipPath), $"缺少帧条文件：{clip.File}");

            int stripWidth = ReadPngWidth(clipPath);
            Assert.Equal(clip.FrameWidth * clip.Cols, stripWidth);
            Assert.Equal(clip.FrameCount, clip.Cols);
        }
    }

    private static int ReadPngWidth(string path)
    {
        using FileStream stream = File.OpenRead(path);
        byte[] header = new byte[24];
        int read = stream.Read(header, 0, header.Length);
        Assert.Equal(24, read);

        // PNG 签名 + IHDR 宽度（偏移 16 起 4 字节大端）。
        Assert.Equal(0x89, header[0]);
        Assert.Equal((byte)'P', header[1]);
        return (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
    }

    private static string? FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TidePet.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
