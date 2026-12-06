using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MarukoBox.Models;

namespace MarukoBox.Services;

/// <summary>软件自身（MarukoBox）在 GitHub 上的最新 Release 信息。</summary>
/// <param name="SizeBytes">安装包资产字节数；GitHub 取自资产 size 字段，CN 源经 HEAD 探测
/// Content-Length 获得（Gitee API 实测不返回资产大小），探测失败记 0（调用方按未知处理）。</param>
/// <param name="ExpectedSha256">【C4 第二阶段】Release 正文内嵌的安装包期望哈希；null 表示无可用锚。</param>
public record AppReleaseInfo(string Tag, string Version, string DownloadUrl, long SizeBytes = 0,
    string? ExpectedSha256 = null);

/// <summary>
/// 下载进度快照（已下载字节数 / 总字节数）。
/// BytesTotal ≤ 0 表示服务器未返回 Content-Length（罕见，如 chunked 编码），
/// 此时调用方应退回「不定态进度条 + 仅显示已下载 MB」。
/// </summary>
public sealed record DownloadProgress(long BytesDone, long BytesTotal);

/// <summary>
/// 更新源。同时决定「软件自身更新」与「内置 ffmpeg 依赖更新」去哪里取：
/// <list type="bullet">
/// <item>GitHub：软件取 GitHub Releases，ffmpeg 取 jellyfin-ffmpeg 的 GitHub Releases。</item>
/// <item>CN：软件取 Gitee 镜像仓库，ffmpeg 取兰州大学开源社区镜像站（纯文件索引）。</item>
/// </list>
/// </summary>
public enum UpdateSource
{
    /// <summary>GitHub Releases（默认，海外，速度视网络）。</summary>
    GitHub,

    /// <summary>国内镜像：软件走 Gitee，ffmpeg 走兰州大学镜像站；任一端失败自动回退 GitHub。</summary>
    CN
}

/// <summary>
/// 从远端 jellyfin-ffmpeg release 拉到的完整信息（含资产、时间、是否 prerelease）。
/// 用于「专家」专列版本列表展示与按驱动兼容性过滤。
/// </summary>
public sealed record RemoteFfmpegRelease(
    string Tag,
    string AssetUrl,
    DateTimeOffset PublishedAt,
    long AssetSizeBytes,
    bool IsPrerelease);

/// <summary>
/// 按本机驱动兼容性筛选取的 ffmpeg 推荐升级目标。
/// 「驱动门槛」按 jellyfin-ffmpeg 8.x NVENC API 13.1 (驱动 ≥610) 的规则过滤；
/// 在剩余版本中取最高者；若全被拦截则 <see cref="Recommended"/> 为 false，
/// <see cref="BlockReason"/> 给出拦截原因（一般是「N 卡驱动过旧」）。
/// </summary>
public sealed record FfmpegRecommendation(
    bool Recommended,
    string? RecommendedTag = null,
    string? RecommendedDownloadUrl = null,
    string? BlockReason = null,
    long RecommendedSizeBytes = 0);

/// <summary>单条版本是否应被允许推送（NVENC API 门槛）。</summary>
public sealed record FfmpegUpdateOffer(bool Offer, string? BlockReason = null);

/// <summary>
/// 软件更新（MarukoBox 自身，仅 GitHub）与内置 ffmpeg 的检查更新。
/// jellyfin-ffmpeg 版本号形如 "7.1.1-5"（tag），资产名
/// jellyfin-ffmpeg_{tag}-portable_win64.zip。
/// </summary>
public interface IUpdateService
{
    /// <summary>当前软件版本（程序集版本，如 "1.3.0"）。</summary>
    string GetAppVersion();

    /// <summary>当前内置 ffmpeg 的版本（读取 ffmpeg\VERSION 标记；未内置返回空字符串）。</summary>
    string GetLocalVersion();

    /// <summary>
    /// 拉取 jellyfin-ffmpeg 全部 release（跳过 draft）的完整信息。
    /// 源由 <paramref name="source"/> 决定：CN 走国内镜像，失败自动回退 GitHub。
    /// 含 published_at、资产大小、是否 prerelease；供「专家」专列版本列表与
    /// <see cref="GetRecommendedFfmpegAsync"/> 复用，避免重复请求。
    /// </summary>
    Task<IReadOnlyList<RemoteFfmpegRelease>> GetAllFfmpegReleasesAsync(
        UpdateSource source = UpdateSource.GitHub, CancellationToken ct = default);

    /// <summary>
    /// 按本机 GPU 驱动兼容性过滤，并在剩余版本中取最高者作为 ffmpeg 升级推荐。
    /// 若所有候选都因驱动门槛被拒，则返回 <see cref="FfmpegRecommendation.Recommended"/>=false
    /// 并在 <see cref="FfmpegRecommendation.BlockReason"/> 给出首个拦截原因。
    /// </summary>
    Task<FfmpegRecommendation> GetRecommendedFfmpegAsync(GpuInfo gpu,
        UpdateSource source = UpdateSource.GitHub, CancellationToken ct = default);

    /// <summary>
    /// 判定单条目标版本是否应被允许推送（NVENC API 门槛）。
    /// 专家专列的版本列表里也用此方法给「兼容性」做软标注。
    /// </summary>
    FfmpegUpdateOffer ShouldOfferFfmpegUpdate(GpuInfo gpu, string targetTag);

    /// <summary>查询 MarukoBox 自身最新 Release（按 source 选 GitHub 或 Gitee 镜像）；查询失败抛出异常。</summary>
    Task<AppReleaseInfo> GetLatestAppReleaseAsync(UpdateSource source = UpdateSource.GitHub, CancellationToken ct = default);

    /// <summary>下载并安装新版 ffmpeg 到应用目录的 ffmpeg\ 下（整目录替换，写入 VERSION 标记）。</summary>
    Task DownloadAndInstallAsync(string downloadUrl, string versionTag,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default);

    /// <summary>
    /// 【N8】最近一次下载安装是否因来源未提供 .sha256 而跳过校验。
    /// 每轮 DownloadAndInstallAsync 开始时重置，校验文件缺失时置位，供 UI 显式提示。
    /// </summary>
    bool LastChecksumMissing { get; }

    /// <summary>下载软件安装包到临时目录并返回完整路径（不自动运行，由调用方启动安装器）。</summary>
    /// <param name="expectedSha256">【C4 第二阶段】Release 正文内嵌的期望哈希；null 时回退旁挂 .sha256。</param>
    Task<string> DownloadAppInstallerAsync(string downloadUrl, string version,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default,
        string? expectedSha256 = null);
}

/// <inheritdoc cref="IUpdateService"/>
public sealed partial class UpdateService : IUpdateService
{
    private static readonly string BundledDir =
        Path.Combine(AppContext.BaseDirectory, "ffmpeg");

    /// <summary>MarukoBox 仓库的 GitHub Releases 最新版 API。</summary>
    private const string AppRepoLatestApiGithub =
        "https://api.github.com/repos/294970144/maruko-box/releases/latest";

    /// <summary>MarukoBox 仓库的 Gitee 镜像最新版 API（公开仓库，匿名只读）。</summary>
    private const string AppRepoLatestApiCnGitee =
        "https://gitee.com/api/v5/repos/zhang-lin701442/maruko-box/releases/latest";

    /// <summary>jellyfin-ffmpeg 的 GitHub Releases 列表 API。</summary>
    private const string FfmpegReleasesApiGithub =
        "https://api.github.com/repos/jellyfin/jellyfin-ffmpeg/releases?per_page=30";

    /// <summary>
    /// jellyfin-ffmpeg 的国内镜像根目录（兰州大学开源社区镜像站）。
    /// 结构是纯文件索引：{root}{大版本}.x/{版本}/win64/jellyfin-ffmpeg_{版本}-portable_win64.zip
    /// 没有 Releases API，版本列表靠解析目录索引获得。
    /// </summary>
    private const string FfmpegMirrorRootCn =
        "https://mirror.lzu.edu.cn/jellyfin/ffmpeg/windows/";

    /// <summary>
    /// CN 源下最多探测多少个版本的 win64 目录（每个版本 1 次请求）。
    /// 版本列表可能有几十个，全量探测太慢；取最新的这些已经覆盖用户的实际需求。
    /// </summary>
    private const int MirrorProbeLimit = 15;

    // 【C4 修复】关闭自动重定向：HttpClient 内置的自动跟随无法校验 Location 主机，
    // 是发布源被污染后把下载引向恶意站点的入口；重定向统一走 SendGuardedAsync 逐跳过白名单。
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        // 92MB 解压体 / 34MB 压缩包 / 97MB 安装包在慢速网络下需要足够长的下载窗口
        Timeout = TimeSpan.FromMinutes(10)
    };

    /// <summary>
    /// 【S5 修复】元数据类请求专用客户端（Release JSON / 镜像目录索引 / 校验文件）：
    /// 限 10MB 响应上限，防异常响应（被污染的 CDN、超大 HTML）全量读入内存。
    /// 与 <see cref="_http"/>（大文件下载：34MB zip / 97MB 安装包）分开——
    /// 不能直接给 _http 设上限，否则 ffmpeg zip 下载会被 10MB 上限误杀。
    /// </summary>
    // 【C4 修复】同 _http：关闭自动重定向，重定向逐跳过白名单。
    private readonly HttpClient _metaHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(60),
        MaxResponseContentBufferSize = 10 * 1024 * 1024
    };

    /// <summary>【N6 修复】安装互斥门：ffmpeg 整目录替换（换名→换入）的序列不允许并发。</summary>
    private static readonly SemaphoreSlim InstallGate = new(1, 1);

    /// <summary>
    /// 【N8】最近一次下载安装是否因来源未提供 .sha256 而跳过校验。
    /// CN 镜像源（纯目录索引）与未随包发布校验文件的 Release 都会置位，供 UI 显式提示。
    /// </summary>
    public bool LastChecksumMissing { get; private set; }

    /// <summary>
    /// 软件安装包下载目录：用户专属的 <c>%LOCALAPPDATA%\MarukoBox\Updates\</c>。
    /// <para>
    /// v1.4.1 安全加固：此前落在 <c>%TEMP%</c>——该目录对同用户下的任何低完整性
    /// 进程都可写，下载完成到执行之间存在 TOCTOU 窗口，本地木马可替换 exe 实现
    /// 代码执行。LOCALAPPDATA 下本应用自建目录默认 ACL 仅当前用户可写。
    /// </para>
    /// </summary>
    private static string UpdatesDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MarukoBox", "Updates");

    /// <summary>版本号白名单：仅允许数字、字母与 . + - ，杜绝路径穿越字符。</summary>
    private static readonly System.Text.RegularExpressions.Regex SafeVersionPattern =
        new(@"^[0-9A-Za-z.+\-]{1,32}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>当前软件版本（程序集版本，如 "1.2.0"）；静态版便于非服务上下文调用。</summary>
    public static string GetAppVersionStatic() =>
        typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <inheritdoc/>
    public string GetAppVersion() => GetAppVersionStatic();

    /// <inheritdoc/>
    public string GetLocalVersion() => ConfigService.GetBundledVersion();

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RemoteFfmpegRelease>> GetAllFfmpegReleasesAsync(
        UpdateSource source = UpdateSource.GitHub, CancellationToken ct = default)
        => await FetchAllReleasesAsync(source, ct).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<FfmpegRecommendation> GetRecommendedFfmpegAsync(GpuInfo gpu,
        UpdateSource source = UpdateSource.GitHub, CancellationToken ct = default)
    {
        var all = await FetchAllReleasesAsync(source, ct).ConfigureAwait(false);

        // 在通过兼容性门槛的版本中取最高；记录首个拦截原因以便汇总给用户。
        RemoteFfmpegRelease? best = null;
        string? firstBlock = null;
        foreach (var r in all)
        {
            var offer = ShouldOfferFfmpegUpdateStatic(gpu, r.Tag);
            if (!offer.Offer)
            {
                firstBlock ??= offer.BlockReason;
                continue;
            }
            if (best is null || CompareVersions(r.Tag, best.Tag) > 0)
            {
                best = r;
            }
        }

        if (best is null)
        {
            return new FfmpegRecommendation(false, BlockReason: firstBlock ?? "无可用的 ffmpeg 版本");
        }

        // 镜像源（CN）的目录索引没有文件大小字段（AssetSizeBytes 记 0）→
        // 只对最终推荐的这一个版本做 1 次 HEAD 探测补齐，避免全列表 15 次请求拖慢检查。
        var recommendedSize = best.AssetSizeBytes;
        if (recommendedSize <= 0)
        {
            recommendedSize = await ProbeContentLengthAsync(best.AssetUrl, ct).ConfigureAwait(false);
        }

        return new FfmpegRecommendation(true, best.Tag, best.AssetUrl, null, recommendedSize);
    }

    /// <summary>
    /// 拉取 jellyfin-ffmpeg 的全部 release（跳过 draft），序列化为
    /// <see cref="RemoteFfmpegRelease"/> 列表。
    /// 优先级：8.x 与 7.x 均入选（含 prerelease），这是为了确保 NVENC API 13.1
    /// 门槛与「专家」专列版本列表都能看到完整候选。
    /// </summary>
    private async Task<List<RemoteFfmpegRelease>> FetchAllReleasesAsync(UpdateSource source, CancellationToken ct)
    {
        // CN 源：改走国内镜像站。镜像是纯文件索引，拿不到资产大小等信息，
        // 但换来了稳定的下载速度；任何一步失败都静默回退 GitHub。
        if (source == UpdateSource.CN)
        {
            try
            {
                var mirrored = await FetchMirrorReleasesAsync(ct).ConfigureAwait(false);
                if (mirrored.Count > 0)
                {
                    return mirrored;
                }
            }
            catch
            {
                // 镜像不可用（超时 / 结构变动）→ 继续走 GitHub
            }
        }

        // jellyfin-ffmpeg 的 8.x 系列在 GitHub 上标为 prerelease（7.x 已停止更新，
        // 稳定版止于 7.1.4-3）。/releases/latest 只返回稳定版，会漏掉 8.x——
        // 而 8.x 恰恰是需要 NVENC API 13.1 门槛、且被此前镜像渠道选中的版本。
        // 因此这里拉取全部 release（跳过 draft），保证 NVENC 门槛与
        // 「内置 ffmpeg 更新」语义一致：始终能发现 8.x 并正确应用门槛。
        using var doc = await GetReleaseJsonAsync(FfmpegReleasesApiGithub, ct)
            .ConfigureAwait(false);

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("GitHub 返回的 ffmpeg Release 列表格式异常");
        }

        var result = new List<RemoteFfmpegRelease>();
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean())
            {
                continue; // 跳过草稿
            }

            var rawTag = release.TryGetProperty("tag_name", out var tn) ? tn.GetString() : null;
            var tag = NormalizeTag(rawTag ?? string.Empty);
            var publishedAt = ParsePublishedAt(release);
            var isPrerelease = release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean();
            var (url, size) = FindPortableZipUrlWithSize(release);

            if (string.IsNullOrEmpty(tag) || url is null)
            {
                continue;
            }

            result.Add(new RemoteFfmpegRelease(tag, url, publishedAt, size, isPrerelease));
        }
        return result;
    }

    /// <summary>解析 release 的 published_at 字段；缺失或解析失败回退 UnixEpoch。</summary>
    private static DateTimeOffset ParsePublishedAt(JsonElement release)
    {
        if (release.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(pa.GetString(), out var dto))
        {
            return dto;
        }
        return DateTimeOffset.UnixEpoch;
    }

    /// <summary>
    /// 在单个 release 的资产列表中查找 win64 便携版 zip 的下载地址与大小。
    /// 资产名随版本演进（旧: -portable_win64.zip；新: _portable_win64-clang-gpl.zip），
    /// 统一按「含 portable_win64 且以 .zip 结尾」匹配；portable_winarm64 不含该子串，不会误命中。
    /// </summary>
    private static (string? Url, long SizeBytes) FindPortableZipUrlWithSize(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return (null, 0);
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (name is not null
                && name.Contains("portable_win64", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number
                    ? s.GetInt64() : 0L;
                return (url, size);
            }
        }

        return (null, 0);
    }

    // ---------- CN 镜像：jellyfin-ffmpeg（兰州大学开源社区镜像站） ----------

    /// <summary>
    /// 解析镜像站目录索引，拼出可下载版本的 <see cref="RemoteFfmpegRelease"/> 列表。
    /// 目录结构：{root}{大版本}.x/{版本}/win64/jellyfin-ffmpeg_{版本}-portable_win64.zip
    /// 索引页里没有文件大小字段，故 AssetSizeBytes 记 0（调用方按「未知」处理）。
    /// </summary>
    private async Task<List<RemoteFfmpegRelease>> FetchMirrorReleasesAsync(CancellationToken ct)
    {
        var rootHtml = await GetTextAsync(FfmpegMirrorRootCn, ct).ConfigureAwait(false);

        // 只看最近 3 个大版本，避免无谓的往返
        var majors = ParseIndexEntries(rootHtml)
            .Where(e => e.IsDir && Regex.IsMatch(e.Name, @"^\d+\.x/$"))
            .Select(e => (Name: e.Name, Major: int.Parse(e.Name.Split('.')[0])))
            .OrderByDescending(x => x.Major)
            .Take(3)
            .ToList();

        // 1) 先汇总候选版本（只解析大版本目录，1 次请求 / 大版本）
        var candidates = new List<(string MajorDir, int Major, string Tag, DateTimeOffset Date)>();
        foreach (var (name, major) in majors)
        {
            var html = await GetTextAsync(FfmpegMirrorRootCn + name, ct).ConfigureAwait(false);

            foreach (var entry in ParseIndexEntries(html))
            {
                if (!entry.IsDir)
                {
                    continue;
                }

                var tag = entry.Name.TrimEnd('/');
                if (Regex.IsMatch(tag, @"^\d+\.\d+\.\d+-\d+$"))
                {
                    candidates.Add((name, major, tag, entry.Date));
                }
            }
        }

        // 与 GitHub 一致：新版本在前
        candidates.Sort((a, b) => CompareVersions(b.Tag, a.Tag));

        // 2) 再逐个确认压缩包真实文件名。这里不能按规则硬拼——
        //    命名随版本演进过：旧版是 jellyfin-ffmpeg_{v}-portable_win64.zip，
        //    新版（7.1.4+、8.x）只发 jellyfin-ffmpeg_{v}_portable_win64-clang-gpl.zip。
        //    硬拼会在新版上 404，所以只对最新的若干个版本列一次目录。
        var result = new List<RemoteFfmpegRelease>();
        foreach (var c in candidates.Take(MirrorProbeLimit))
        {
            var dirUrl = $"{FfmpegMirrorRootCn}{c.MajorDir}{c.Tag}/win64/";
            try
            {
                var dirHtml = await GetTextAsync(dirUrl, ct).ConfigureAwait(false);
                var zip = FindMirrorZipUrl(dirHtml);
                if (zip is null)
                {
                    continue; // 该版本在镜像上还没有 win64 包
                }

                // 8.x 在 GitHub 上标为 prerelease，镜像侧沿用同一语义
                result.Add(new RemoteFfmpegRelease(c.Tag, dirUrl + zip, c.Date, 0, c.Major >= 8));
            }
            catch
            {
                // 单个版本探测失败不影响其余版本
            }
        }

        return result;
    }

    /// <summary>
    /// 在版本目录的索引里找 win64 便携包文件名。
    /// 选取规则与 GitHub 侧一致：名字含 portable_win64 且以 .zip 结尾的第一个。
    /// 目录按字典序排列时，旧命名（连字符）排在新命名（下划线）之前，
    /// 因此两种命名同时存在时优先取体积更小的非 clang 包。
    /// </summary>
    private static string? FindMirrorZipUrl(string dirHtml)
    {
        foreach (var entry in ParseIndexEntries(dirHtml))
        {
            if (!entry.IsDir
                && entry.Name.Contains("portable_win64", StringComparison.OrdinalIgnoreCase)
                && entry.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return entry.Name;
            }
        }

        return null;
    }

    /// <summary>解析目录索引页里的链接（名称 / 是否目录 / 修改时间）。</summary>
    private static List<(string Name, bool IsDir, DateTimeOffset Date)> ParseIndexEntries(string html)
    {
        var list = new List<(string, bool, DateTimeOffset)>();

        foreach (Match m in Regex.Matches(html,
                     "<a\\s+href=\"([^\"]+)\"[^>]*>([^<]*)</a>", RegexOptions.IgnoreCase))
        {
            var href = m.Groups[1].Value.Trim();

            // 排序链接（?C=N&O=A）、父目录（../）、外链、绝对路径一律跳过
            if (href.Length == 0 || href.StartsWith('?') || href.StartsWith('#')
                || href.StartsWith('/') || href.StartsWith("..") || href.Contains("://"))
            {
                continue;
            }

            var name = Uri.UnescapeDataString(href);
            if (name.StartsWith("./"))
            {
                name = name[2..];
            }

            // 修改时间在同一行靠后的文本里（形如 2026-Sep-06 07:39）
            var from = m.Index + m.Length;
            var tail = html.Substring(from, Math.Min(200, html.Length - from));
            TryParseIndexDate(tail, out var date);

            list.Add((name, name.EndsWith('/'), date));
        }

        return list;
    }

    /// <summary>
    /// 解析索引页里的日期文本。镜像站用 nginx 风格「2026-Sep-06 07:39」，
    /// 这里同时兼容 ISO 风格「2026-09-06 07:39」。
    /// <para>
    /// 必须用 InvariantCulture：月份缩写是英文，在中文区域下默认解析会失败。
    /// </para>
    /// </summary>
    private static bool TryParseIndexDate(string text, out DateTimeOffset result)
    {
        result = DateTimeOffset.UnixEpoch;

        var iso = Regex.Match(text, @"(\d{4})-(\d{2})-(\d{2})[ T]+(\d{2}:\d{2})");
        var nginx = Regex.Match(text, @"(\d{4})-([A-Za-z]{3})-(\d{1,2})[ T]+(\d{2}:\d{2})");
        var m = iso.Success ? iso : nginx;
        if (!m.Success)
        {
            return false;
        }

        var stamp = $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value} {m.Groups[4].Value}";
        return DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    /// <inheritdoc/>
    public async Task<AppReleaseInfo> GetLatestAppReleaseAsync(UpdateSource source = UpdateSource.GitHub, CancellationToken ct = default)
    {
        var api = source == UpdateSource.CN ? AppRepoLatestApiCnGitee : AppRepoLatestApiGithub;
        using var doc = await GetReleaseJsonAsync(api, ct).ConfigureAwait(false);

        // tag 形如 "v1.2.0" → 版本 "1.2.0"
        var rawTag = doc.RootElement.GetProperty("tag_name").GetString() ?? string.Empty;
        var version = NormalizeTag(rawTag);

        string? url = null;
        long assetSize = 0;
        string? assetDigest = null;
        string? selectedAssetName = null;

        // 【v1.12.0 变体】按「当前安装变体」挑包：x64 自包含 / ARM64 / 不自带 .NET。
        // 变体由安装时写入的 installer-variant.txt 决定，缺失时回落进程架构（兼容老安装）。
        // 无 .NET 版用独立前缀 MarukoBoxFwSetup，老客户端的前缀匹配看不见它，升级不受影响。
        var currentVariant = InstallerVariants.DetectCurrent(
            AppContext.BaseDirectory,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString());

        if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            var allAssets = assets.EnumerateArray().ToList();
            var names = allAssets.Select(a =>
                a.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty).ToList();
            var index = InstallerVariants.SelectAssetIndex(names, currentVariant);
            if (index >= 0)
            {
                var asset = allAssets[index];
                selectedAssetName = names[index];
                url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                // GitHub 资产 JSON 自带精确 size 与 digest；Gitee API 实测只有 name + url
                assetSize = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number
                    ? s.GetInt64() : 0L;
                assetDigest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString() : null;
            }
        }

        if (string.IsNullOrEmpty(version))
        {
            throw new InvalidOperationException("GitHub 上未找到 MarukoBox 的最新 Release");
        }
        if (string.IsNullOrEmpty(url))
        {
            throw new InvalidOperationException($"Release {rawTag} 未附带安装包资产");
        }

        // CN 源（Gitee）拿不到资产大小 → HEAD 请求跟随重定向读 Content-Length 补齐；
        // GitHub 源已有精确值，无需再探测。探测失败记 0（UI 按「大小未知」回退）。
        if (assetSize <= 0)
        {
            assetSize = await ProbeContentLengthAsync(url, ct).ConfigureAwait(false);
        }

        // 【C4 第二阶段 / A4 修复 / v1.12.0 变体】期望哈希按当前变体从 Release 正文对应行取得：
        // x64 读「安装包 SHA-256:」，ARM64 读「ARM64 安装包 SHA-256:」，无 .NET 版读
        // 「无.NET 安装包 SHA-256:」。正文是独立于资产 CDN 的信任锚（发布账号级妥协仍可篡改正文，
        // 留待内嵌公钥验签收口）。
        var isArm64 = currentVariant.IsArm64;
        var releaseBody = doc.RootElement.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;
        var bodyHash = ExtractInstallerHashByPattern(releaseBody, InstallerVariants.HashPattern(currentVariant));

        // 正文缺对应变体的行时回退资产自带 digest（GitHub 逐资产计算，形如 "sha256:<64hex>"）；
        // Gitee 无 digest → 预期哈希为 null，由 VerifyDownloadAsync 走「显式确认」兜底。
        var expectedSha256 = bodyHash ?? ExtractDigestHash(assetDigest);

        App.LogInfo($"更新资产：{selectedAssetName ?? "(未知)"}（变体 {currentVariant.Id}）；期望哈希来源："
            + (bodyHash is not null ? "Release 正文（按变体）"
               : expectedSha256 is not null ? "资产 digest（正文缺行回退）" : "无（显式确认兜底）"));

        return new AppReleaseInfo(rawTag, version, url, assetSize, expectedSha256);
    }

    /// <summary>
    /// 安装包资产是否为 ARM64 变体（文件名含 "-arm64"，如 MarukoBoxSetup-Inno_1.11.0-arm64.exe）。
    /// </summary>
    public static bool IsArm64AssetName(string? name) =>
        !string.IsNullOrEmpty(name) &&
        name.Contains("-arm64", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 按当前进程架构从资产名列表中挑安装包索引；无匹配时回退到第一个安装包。
    /// 抽成纯逻辑便于 Harness 回归（双架构资产顺序在不同源上相反）。
    /// </summary>
    public static int SelectInstallerAssetIndex(IReadOnlyList<string> names, string currentArchitecture)
    {
        var candidates = new List<int>();
        for (var i = 0; i < names.Count; i++)
        {
            var n = names[i];
            if (n.StartsWith("MarukoBoxSetup", StringComparison.OrdinalIgnoreCase) &&
                n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(i);
            }
        }

        if (candidates.Count == 0)
        {
            return -1;
        }

        var wantArm64 = string.Equals(currentArchitecture, "Arm64", StringComparison.OrdinalIgnoreCase);
        foreach (var i in candidates)
        {
            if (IsArm64AssetName(names[i]) == wantArm64)
            {
                return i;
            }
        }

        return candidates[0];
    }

    /// <summary>从 GitHub 资产 digest（"sha256:hex"）中取出 64 位哈希。</summary>
    private static string? ExtractDigestHash(string? digest)
    {
        if (string.IsNullOrEmpty(digest))
        {
            return null;
        }

        var m = Regex.Match(digest, @"\b([0-9a-fA-F]{64})\b");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>
    /// HEAD 请求（自动跟随重定向）探测资源的精确字节数。
    /// 用于不返回资产大小的源（Gitee API、兰州镜像目录索引）——实测两者对
    /// HEAD + 重定向均返回准确的 Content-Length。失败（网络/404/无该头）返回 0。
    /// </summary>
    private async Task<long> ProbeContentLengthAsync(string url, CancellationToken ct)
    {
        try
        {
            // 【C4 修复】统一过白名单 + 重定向守卫（GET + 只读响应头，与原 HEAD 语义等价）
            using var response = await SendGuardedAsync(_metaHttp, url, ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return 0;
            }

            return response.Content.Headers.ContentLength ?? 0;
        }
        catch (Exception ex)
        {
            // 大小探测失败不阻断更新流程，只留痕迹
            App.LogInfo($"探测资源大小失败 {url}：{ex.GetType().Name}");
            return 0;
        }
    }

    /// <inheritdoc/>
    public FfmpegUpdateOffer ShouldOfferFfmpegUpdate(GpuInfo gpu, string targetTag) =>
        ShouldOfferFfmpegUpdateStatic(gpu, targetTag);

    /// <summary>
    /// 判定是否应向用户推送内置 ffmpeg 更新。
    /// jellyfin-ffmpeg 8.x 起的 NVENC 基于 Video Codec SDK 13.1 编译，要求
    /// NVIDIA Windows 驱动 ≥610（即 NVENC API ≥13.1，NVIDIA 官方系统要求）；
    /// 驱动过旧时升级会导致 NVENC 硬件编码不可用，此时不推送该更新。
    /// 7.x 无此门槛。AMD（AMF SDK 官方声明向后兼容所有历史驱动版本）与
    /// Intel QSV 无同类硬门槛，不做限制。
    /// </summary>
    public static FfmpegUpdateOffer ShouldOfferFfmpegUpdateStatic(GpuInfo gpu, string targetTag)
    {
        var requiredDriver = ParseTagMajor(targetTag) >= 8 ? 610 : (int?)null;
        if (requiredDriver is null)
        {
            // 目标版本无 NVENC 门槛
            return new FfmpegUpdateOffer(true);
        }

        // 驱动版本未知：必须区分「本机没有 NVIDIA 硬件」与「有 N 卡但 nvidia-smi 不可用」。
        // v1.4.1 修复：此前两者一律放行，后者（驱动异常 / nvidia-smi 不在 PATH / WSL 环境）
        // 升级 8.x 后 NVENC 会静默失效且无任何提示。
        if (string.IsNullOrEmpty(gpu.DriverVersion) || gpu.DriverVersion == "未知")
        {
            if (gpu.HasNvencHevc || gpu.HasNvencH264)
            {
                return new FfmpegUpdateOffer(false,
                    "检测到本机有 NVENC 编码器，但未能读取 NVIDIA 驱动版本（nvidia-smi 不可用或不在 PATH）。"
                    + $"无法确认是否满足驱动 ≥{requiredDriver}，暂不推送 ffmpeg 8.x；"
                    + "请确认 nvidia-smi 可用后再检查更新，或以「专家」级从版本列表强制安装。");
            }

            // 确无 NVIDIA 硬件（AMD AMF / Intel QSV 无同类硬门槛）→ 放行
            return new FfmpegUpdateOffer(true);
        }

        if (!int.TryParse(gpu.DriverVersion.Split('.')[0], out var driverMajor))
        {
            return new FfmpegUpdateOffer(true);
        }

        return driverMajor >= requiredDriver
            ? new FfmpegUpdateOffer(true)
            : new FfmpegUpdateOffer(false,
                $"本机 NVIDIA 驱动 {gpu.DriverVersion}（NVENC API {gpu.NvencApiVersion}）低于 "
                + $"ffmpeg {ParseTagMajor(targetTag)}.x 所需的 API 13.1（需驱动 ≥610），"
                + "升级后 NVENC 硬件编码将不可用");
    }

    /// <summary>"v7.1.4-3" -> "7.1.4-3"（仅在 v/V 后紧跟数字时剥前缀）。</summary>
    public static string NormalizeTag(string tag)
    {
        if (tag.Length > 1 && (tag[0] == 'v' || tag[0] == 'V') && char.IsDigit(tag[1]))
        {
            return tag[1..];
        }
        return tag;
    }

    /// <summary>取版本 tag 的主版本号："8.1.2-3" → 8；解析失败返回 0。</summary>
    private static int ParseTagMajor(string tag)
    {
        var t = NormalizeTag(tag ?? string.Empty);
        var dot = t.IndexOf('.');
        var head = dot < 0 ? t : t[..dot];
        return int.TryParse(head, out var major) ? major : 0;
    }

    /// <summary>请求 GitHub Releases API 并解析 JSON（带 User-Agent，GitHub API 强制要求）。</summary>
    private async Task<JsonDocument> GetReleaseJsonAsync(string apiUrl, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        request.Headers.UserAgent.ParseAdd($"MarukoBox/{GetAppVersionStatic()} (+https://github.com/294970144/maruko-box)");

        using var response = await _metaHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonDocument.Parse(json);
    }

    /// <summary>取回纯文本响应（用于解析镜像站的目录索引页）。</summary>
    private async Task<string> GetTextAsync(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd($"MarukoBox/{GetAppVersionStatic()}");

        using var response = await _metaHttp
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    // ---------- 版本比较 ----------

    /// <summary>比较形如 "7.1.1-5" 的版本号；b 较新返回负数，相同返回 0，a 较新返回正数。</summary>
    public static int CompareVersions(string a, string b)
    {
        var va = ParseVersion(a);
        var vb = ParseVersion(b);
        for (var i = 0; i < Math.Max(va.Length, vb.Length); i++)
        {
            var x = i < va.Length ? va[i] : 0;
            var y = i < vb.Length ? vb[i] : 0;
            if (x != y)
            {
                return y - x > 0 ? -1 : 1;
            }
        }
        return 0;
    }

    private static int[] ParseVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return Array.Empty<int>();
        }

        // "7.1.1-5" -> 7,1,1,5；容忍任意数量数字段
        var parts = version.TrimStart('v', 'V').Split('-', '.');
        var nums = new List<int>();
        foreach (var p in parts)
        {
            if (int.TryParse(p, out var n))
            {
                nums.Add(n);
            }
        }
        return nums.ToArray();
    }

    // ---------- 下载与安装 ----------

    /// <inheritdoc/>
    public async Task DownloadAndInstallAsync(string downloadUrl, string versionTag,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        // 【N6 修复】专家级版本列表的多行「安装」按钮可各自独立触发，两个安装并发会在
        // BundledDir 换名→换入的替换序列里交错（A 把目录移走后，B 对已不存在的目录再做
        // Move 直接抛异常），产生混乱报错与 .old 残留。全程互斥后不再依赖自愈兜底。
        await InstallGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 【N8】每轮安装重置「校验缺失」标记，由 VerifyDownloadAsync 按实际来源置位
            LastChecksumMissing = false;
            await InstallCoreAsync(downloadUrl, versionTag, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            InstallGate.Release();
        }
    }

    private async Task InstallCoreAsync(string downloadUrl, string versionTag,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        // 【H6 修复】压缩包落点从 %TEMP% 挪到 %LOCALAPPDATA%\MarukoBox\Updates。
        // 与安装包（:188-191 的 UpdatesDirectory）同一条威胁模型：%TEMP% 对同用户下的
        // 任何低完整性进程都可写，而 VerifyDownloadAsync 通过 → ExtractToDirectory 之间
        // 存在 TOCTOU 窗口，本地木马可替换 zip，内容随后被解压并 Directory.Move 进
        // {app}\ffmpeg\。LOCALAPPDATA 下本应用自建目录默认 ACL 仅当前用户可写。
        var updatesDir = UpdatesDirectory;
        Directory.CreateDirectory(updatesDir);
        var tempZip = Path.Combine(updatesDir, $"MarukoBox_ffmpeg_{Guid.NewGuid():N}.zip");

        // 解压目录必须与应用目录同卷：Directory.Move 只支持同卷原子 rename，
        // 跨卷（如 Temp 在 C:、应用装在 D:/E:）会抛 IOException，导致替换失败甚至旧版丢失。
        var tempExtract = Path.Combine(AppContext.BaseDirectory, $".ffmpeg_extract_{Guid.NewGuid():N}");

        try
        {
            // 1) 流式下载（带进度与取消支持）
            await DownloadFileAsync(downloadUrl, tempZip, progress, ct).ConfigureAwait(false);

            // 1.5) v1.7.1（S1）：解压前先校验压缩包本身，避免把被污染的包解压进应用目录
            if (!await VerifyDownloadAsync(downloadUrl, tempZip, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    "ffmpeg 压缩包校验失败（SHA-256 与发布的不一致），已放弃安装");
            }

            // 2) 解压到临时目录
            Directory.CreateDirectory(tempExtract);
            System.IO.Compression.ZipFile.ExtractToDirectory(tempZip, tempExtract);

            // 3) 校验解压结果必须包含 ffmpeg.exe
            var newFfmpeg = Path.Combine(tempExtract, "ffmpeg.exe");
            if (!File.Exists(newFfmpeg))
            {
                throw new InvalidOperationException("下载的压缩包中没有 ffmpeg.exe，已放弃安装");
            }

            // 4) 整目录替换（中断安全）：先把旧目录改名让位（同卷 rename，近乎原子），
            //    再移入新目录，最后删备份。任何一步被中断（进程崩溃/断电），
            //    ffmpeg\ 始终保留一个可用版本；失败原因通常是文件被占用（编码中）。
            try
            {
                if (Directory.Exists(BundledDir))
                {
                    var backup = BundledDir + ".old";
                    if (Directory.Exists(backup))
                    {
                        Directory.Delete(backup, recursive: true);
                    }
                    Directory.Move(BundledDir, backup);

                    // 关键步骤：新版就位。只有这一步失败才算「安装失败」。
                    Directory.Move(tempExtract, BundledDir);

                    // v1.4.1 修复：旧备份的清理此前也在同一个 try 内，
                    // 一旦被杀毒软件占用导致删除失败，就会抛「无法替换内置 ffmpeg」，
                    // 而此时新版其实已经装好了——报错与真实状态矛盾。
                    // 清理失败不影响结果，残留由 ConfigService.RecoverBundledBackup 自愈。
                    try
                    {
                        Directory.Delete(backup, recursive: true);
                    }
                    catch
                    {
                        // 下次启动自愈，忽略
                    }
                }
                else
                {
                    Directory.Move(tempExtract, BundledDir);
                }
            }
            catch (Exception ex)
            {
                throw new IOException("无法替换内置 ffmpeg：文件可能正被占用，请等待当前任务完成或关闭应用后重试。", ex);
            }

            // 5) 写入版本标记
            await File.WriteAllTextAsync(
                Path.Combine(BundledDir, "VERSION"),
                versionTag,
                new UTF8Encoding(false), ct).ConfigureAwait(false);

            // 完成态：done=total（即 100%）；UI 若此前处于不定态也会随之收尾
            progress?.Report(new DownloadProgress(1, 1));
        }
        finally
        {
            TryCleanup(tempZip);
            TryCleanup(tempExtract);
        }
    }

    /// <inheritdoc/>
    public async Task<string> DownloadAppInstallerAsync(string downloadUrl, string version,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default,
        string? expectedSha256 = null)
    {
        // v1.4.1 安全加固（S2）：version 直接来自 GitHub 返回的 tag_name，
        // 旧实现只剥掉 v 前缀就拼进文件名，tag 若为 "..\..\Startup\evil"
        // 就能把文件写到任意位置。这里做白名单校验，不合法直接拒绝下载。
        if (!SafeVersionPattern.IsMatch(version ?? string.Empty))
        {
            throw new InvalidOperationException(
                $"Release 版本号 \"{version}\" 含非法字符，已中止更新。");
        }

        // v1.4.1 安全加固（S1）：落盘到用户专属目录，而非全局可写的 %TEMP%。
        var dir = UpdatesDirectory;
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, $"MarukoBoxSetup_{version}.exe");

        await DownloadFileAsync(downloadUrl, dest, progress, ct).ConfigureAwait(false);

        // 下载完成后的基本完整性检查：文件必须存在且非空，避免把 0 字节 / 半截文件当安装包执行。
        var info = new FileInfo(dest);
        if (!info.Exists || info.Length <= 0)
        {
            TryCleanup(dest);
            throw new InvalidOperationException("安装包下载失败（文件为空），已中止更新。");
        }

        // v1.7.1（S1）：执行下载来的 exe 之前必须校验 SHA-256。
        // 只查「非空」是不够的——HTTPS 保护的是传输过程，挡不住发布仓库或镜像源被污染，
        // 而这一步之后就是 Process.Start，等于替攻击者执行程序。
        if (!await VerifyDownloadAsync(downloadUrl, dest, ct, expectedSha256).ConfigureAwait(false))
        {
            TryCleanup(dest);
            throw new InvalidOperationException(
                "安装包校验失败（SHA-256 与发布的不一致），已删除下载文件并中止更新。");
        }

        return dest;
    }

    /// <summary>
    /// 清理历史遗留安装包：删除 Updates 目录下除了刚下载的这个文件以外的旧安装包。
    /// 由调用方在安装成功启动后调用，避免长期堆积几十 MB 的 exe。
    /// </summary>
    public static void CleanupOldInstallers(string? keepFile)
    {
        try
        {
            var dir = UpdatesDirectory;
            if (!Directory.Exists(dir))
            {
                return;
            }

            var keep = string.IsNullOrEmpty(keepFile)
                ? null
                : Path.GetFullPath(keepFile);

            foreach (var file in Directory.EnumerateFiles(dir, "MarukoBoxSetup_*.exe"))
            {
                if (keep is not null
                    && string.Equals(Path.GetFullPath(file), keep, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                TryCleanup(file);
            }
        }
        catch
        {
            // 清理失败不影响更新流程
        }
    }

    // ---------- 下载信任边界（C4 修复第一阶段） ----------

    /// <summary>
    /// 【C4 修复】下载 URL 受信主机：GitHub（API / 仓库 / 资产 CDN objects.githubusercontent.com，
    /// 以及未来同族 *.githubusercontent.com）、Gitee（API / 仓库 / attach_files 附件，实测同域重定向）、
    /// 兰州大学 ffmpeg 镜像。远程响应带回的 URL（Release JSON 的 browser_download_url、
    /// 重定向 Location）一律先过 <see cref="EnsureTrustedDownloadUrl"/>。
    /// </summary>
    internal static bool IsTrustedDownloadUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host is "github.com" or "api.github.com" or "mirror.lzu.edu.cn"
            // 【A5】Gitee 附件下载会 302 到官方 CDN 子域（实测 foruda.gitee.com /
            // 用户网络分配到 fosdb.gitee.com），旧白名单只列裸 gitee.com 导致第二跳被拦，
            // 报「下载地址不在受信来源白名单内」。放宽到 *.gitee.com 官方子域——
            // gitee.com.attacker.net 之类仍被拒（不以 .gitee.com 结尾）。
            || uri.Host.Equals("gitee.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".gitee.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>【C4 修复】拒绝白名单外的下载地址（http 明文或未受信主机）。</summary>
    private static void EnsureTrustedDownloadUrl(string url)
    {
        if (!IsTrustedDownloadUrl(url))
        {
            throw new InvalidOperationException($"下载地址不在受信来源白名单内，已中止：{url}");
        }
    }

    /// <summary>【C4 修复】手动跟随重定向的最大跳数，防无限跳转。</summary>
    private const int MaxRedirectHops = 5;

    /// <summary>【C4 修复】是否是需要跟随的重定向状态码。</summary>
    private static bool IsRedirectStatusCode(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>
    /// 【C4 修复】带白名单守卫的发送：首跳与每一跳重定向的 Location 都先过
    /// <see cref="EnsureTrustedDownloadUrl"/>，非受信主机立即中止。
    /// 替代 HttpClient 的自动重定向——后者无法校验 Location，攻击者污染发布源后
    /// 一个 302 即可把下载（及其后的解压 / Process.Start）引到任意主机。
    /// </summary>
    private static async Task<HttpResponseMessage> SendGuardedAsync(
        HttpClient client, string url, CancellationToken ct)
    {
        var current = url;
        for (var hop = 0; ; hop++)
        {
            EnsureTrustedDownloadUrl(current);

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd($"MarukoBox/{GetAppVersionStatic()}");

            var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (hop < MaxRedirectHops
                && IsRedirectStatusCode(response.StatusCode)
                && response.Headers.Location is { } location
                && location.IsAbsoluteUri)
            {
                response.Dispose();
                current = location.OriginalString;
                continue;
            }

            return response;
        }
    }

    /// <summary>
    /// 流式下载文件到目标路径（带进度与取消支持）。
    /// 进度按「已下载 / 总字节」上报：服务器返回 Content-Length 时调用方可显示
    /// 精确百分比与 MB 计数；未返回时 BytesTotal ≤ 0，调用方退回不定态展示。
    /// </summary>
    private async Task DownloadFileAsync(string url, string destPath,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        // 【C4 修复】下载地址先过白名单，重定向由 SendGuardedAsync 逐跳校验
        using var response = await SendGuardedAsync(_http, url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1;
        await using var remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var local = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 1 << 16, useAsync: true);

        var buffer = new byte[1 << 16];
        long written = 0;
        int read;
        while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            written += read;
            // total ≤ 0 也上报：让 UI 至少能显示「已下载 x.x MB」
            progress?.Report(new DownloadProgress(written, total));
        }
    }

    // ---------- 下载完整性校验（v1.7.1 / S1） ----------

    /// <summary>计算文件的 SHA-256，返回小写十六进制字符串。</summary>
    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// 尝试取回资源对应的校验值：请求 <c>&lt;资源URL&gt;.sha256</c>，
    /// 并从返回文本里解析出第一段 64 位十六进制（兼容 "<c>hash  filename</c>" 与裸 hash 两种格式）。
    /// </summary>
    /// <returns>
    /// <list type="bullet">
    /// <item>取到并解析出 hash → 小写 hash 字符串</item>
    /// <item>资源不存在（404，来源未随包发布校验文件）→ null，由调用方按策略跳过</item>
    /// </list>
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// 【C4 修复】取回失败（网络错误、非 404 错误码、响应内容解析不出 hash）一律抛异常中止——
    /// 此前这些情况静默返回 null 等同"无校验"（fail-open），攻击者只需阻断这一个请求
    /// 即可完全绕过完整性校验。用户取消（OperationCanceledException）按取消语义原样上抛。
    /// </exception>
    private async Task<string?> TryFetchSha256Async(string assetUrl, CancellationToken ct)
    {
        // 校验地址与资源同源，但同域也可能被污染；白名单至少挡掉跳域，逐跳校验见 SendGuardedAsync
        EnsureTrustedDownloadUrl(assetUrl);
        var checksumUrl = assetUrl + ".sha256";

        try
        {
            using var response = await SendGuardedAsync(_metaHttp, checksumUrl, ct).ConfigureAwait(false);

            // 没有随包发布校验文件时（旧 Release 或镜像源缺失），返回 null 由调用方决定策略
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();

            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var m = Sha256Pattern.Match(text);

            // 取到了响应但内容里没有合法 hash：错误页 / 被污染的 CDN 响应，
            // 与「取回失败」同等对待，不能当作「无校验」静默跳过
            if (!m.Success)
            {
                throw new InvalidOperationException("校验文件内容不包含有效的 SHA-256");
            }

            return m.Value.ToLowerInvariant();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"校验文件取回失败，已中止更新（{ex.GetType().Name}）：无法验证下载完整性", ex);
        }
    }

    private static readonly Regex Sha256Pattern = new(@"\b[0-9a-fA-F]{64}\b", RegexOptions.Compiled);

    /// <summary>
    /// 【C4 第二阶段 / A4 修复】从 Release 正文提取对应架构安装包的期望 SHA-256。
    /// 保留旧签名供回归与旧调用；v1.12.0 起实际更新链走 <see cref="ExtractInstallerHashByPattern"/>，
    /// 按变体正则取行（含无 .NET 版第三行）。
    /// 发布约定：正文含三行——
    /// <c>安装包 SHA-256:</c>（x64）、<c>ARM64 安装包 SHA-256:</c>（ARM64）、
    /// <c>无.NET 安装包 SHA-256:</c>（不自带 .NET）。行首锚定杜绝互相误配。
    /// 取不到返回 null（回退资产 digest / 旁挂 .sha256；都没有则进入「显式确认后安装」流程）。
    /// </summary>
    internal static string? ExtractInstallerHash(string? releaseBody, bool arm64 = false)
    {
        var pattern = arm64
            ? @"^[ \t]*ARM64[ \t]+安装包[ \t]*SHA-?256[ \t]*[:：][ \t]*([0-9a-fA-F]{64})"
            : @"^[ \t]*安装包[ \t]*SHA-?256[ \t]*[:：][ \t]*([0-9a-fA-F]{64})";
        return ExtractInstallerHashByPattern(releaseBody, pattern);
    }

    /// <summary>按给定（完整行首锚定）正则从 Release 正文提取哈希；取不到返回 null。</summary>
    internal static string? ExtractInstallerHashByPattern(string? releaseBody, string pattern)
    {
        if (string.IsNullOrEmpty(releaseBody))
        {
            return null;
        }
        var m = Regex.Match(releaseBody, pattern, RegexOptions.IgnoreCase | RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    /// <summary>
    /// 校验已下载文件的 SHA-256 与随包发布的一致。
    /// </summary>
    /// <returns>
    /// <list type="bullet">
    /// <item>校验通过 → true</item>
    /// <item>无任何可用校验值（Release 正文未内嵌哈希且无旁挂 .sha256）→ true，仅记录警告并置
    /// <see cref="LastChecksumMissing"/> 由 UI 显式二次确认后才继续执行</item>
    /// <item>取回失败 / 内容非法 → 上游抛异常中止（见 <see cref="TryFetchSha256Async"/>）</item>
    /// <item>不一致 → false（调用方必须删除文件并中止）</item>
    /// </list>
    /// </returns>
    private async Task<bool> VerifyDownloadAsync(string url, string localPath, CancellationToken ct,
        string? expectedFromBody = null)
    {
        // 【C4 第二阶段】优先用 Release 正文内嵌哈希（独立于资产同源的信任锚）；
        // 正文没有时再尝试与资产同源的旁挂 .sha256。
        var expected = expectedFromBody ?? await TryFetchSha256Async(url, ct).ConfigureAwait(false);
        var actual = ComputeSha256(localPath);

        if (expected is null)
        {
            // 同源校验的固有局限：攻击者若能替换安装包，往往也能替换同一处的校验值。
            // 所以这里只做"能做的那一半"——防传输截断 / CDN 污染 / 镜像站内容漂移，
            // 真正防篡改要靠安装包签名（Authenticode）。
            App.LogInfo($"未提供 .sha256 校验文件，跳过校验（实际 SHA-256={actual}）");
            LastChecksumMissing = true; // 【N8】不再只进日志，上抛给 UI 显式提示
            return true;
        }

        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            App.LogInfo($"校验失败：期望 {expected}，实际 {actual}");
            return false;
        }

        App.LogInfo($"SHA-256 校验通过：{actual}");
        return true;
    }

    private static void TryCleanup(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 临时文件清理失败不影响主流程
        }
    }
}
