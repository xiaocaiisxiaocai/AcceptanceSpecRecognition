namespace AcceptanceSpecSystem.Application.Options;

public sealed class AiServiceReadinessOptions
{
    public const string SectionName = "AiServiceReadiness";

    /// <summary>
    /// 不可用与检测中等非可用状态的有效期（秒），到期后由查询重新探测。
    /// </summary>
    public int StatusTtlSeconds { get; set; } = 30;

    /// <summary>
    /// 已确认可用状态的复检间隔（秒）。到期后查询仍返回可用，并在后台静默复检一次。
    /// </summary>
    public int AvailableRefreshSeconds { get; set; } = 180;

    public int ProbeTimeoutSeconds { get; set; } = 20;

    public int MaxConcurrentProbes { get; set; } = 2;

    public bool PreloadOnStartup { get; set; } = true;
}
