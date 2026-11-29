namespace MarukoBox.Services;

/// <summary>
/// 「检测到新版本」系统通知的节流策略：同一版本最多通知若干次，换版本重新计数。
/// 抽成不依赖 WinUI / 磁盘的纯逻辑，供 App 启动检查使用，并由 Harness 直接回归。
/// </summary>
public static class UpdateNotificationPolicy
{
    /// <summary>同一版本最多推送的系统通知次数。</summary>
    public const int MaxNotifyCount = 3;

    /// <summary>
    /// 本次是否应当发送通知，并给出写入配置后的新状态。
    /// </summary>
    /// <param name="notifiedTag">配置里记录的上次通知过的版本 tag。</param>
    /// <param name="notifiedCount">该版本已通知次数。</param>
    /// <param name="currentTag">本次检测到的新版本 tag。</param>
    /// <returns>(是否通知, 应写入配置的 tag, 应写入配置的次数)。</returns>
    public static (bool ShouldNotify, string Tag, int Count) Evaluate(
        string? notifiedTag, int notifiedCount, string currentTag)
    {
        var sameVersion = string.Equals(notifiedTag, currentTag, StringComparison.OrdinalIgnoreCase);
        var count = sameVersion ? Math.Max(0, notifiedCount) : 0;

        if (count >= MaxNotifyCount)
        {
            return (false, sameVersion ? notifiedTag ?? string.Empty : currentTag, count);
        }

        return (true, currentTag, count + 1);
    }
}
