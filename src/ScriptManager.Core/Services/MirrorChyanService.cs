using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Resolves the latest version and download link of a resource published on MirrorChyan
/// (https://mirrorchyan.com). A valid CDK is required for the response to include a download URL.
/// </summary>
public sealed partial class MirrorChyanService : IDisposable
{
    public const string ApiBaseUrl = "https://mirrorchyan.com/api/resources";
    private const string ClientUserAgent = "OK-Manager";

    /// <summary>
    /// Maximum age for reusing a Mirror酱 download URL without re-querying. Mirror酱 temporary
    /// download links expire quickly (around 10 minutes) and return HTTP 404 once expired.
    /// </summary>
    public static readonly TimeSpan DownloadUrlFreshness = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly Func<string?> _cdkProvider;

    public MirrorChyanService(Func<string?> cdkProvider, HttpClient? httpClient = null)
    {
        _cdkProvider = cdkProvider;
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient(UpdateProxy.Shared.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(ClientUserAgent, "1.0"));
            _ownsHttpClient = true;
        }
    }

    public bool HasCdk => !string.IsNullOrWhiteSpace(_cdkProvider()?.Trim());

    public Task<MirrorChyanLatestResult> CheckLatestResourceAsync(
        DownloadSource source,
        string? currentVersion = null,
        CancellationToken cancellationToken = default)
        => CheckLatestResourceWithCdkAsync(source, _cdkProvider()?.Trim(), currentVersion, cancellationToken);

    public Task<MirrorChyanLatestResult> CheckLatestResourceWithCdkAsync(
        DownloadSource source,
        string? cdk,
        string? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(source.ResourceId))
            throw new InvalidOperationException("MirrorChyan source requires 'source.resourceId'.");

        cdk = cdk?.Trim();
        if (string.IsNullOrWhiteSpace(cdk))
        {
            throw new InvalidOperationException("未设置 Mirror酱 CDK，请在「设置」页填写。");
        }

        return QueryAsync(source, cdk, currentVersion, cancellationToken);
    }

    // A query with a CDK issues a download URL and counts against the daily quota.
    internal Task<MirrorChyanLatestResult> CheckVersionAsync(
        DownloadSource source, string? currentVersion, CancellationToken cancellationToken)
        => QueryAsync(source, "", currentVersion, cancellationToken);

    private async Task<MirrorChyanLatestResult> QueryAsync(
        DownloadSource source, string cdk, string? currentVersion, CancellationToken cancellationToken)
    {
        var url = BuildLatestUrl(source, cdk, currentVersion);
        using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        LatestResponseDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<LatestResponseDto>(body);
        }
        catch (JsonException)
        {
            throw new HttpRequestException(
                $"Mirror酱 返回了无法解析的响应（HTTP {(int)response.StatusCode}）。");
        }

        if (dto is null)
            throw new HttpRequestException($"Mirror酱 返回空响应（HTTP {(int)response.StatusCode}）。");

        if (dto.Code != 0)
            throw new InvalidOperationException(DescribeError(dto.Code, dto.Msg));

        var data = dto.Data ?? throw new InvalidOperationException("Mirror酱 响应中缺少 data 字段。");
        return new MirrorChyanLatestResult
        {
            VersionName = data.VersionName,
            Version = GitHubReleaseService.NormalizeVersion(data.VersionName),
            Url = string.IsNullOrWhiteSpace(data.Url) ? null : data.Url,
            Sha256 = string.IsNullOrWhiteSpace(data.Sha256) ? null : data.Sha256,
            Channel = data.Channel,
            FileSize = data.FileSize ?? 0,
            ReleaseNote = data.ReleaseNote,
            IsIncremental = string.Equals(data.UpdateType, "incremental", StringComparison.OrdinalIgnoreCase)
        };
    }

    public async Task<ReleaseInfo> CheckLatestReleaseAsync(
        ScriptManifest manifest,
        string? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        var source = manifest.Source;
        var data = await CheckLatestResourceAsync(source, currentVersion, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(data.Url))
        {
            throw new InvalidOperationException(
                "Mirror酱 未返回下载地址，请确认 CDK 有效且属于该资源。");
        }

        var ext = string.IsNullOrWhiteSpace(source.PackageExtension) ? ".7z" : source.PackageExtension.Trim();
        if (!ext.StartsWith('.')) ext = "." + ext;

        return new ReleaseInfo
        {
            TagName = data.VersionName,
            Version = data.Version,
            Name = data.VersionName,
            PublishedAt = null,
            HtmlUrl = manifest.HomepageUrl,
            AssetName = $"{SanitizeFileName(source.ResourceId!)}-{SanitizeFileName(data.VersionName)}{ext}",
            AssetDownloadUrl = data.Url,
            AssetSizeBytes = data.FileSize,
            IsPrerelease = !string.Equals(data.Channel, "stable", StringComparison.OrdinalIgnoreCase),
            Sha256 = data.Sha256,
            IsIncremental = data.IsIncremental,
            FetchedAtUtc = DateTimeOffset.UtcNow
        };
    }

    /// <summary>HTTP status codes returned when a temporary Mirror酱 download URL has expired or been revoked.</summary>
    public static bool IsExpiredDownloadStatus(HttpStatusCode? statusCode)
        => statusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Gone;

    /// <summary>Redacts Mirror酱 CDK query values and temporary download tokens before logging.</summary>
    public static string SanitizeLogMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        var sanitized = CdkQueryParamRegex().Replace(message, "$1[REDACTED]");
        return DownloadTokenRegex().Replace(sanitized, "$1[REDACTED]");
    }

    [GeneratedRegex(@"(?i)(\bcdk=)[^&\s""'\)\]]+")]
    private static partial Regex CdkQueryParamRegex();

    [GeneratedRegex(@"(?i)(/api/resources/download/)[^\s""'?#\)\]]+")]
    private static partial Regex DownloadTokenRegex();

    public static string BuildLatestUrl(DownloadSource source, string cdk, string? currentVersion)
    {
        var query = new List<string>
        {
            "cdk=" + Uri.EscapeDataString(cdk),
            "user_agent=" + Uri.EscapeDataString(ClientUserAgent)
        };

        if (!string.IsNullOrWhiteSpace(source.Channel))
            query.Add("channel=" + Uri.EscapeDataString(source.Channel.Trim()));
        if (!string.IsNullOrWhiteSpace(source.Os))
            query.Add("os=" + Uri.EscapeDataString(source.Os.Trim()));
        if (!string.IsNullOrWhiteSpace(source.Arch))
            query.Add("arch=" + Uri.EscapeDataString(source.Arch.Trim()));
        if (!string.IsNullOrWhiteSpace(currentVersion))
            query.Add("current_version=" + Uri.EscapeDataString(currentVersion.Trim()));

        return $"{ApiBaseUrl}/{Uri.EscapeDataString(source.ResourceId!.Trim())}/latest?{string.Join('&', query)}";
    }

    public static string DescribeError(int code, string? msg) => code switch
    {
        1001 => $"Mirror酱 请求参数错误: {msg}",
        7001 => "Mirror酱 CDK 已过期，请续费或更换 CDK。",
        7002 => "Mirror酱 CDK 无效，请检查 CDK 是否填写正确。",
        7003 => "Mirror酱 CDK 今日下载次数已达上限，请明天再试。",
        7004 => "Mirror酱 CDK 类型与该资源不匹配。",
        7005 => "Mirror酱 CDK 已被封禁。",
        8001 => "Mirror酱 未找到该资源（请检查资源 ID、系统或架构参数）。",
        8002 => "Mirror酱 系统参数无效。",
        8003 => "Mirror酱 架构参数无效。",
        8004 => "Mirror酱 更新通道参数无效。",
        _ => $"Mirror酱 返回错误 {code}: {msg}"
    };

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(value.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
    }

    private sealed class LatestResponseDto
    {
        [JsonPropertyName("code")] public int Code { get; set; }
        [JsonPropertyName("msg")] public string? Msg { get; set; }
        [JsonPropertyName("data")] public LatestDataDto? Data { get; set; }
    }

    private sealed class LatestDataDto
    {
        [JsonPropertyName("version_name")] public string VersionName { get; set; } = string.Empty;
        [JsonPropertyName("version_number")] public long VersionNumber { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("channel")] public string? Channel { get; set; }
        [JsonPropertyName("filesize")] public long? FileSize { get; set; }
        [JsonPropertyName("release_note")] public string? ReleaseNote { get; set; }
        [JsonPropertyName("update_type")] public string? UpdateType { get; set; }
    }
}

public sealed class MirrorChyanLatestResult
{
    public string VersionName { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string? Url { get; init; }
    public string? Sha256 { get; init; }
    public string? Channel { get; init; }
    public long FileSize { get; init; }
    public string? ReleaseNote { get; init; }

    /// <summary>MirrorChyan sent an incremental package (update_type "incremental") for the given current_version.</summary>
    public bool IsIncremental { get; init; }
}
