using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MarukoBox.Services;

/// <summary>
/// 安装包变体元数据。自动更新时按「当前安装的是哪个变体」选对应资产、从 Release 正文取对应哈希行。
/// 数据驱动：未来新增变体（x86 / 便携版等）只加一条记录，不改选择逻辑。
/// <para>
/// 【LEGACY v1.13.0 移除】<see cref="AssetPrefix"/> 的两种取值与 <see cref="LegacySelectAssetIndex"/>
/// 是为了让老客户端（≤v1.11.1）在 v1.12.0 的三包混排里仍能选到原 x64/arm64 包；
/// 届时统一改为新前缀并删掉旧选择函数与 <c>installer-variant.txt</c> 缺失回落。
/// </para>
/// </summary>
public sealed record InstallerVariant(
    string Id,
    string AssetPrefix,
    bool IsArm64,
    string HashLinePattern,
    string DisplayName);

/// <summary>变体注册表与纯逻辑选择（零 WinUI 依赖，Harness 直接复用）。</summary>
public static class InstallerVariants
{
    public const string X64 = "x64";
    public const string Arm64 = "arm64";
    public const string NoDotNetX64 = "nodotnet-x64";

    /// <summary>安装目录里的变体标记文件；Inno 安装时写入，内容为一个 Id。</summary>
    public const string MarkerFileName = "installer-variant.txt";

    // 【LEGACY v1.13.0】前两条沿用 MarukoBoxSetup 前缀——老客户端只认这个前缀，
    // 换前缀会让老用户升级时找不到包。第三条用独立前缀，老客户端看不见，不会误选。
    public static readonly IReadOnlyList<InstallerVariant> All = new[]
    {
        new InstallerVariant(X64, "MarukoBoxSetup", false,
            "安装包", "x64（自包含）"),
        new InstallerVariant(Arm64, "MarukoBoxSetup", true,
            @"ARM64[ \t]+安装包", "ARM64（自包含）"),
        new InstallerVariant(NoDotNetX64, "MarukoBoxFwSetup", false,
            @"无\.NET[ \t]+安装包", "x64（不自带 .NET）"),
    };

    /// <summary>按 Id 查变体；未知 Id 返回 null（调用方决定回落策略）。</summary>
    public static InstallerVariant? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        foreach (var v in All)
        {
            if (string.Equals(v.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) return v;
        }
        return null;
    }

    /// <summary>
    /// 从资产名列表里按变体精确挑包：前缀 + .exe + ARM64 特征三者全匹配才算。
    /// 无 .NET 版用独立前缀，老客户端的 MarukoBoxSetup 前缀匹配天然排除它。
    /// </summary>
    public static int SelectAssetIndex(IReadOnlyList<string> names, InstallerVariant variant)
    {
        for (var i = 0; i < names.Count; i++)
        {
            var n = names[i];
            if (string.IsNullOrEmpty(n)) continue;
            if (!n.StartsWith(variant.AssetPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (IsArm64Name(n) != variant.IsArm64) continue;
            return i;
        }
        return -1;
    }

    /// <summary>资产名是否为 ARM64 变体（含 "-arm64"，大小写不敏感）。</summary>
    public static bool IsArm64Name(string? name) =>
        !string.IsNullOrEmpty(name) &&
        name.Contains("-arm64", StringComparison.OrdinalIgnoreCase);

    /// <summary>正文里该变体对应的哈希行正则（行首锚定，杜绝 x64 行误配）。</summary>
    public static string HashPattern(InstallerVariant variant) =>
        @"^[ \t]*" + variant.HashLinePattern + @"[ \t]*SHA-?256[ \t]*[:：][ \t]*([0-9a-fA-F]{64})";

    /// <summary>
    /// 判定当前安装的变体：优先读 <paramref name="baseDirectory"/> 下的标记文件；
    /// 文件缺失或内容非法时按进程架构回落（兼容老安装与绿色版）。
    /// 【LEGACY v1.13.0】标记缺失回落可删，届时要求标记文件必须存在。
    /// </summary>
    public static InstallerVariant DetectCurrent(string baseDirectory, string processArchitecture)
    {
        try
        {
            var path = Path.Combine(baseDirectory ?? string.Empty, MarkerFileName);
            if (File.Exists(path))
            {
                var id = File.ReadAllText(path).Trim();
                var found = Find(id);
                if (found is not null) return found;
            }
        }
        catch
        {
            // 标记读取失败不阻断更新，继续回落
        }

        return string.Equals(processArchitecture, "Arm64", StringComparison.OrdinalIgnoreCase)
            ? Find(Arm64)!
            : Find(X64)!;
    }

    /// <summary>
    /// 【LEGACY v1.13.0 移除】老客户端的选包规则：MarukoBoxSetup 前缀 + 按架构取第一个。
    /// 仅供回归断言「老规则在三包混排下仍选对」，新代码不再调用。
    /// </summary>
    public static int LegacySelectAssetIndex(IReadOnlyList<string> names, string currentArchitecture)
    {
        var candidates = new List<int>();
        for (var i = 0; i < names.Count; i++)
        {
            var n = names[i];
            if (n is not null &&
                n.StartsWith("MarukoBoxSetup", StringComparison.OrdinalIgnoreCase) &&
                n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(i);
            }
        }
        if (candidates.Count == 0) return -1;

        var wantArm64 = string.Equals(currentArchitecture, "Arm64", StringComparison.OrdinalIgnoreCase);
        foreach (var i in candidates)
        {
            if (IsArm64Name(names[i]) == wantArm64) return i;
        }
        return candidates[0];
    }
}
