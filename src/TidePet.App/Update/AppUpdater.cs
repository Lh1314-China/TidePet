using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TidePet.Update;

/// <summary>更新检查结果状态。</summary>
internal enum UpdateStatus
{
    /// <summary>已是最新版本。</summary>
    UpToDate,

    /// <summary>有新版本可用。</summary>
    Available,

    /// <summary>检查失败（无网络、仓库未配置、域名被拒等）。</summary>
    Failed,
}

/// <summary>一次更新检查的结果。</summary>
internal sealed class UpdateCheckResult
{
    internal UpdateStatus Status { get; init; }

    internal string Message { get; init; } = string.Empty;

    internal string Version { get; init; } = string.Empty;

    internal string AssetName { get; init; } = string.Empty;

    internal string AssetUrl { get; init; } = string.Empty;

    internal string ChecksumsUrl { get; init; } = string.Empty;
}

/// <summary>
/// 更新器（方案 §J1）：只在用户手动点击"检查更新"时联网；
/// 解析 Releases 页重定向（不调用 API），仅允许 github.com / objects.githubusercontent.com；
/// 下载后按 checksums.txt 校验 SHA-256，校验失败即拒绝更新。
/// </summary>
internal sealed class AppUpdater
{
    /// <summary>仓库所有者占位常量（CI 可注入）。</summary>
    internal const string OwnerPlaceholder = "OWNER";

    internal const string RepositoryPlaceholder = "TidePet";

    /// <summary>编译期注入的 owner/repo（CI 或建仓时改 csproj 一处即可；缺失时回退占位）。</summary>
    private static readonly string InjectedRepository = ResolveInjectedRepository();

    /// <summary>默认仓库所有者（App 构造更新器时使用）。</summary>
    internal static string DefaultOwner => SplitOwner(InjectedRepository);

    /// <summary>默认仓库名。</summary>
    internal static string DefaultRepository => SplitRepository(InjectedRepository);

    private static string ResolveInjectedRepository()
    {
        try
        {
            foreach (System.Reflection.AssemblyMetadataAttribute attribute in
                     typeof(AppUpdater).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>())
            {
                if (string.Equals(attribute.Key, "TidePetRepository", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(attribute.Value))
                {
                    return attribute.Value.Trim();
                }
            }
        }
        catch (Exception)
        {
            // 忽略：回退占位常量。
        }

        return OwnerPlaceholder + "/" + RepositoryPlaceholder;
    }

    private static string SplitOwner(string value)
    {
        int slash = value.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 ? value[..slash] : OwnerPlaceholder;
    }

    private static string SplitRepository(string value)
    {
        int slash = value.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < value.Length - 1 ? value[(slash + 1)..] : RepositoryPlaceholder;
    }

    private const int MaxRedirects = 5;

    private static readonly HashSet<string> AllowedHosts =
        new(StringComparer.OrdinalIgnoreCase) { "github.com", "objects.githubusercontent.com" };

    internal AppUpdater(string owner, string repository)
    {
        Owner = string.IsNullOrWhiteSpace(owner) ? OwnerPlaceholder : owner;
        Repository = string.IsNullOrWhiteSpace(repository) ? RepositoryPlaceholder : repository;
    }

    internal string Owner { get; }

    internal string Repository { get; }

    /// <summary>检查是否有新版本（不下载）。</summary>
    internal async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken token)
    {
        if (Owner == OwnerPlaceholder)
        {
            return new UpdateCheckResult
            {
                Status = UpdateStatus.Failed,
                Message = $"仓库尚未配置：请把 owner 占位值 {OwnerPlaceholder} 改成自己的 GitHub 账号（或由 CI 注入）。",
            };
        }

        try
        {
            using HttpClient client = CreateClient();
            using HttpResponseMessage response = await SendAsync(
                client,
                $"https://github.com/{Owner}/{Repository}/releases/latest",
                token).ConfigureAwait(false);

            string? tag = ExtractTag(response.Headers.Location?.ToString());
            if (tag is null)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateStatus.Failed,
                    Message = "没有找到 Releases 页面（仓库或发布页可能尚未创建）。",
                };
            }

            string version = tag.TrimStart('v', 'V');
            if (!Version.TryParse(version, out Version? remote) || remote is null)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateStatus.Failed,
                    Message = $"无法解析版本号：{tag}",
                };
            }

            if (remote <= currentVersion)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateStatus.UpToDate,
                    Message = $"已是最新版本（v{currentVersion}）。",
                    Version = version,
                };
            }

            string assetName = $"TidePet-{version}-win-x64.zip";
            return new UpdateCheckResult
            {
                Status = UpdateStatus.Available,
                Message = $"发现新版本 v{version}（当前 v{currentVersion}）。",
                Version = version,
                AssetName = assetName,
                AssetUrl = $"https://github.com/{Owner}/{Repository}/releases/download/{tag}/{assetName}",
                ChecksumsUrl = $"https://github.com/{Owner}/{Repository}/releases/download/{tag}/checksums.txt",
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            return new UpdateCheckResult
            {
                Status = UpdateStatus.Failed,
                Message = $"检查更新失败：{ex.Message}",
            };
        }
    }

    /// <summary>下载更新包并校验 SHA-256；校验不通过时抛异常（拒绝更新），返回本地包路径。</summary>
    internal async Task<string> DownloadAsync(UpdateCheckResult result, string destinationDirectory, CancellationToken token)
    {
        Directory.CreateDirectory(destinationDirectory);
        string target = Path.Combine(destinationDirectory, result.AssetName);

        using HttpClient client = CreateClient();

        using HttpResponseMessage asset = await SendAsync(client, result.AssetUrl, token).ConfigureAwait(false);
        byte[] payload = await asset.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        await File.WriteAllBytesAsync(target, payload, token).ConfigureAwait(false);

        using HttpResponseMessage checksumsResponse = await SendAsync(client, result.ChecksumsUrl, token).ConfigureAwait(false);
        string checksums = await checksumsResponse.Content.ReadAsStringAsync(token).ConfigureAwait(false);

        string? expected = ExtractChecksum(checksums, result.AssetName);
        if (expected is null)
        {
            throw new InvalidOperationException("checksums.txt 中没有该更新包的 SHA-256，已拒绝更新。");
        }

        string actual = ComputeSha256(target);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(target);
            throw new InvalidOperationException("更新包 SHA-256 校验失败，已拒绝更新。");
        }

        return target;
    }

    /// <summary>写一个替换脚本：等主程序退出后解压覆盖，再启动新版本（自替换重启）。</summary>
    internal static void LaunchReplacement(string archivePath, string installDirectory, string executablePath)
    {
        string scriptDirectory = Path.GetDirectoryName(archivePath) ?? installDirectory;
        string scriptPath = Path.Combine(scriptDirectory, "apply-update.cmd");

        string script = string.Join(
            Environment.NewLine,
            "@echo off",
            "chcp 65001 > nul",
            "ping -n 4 127.0.0.1 > nul",
            $"powershell -NoProfile -Command \"Expand-Archive -LiteralPath '{archivePath}' -DestinationPath '{installDirectory}' -Force\"",
            $"start \"\" \"{executablePath}\"",
            $"del /f /q \"{scriptPath}\"");

        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        _ = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
    }

    internal static string ComputeSha256(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static string? ExtractChecksum(string checksums, string assetName)
    {
        foreach (string rawLine in checksums.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int splitIndex = line.IndexOf("  ", StringComparison.Ordinal);
            if (splitIndex <= 0)
            {
                splitIndex = line.IndexOf(' ');
            }

            if (splitIndex <= 0)
            {
                continue;
            }

            string hash = line[..splitIndex].Trim();
            string name = line[(splitIndex + 1)..].Trim().TrimStart('*').Trim();
            if (hash.Length != 64 || !name.Equals(assetName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return hash;
        }

        return null;
    }

    private static HttpClient CreateClient()
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };

        HttpClient client = new(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TidePet-Updater");
        return client;
    }

    /// <summary>手动跟随重定向，并对每一跳校验域名白名单（方案 §J1）。</summary>
    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, CancellationToken token)
    {
        string current = url;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            Uri uri = new(current, UriKind.Absolute);
            if (!AllowedHosts.Contains(uri.Host))
            {
                throw new InvalidOperationException($"已拒绝非白名单域名：{uri.Host}");
            }

            HttpResponseMessage response = await client.GetAsync(uri, token).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (code is not (301 or 302 or 303 or 307 or 308))
            {
                return response;
            }

            string? next = response.Headers.Location?.ToString();
            response.Dispose();
            if (next is null)
            {
                throw new InvalidOperationException("重定向缺少 Location 头。");
            }

            current = new Uri(uri, next).ToString();
        }

        throw new InvalidOperationException("重定向次数过多，已停止。");
    }

    private static string? ExtractTag(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            return null;
        }

        const string marker = "/releases/tag/";
        int index = location.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        string tag = location[(index + marker.Length)..];
        int cut = tag.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            tag = tag[..cut];
        }

        return tag.Length == 0 ? null : tag;
    }
}
