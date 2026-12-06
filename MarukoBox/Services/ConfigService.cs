using System.Text.Json;
using MarukoBox.Helpers;
using MarukoBox.Models;

namespace MarukoBox.Services;

/// <summary>
/// 应用配置的持久化接口。
/// 配置以 JSON 形式保存在本地应用数据目录，跨会话保留用户设置。
/// </summary>
public interface IConfigService
{
    /// <summary>加载配置；文件不存在或解析失败时返回带默认值的配置。</summary>
    AppConfig Load();

    /// <summary>保存配置到磁盘。</summary>
    void Save(AppConfig config);
}

/// <summary>
/// 用户级别：控制界面控件显示的详细程度。
/// 存储于 <see cref="AppConfig.UserLevel"/>（字符串代码），界面显示用中文。
/// <para>
/// v1.12.0 起移除「普通」（Default）档——界面不再提供简化模式。枚举重编号为
/// Expert=0 / Developer=1，使 <c>default(UserLevel)</c> 自然落到最低档「高级」；
/// 老配置里的 "default" 由 <see cref="UserLevels.Parse"/> 平滑迁移到 Expert。
/// </para>
/// </summary>
public enum UserLevel
{
    /// <summary>高级：显示进阶编码参数（最低档）。</summary>
    Expert = 0,

    /// <summary>专家：显示全部功能（含自定义 ffmpeg 参数），即完整界面。</summary>
    Developer = 1
}

/// <summary>UserLevel 的解析与显示辅助。</summary>
public static class UserLevels
{
    /// <summary>
    /// 配置代码（expert/developer，大小写不敏感）→ 枚举；无效值（含老版 "default"）回落 Expert。
    /// 老用户配置里的 "default" 档已移除，统一迁移到最低档「高级」。
    /// </summary>
    public static UserLevel Parse(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "developer" => UserLevel.Developer,
        _ => UserLevel.Expert
    };

    /// <summary>枚举 → 配置存储代码。</summary>
    public static string ToCode(UserLevel level) => level switch
    {
        UserLevel.Developer => "developer",
        _ => "expert"
    };

    /// <summary>枚举 → 设置页下拉的中文显示名（高级 / 专家）。</summary>
    public static string ToDisplay(UserLevel level) => level switch
    {
        UserLevel.Developer => "专家",
        _ => "高级"
    };

    /// <summary>
    /// 设置页中文显示名 → 配置代码（大小写不敏感）。
    /// 仍兼容历史命名（「高手」=高级、「程序员」=专家），避免旧配置被误判。
    /// 已移除的「普通 / 默认」回落到最低档 expert。
    /// </summary>
    public static string DisplayToCode(string display) => (display ?? string.Empty).Trim() switch
    {
        "专家" or "程序员" or "Developer" => "developer",
        _ => "expert"
    };
}

/// <summary>主题显示名 / 配置代码的集中映射（含窗口背景材质主题）。</summary>
public static class Themes
{
    /// <summary>设置页下拉顺序：明暗三档 + 亚克力（材质档明暗跟随系统）。</summary>
    public static readonly string[] Options =
    {
        "跟随系统", "浅色模式", "深色模式", "亚克力"
    };

    /// <summary>中文显示名 → 配置代码（System / Light / Dark / Acrylic）。</summary>
    public static string DisplayToCode(string display) => display?.Trim() switch
    {
        "浅色模式" => "Light",
        "深色模式" => "Dark",
        "亚克力" => "Acrylic",
        _ => "System"
    };

    /// <summary>配置代码 → 中文显示名（未知值回落「跟随系统」，含旧 Mica 值）。</summary>
    public static string CodeToDisplay(string code) => code?.Trim() switch
    {
        "Light" => "浅色模式",
        "Dark" => "深色模式",
        "Acrylic" => "亚克力",
        _ => "跟随系统"
    };

    /// <summary>是否为亚克力背景（其余主题一律 Mica，保持原观感）。</summary>
    public static bool IsAcrylic(string code) =>
        string.Equals(code, "Acrylic", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 跨会话保留的用户设置。
/// 字段与设置页控件一一对应。
/// </summary>
public class AppConfig
{
    /// <summary>
    /// ffmpeg.exe 路径 —— **用户配置的原始值**（可为空，为空表示交给自动解析）。
    /// 只有这一个字段会落盘；解析结果见 <see cref="ResolvedFfmpegPath"/>。
    /// </summary>
    public string FfmpegPath { get; set; } = string.Empty;

    /// <summary>
    /// 由 <see cref="FfmpegPath"/> 解析出的**实际生效**路径（内置优先 → 配置值 → PATH）。
    /// 仅存在于内存，**不持久化**：
    /// 【M2 修复】此前 <c>Load()</c> 把解析结果直接写回 <c>config.FfmpegPath</c>，
    /// 于是任何「Load → 改一个字段 → Save」的循环都会把解析结果落盘——
    /// 内置 ffmpeg 存在时它恒等于内置路径，用户在设置页手填的自定义 ffmpeg 路径
    /// 会被静默覆盖，移走内置版本后原配置已丢失。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ResolvedFfmpegPath { get; set; } = string.Empty;

    /// <summary>默认视频编码器：Auto / NvencHevc / NvencH264 / AmfHevc / QsvHevc / X264 / X265。</summary>
    public string DefaultEncoder { get; set; } = "Auto";

    /// <summary>界面主题：System / Light / Dark / Acrylic（Acrylic 为明暗跟随系统 + 亚克力背景材质）。旧 Mica 值回落 System。</summary>
    public string Theme { get; set; } = "System";

    /// <summary>默认输出目录。为空时输出到源文件同目录。</summary>
    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>
    /// 输出文件命名规则（存中文显示名，可选项见 <see cref="OutputNaming.Options"/>）。
    /// 默认「原名 + 时间」；未知或非法值由 <see cref="OutputNaming.Normalize"/> 回退默认。
    /// </summary>
    public string OutputFileNameRule { get; set; } = OutputNaming.DefaultRule;

    /// <summary>多 GPU 时使用的设备序号（0 = 自动/第一张）。</summary>
    public int GpuDevice { get; set; }

    /// <summary>用户级别：expert（高级）/ developer（专家）。
    /// 控制各页面控件显示的详细程度，切换后重启生效。老配置的 "default" 读取时迁移到 expert。</summary>
    public string UserLevel { get; set; } = "expert";

    /// <summary>
    /// 保持习惯：退出时记住视频页编码参数，下次启动自动恢复（session.json）。
    /// 关闭时每次启动都用默认参数。
    /// </summary>
    public bool RememberLastSession { get; set; } = true;

    /// <summary>
    /// 软件自身更新源：github（默认，海外）/ gitee（Gitee 镜像，国内更快）。
    /// 控制「检查更新」查询哪个站点；即时生效，无需重启。
    /// </summary>
    public string UpdateSource { get; set; } = "github";

    /// <summary>
    /// 自动检查更新：启动时静默检查一次是否有新版本（仅提示，不自动下载）。
    /// 发现新版时在「设置」导航项点亮徽标；检查失败完全静默。设置页可开关。
    /// </summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>
    /// 系统通知（Toast）总开关：开启时媒体转码批量完成等事件推送 Windows 系统通知；
    /// 关闭则应用完全不发送系统通知。即时生效（即改即存），无需重启。
    /// 默认开启，保持与升级前的行为一致（升级前无此开关，等同于始终开启）。
    /// </summary>
    public bool NotificationsEnabled { get; set; } = true;

    /// <summary>
    /// 最近一次已通知过的新版本 tag，与 <see cref="NotifiedUpdateCount"/> 配套：
    /// 同一版本最多推送 3 次系统通知，换版本后重新计数。
    /// </summary>
    public string NotifiedUpdateTag { get; set; } = string.Empty;

    /// <summary>当前 <see cref="NotifiedUpdateTag"/> 已推送的通知次数。</summary>
    public int NotifiedUpdateCount { get; set; }

    /// <summary>
    /// 左侧导航窗格的展开宽度（px，Expanded 态）。拖拽分隔条调整；即改即存。
    /// </summary>
    /// <remarks>
    /// 与「保持习惯」开关无关（v1.9.0 Master 指定）：导航栏布局偏好始终记忆，
    /// 存 config.json 而非 session.json——布局属于窗口外观，不是工作参数。
    /// </remarks>
    public double NavPaneExpandedWidth { get; set; } = 320;
}

/// <inheritdoc cref="IConfigService"/>
public sealed class ConfigService : IConfigService
{
    private static readonly string ConfigDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarukoBox");

    private static readonly string ConfigPath = Path.Combine(ConfigDirectory, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>内置 ffmpeg.exe 的期望路径：安装目录下的 ffmpeg\ffmpeg.exe。</summary>
    /// <remarks>
    /// 由安装包构建脚本（build-installer.ps1）捆绑，或由「检查更新」功能下载落盘。
    /// </remarks>
    public static string BundledFfmpegPath =>
        Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");

    /// <summary>内置 ffprobe.exe 的期望路径。</summary>
    public static string BundledFfprobePath =>
        Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffprobe.exe");

    /// <summary>内置 ffmpeg 是否可用。</summary>
    public static bool HasBundledFfmpeg => File.Exists(BundledFfmpegPath);

    /// <summary>内置 ffmpeg 的版本标记（构建/更新时写入 ffmpeg\VERSION；无内置返回空字符串）。</summary>
    public static string GetBundledVersion()
    {
        try
        {
            var marker = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "VERSION");
            return File.Exists(marker) ? File.ReadAllText(marker).Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <inheritdoc/>
    public AppConfig Load()
    {
        AppConfig config;
        try
        {
            if (!File.Exists(ConfigPath))
            {
                config = CreateDefault();
            }
            else
            {
                var json = File.ReadAllText(ConfigPath);
                config = JsonSerializer.Deserialize<AppConfig>(json) ?? CreateDefault();
            }
        }
        catch (Exception ex)
        {
            // 【C9 修复】配置损坏（含写入中断留下的截断 JSON）不再静默归零：
            // 坏文件改名留存并记日志，用户可据此找回原设置，再回退默认。
            try
            {
                File.Move(ConfigPath, $"{ConfigPath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
            }
            catch
            {
                // 留存失败不阻塞回退
            }

            App.LogCrash(ex, "ConfigService.Load: 配置损坏，已留存并回退默认");
            config = CreateDefault();
        }

        // 自动纠偏：内置优先。配置路径失效、指向旧开发路径或内置可用时，
        // 统一重解析出实际生效路径，全应用所有页面无需各自判断。
        RecoverBundledBackup();

        // 【M2 修复】解析结果写到 **不持久化** 的 ResolvedFfmpegPath，
        // 不再覆盖 config.FfmpegPath（否则会被随后的 Save 落盘，销毁用户的手动配置）。
        config.ResolvedFfmpegPath = ResolveFfmpegPath(config.FfmpegPath);
        return config;
    }

    /// <inheritdoc/>
    public void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var json = JsonSerializer.Serialize(config, JsonOptions);
            AtomicWrite(ConfigPath, json);
        }
        catch (Exception ex)
        {
            // 【C7 修复】写入失败（如权限问题、磁盘满）不能完全无感——
            // 配置没存上，用户下次启动会面对"改了又弹回"的困惑。至少留下日志痕迹。
            // 不抛出：保存失败不应阻塞主流程（与既有约定一致）。
            App.LogCrash(ex, "ConfigService.Save");
        }
    }

    // ---------- 会话持久化（保持习惯） ----------

    private static readonly string SessionPath = Path.Combine(ConfigDirectory, "session.json");

    /// <summary>
    /// 加载上次会话快照；文件不存在或解析失败返回 null（调用方用默认值）。
    /// <para>
    /// v1.4.1：SessionState 结构从「扁平字段」改为「嵌套 EncodeSettings」。
    /// 这里识别旧格式（JSON 中没有 "Settings" 节点）并自动迁移，
    /// 避免升级后用户「保持习惯」记住的参数被整体清空。
    /// </para>
    /// </summary>
    public static SessionState? LoadSession()
    {
        try
        {
            if (!File.Exists(SessionPath))
            {
                return null;
            }

            var json = File.ReadAllText(SessionPath);

            if (!json.Contains("\"Settings\"", StringComparison.OrdinalIgnoreCase))
            {
                var legacy = JsonSerializer.Deserialize<SessionState.Legacy>(json);
                return legacy?.ToSessionState();
            }

            return JsonSerializer.Deserialize<SessionState>(json);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>保存会话快照；失败静默忽略（不影响退出流程）。</summary>
    public static void SaveSession(SessionState state)
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            var json = JsonSerializer.Serialize(state, JsonOptions);
            AtomicWrite(SessionPath, json);
        }
        catch
        {
            // 静默忽略
        }
    }

    /// <summary>
    /// 【C9 修复】原子写：先写同目录临时文件，再 Move 覆写目标。
    /// 避免写入过程被中断（关机 / 强杀）时目标文件留下截断内容，导致下次加载反序列化失败。
    /// </summary>
    private static void AtomicWrite(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>构造一份带合理默认值的配置。</summary>
    public static AppConfig CreateDefault()
    {
        return new AppConfig
        {
            FfmpegPath = ResolveFfmpegPath()
        };
    }

    /// <summary>
    /// 更新中断的自愈：UpdateService 替换内置 ffmpeg 时采用「ffmpeg\ → ffmpeg.old → 移入新版」
    /// 流程，若在两步 move 之间被中断，此处按状态恢复或清理备份，保证内置始终可用。
    /// </summary>
    private static void RecoverBundledBackup()
    {
        try
        {
            var current = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
            var backup = current + ".old";
            if (!Directory.Exists(backup))
            {
                return;
            }

            if (!File.Exists(BundledFfmpegPath))
            {
                // 新版未移入：恢复备份的旧版
                Directory.Move(backup, current);
            }
            else
            {
                // 新版已就位：备份是残留，清掉
                Directory.Delete(backup, recursive: true);
            }
        }
        catch
        {
            // 自愈失败不致命，保持现状
        }
    }

    /// <summary>探测 ffmpeg.exe 的默认位置：内置优先，其次 PATH。</summary>
    public static string ResolveFfmpegPath() => ResolveFfmpegPath(null);

    /// <summary>
    /// 解析实际生效的 ffmpeg.exe 路径，优先级：
    /// ① 安装目录内置的 ffmpeg\ffmpeg.exe（开箱即用，随「检查更新」升级）
    /// ② 显式配置且文件存在（用户自定义路径）
    /// ③ PATH 环境变量查找。
    /// </summary>
    /// <param name="configuredPath">用户配置的路径；null 或空表示未配置。</param>
    public static string ResolveFfmpegPath(string? configuredPath)
    {
        // 1) 内置：安装目录下的 ffmpeg\ffmpeg.exe
        var bundled = BundledFfmpegPath;
        if (File.Exists(bundled))
        {
            return bundled;
        }

        // 2) 显式配置且文件存在
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var trimmed = configuredPath.Trim();
            if (File.Exists(trimmed))
            {
                return trimmed;
            }
        }

        // 3) 在 PATH 中查找
        // v1.4.1：原先启动 `where ffmpeg.exe` 子进程。而 Load() 会被 VM 的字段初始化器
        // 与构造函数各调一次，启动阶段就起了好几个子进程；改为纯托管遍历 PATH，
        // 零进程开销、无超时风险、也就不存在子进程被杀软拦截的问题。
        return FindOnPath("ffmpeg.exe");
    }

    /// <summary>
    /// 在 PATH 环境变量列出的目录中查找指定可执行文件（纯托管实现，不起子进程）。
    /// 按 PATH 顺序返回第一个命中的绝对路径；未找到返回空字符串。
    /// </summary>
    private static string FindOnPath(string fileName)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            foreach (var rawDir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0)
                {
                    continue;
                }

                string candidate;
                try
                {
                    candidate = Path.Combine(dir, fileName);
                }
                catch (ArgumentException)
                {
                    continue; // PATH 中含非法字符的目录，跳过
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        catch
        {
            // PATH 查找失败不致命
        }

        return string.Empty;
    }
}
