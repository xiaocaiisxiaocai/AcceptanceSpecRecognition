using AcceptanceSpecSystem.Core.Matching.Models;

namespace AcceptanceSpecSystem.Core.Matching.Services;

/// <summary>
/// 历史规格内容冲突判定。
/// 同一匹配键（项目+规格或仅规格）下，若两条历史记录的验收或备注双方都有内容且归一后不同，
/// 说明历史数据对"该填什么"存在分歧，系统不能替用户静默选一条，必须转人工确认。
/// 一方为空不算冲突：空值只是信息缺失，保留内容更完整的一条即可。
/// </summary>
public static class HistoricalSpecContentConflict
{
    /// <summary>
    /// 判断两条候选的验收或备注是否存在内容冲突。
    /// </summary>
    public static bool Conflicts(MatchCandidate left, MatchCandidate right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        return FieldConflicts(left.Acceptance, right.Acceptance) ||
               FieldConflicts(left.Remark, right.Remark);
    }

    /// <summary>
    /// 判断候选集合内是否存在任意一对内容冲突的候选。
    /// </summary>
    public static bool HasConflict(IReadOnlyList<MatchCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        for (var i = 0; i < candidates.Count; i++)
        {
            for (var j = i + 1; j < candidates.Count; j++)
            {
                if (Conflicts(candidates[i], candidates[j]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 统计候选集合中内容互不一致的版本数（用于提示文案）。
    /// </summary>
    public static int CountDistinctContentVersions(IReadOnlyList<MatchCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return KeepConflictingVersions(candidates).Count;
    }

    /// <summary>
    /// 冲突保留去重：输入须已按优先级排好序（内容更完整、更新的在前）。
    /// 依次保留与所有已保留候选都冲突的记录；与任一已保留候选内容一致（或仅缺字段）的记录视为重复丢弃。
    /// </summary>
    public static List<T> KeepConflictingVersions<T>(IEnumerable<T> orderedCandidates, Func<T, MatchCandidate> selector)
    {
        ArgumentNullException.ThrowIfNull(orderedCandidates);
        ArgumentNullException.ThrowIfNull(selector);

        var kept = new List<T>();
        foreach (var item in orderedCandidates)
        {
            var candidate = selector(item);
            if (kept.TrueForAll(existing => Conflicts(selector(existing), candidate)))
            {
                kept.Add(item);
            }
        }

        return kept;
    }

    /// <summary>
    /// 冲突保留去重（<see cref="MatchCandidate"/> 版本）。
    /// </summary>
    public static List<MatchCandidate> KeepConflictingVersions(IEnumerable<MatchCandidate> orderedCandidates)
    {
        return KeepConflictingVersions(orderedCandidates, candidate => candidate);
    }

    /// <summary>
    /// 内容归一：去首尾空白并折叠连续空白，比较时忽略大小写（OK/ok 不算冲突）。
    /// </summary>
    public static string NormalizeContent(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return string.Join(" ", value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool FieldConflicts(string? left, string? right)
    {
        var normalizedLeft = NormalizeContent(left);
        var normalizedRight = NormalizeContent(right);
        return normalizedLeft.Length > 0 &&
               normalizedRight.Length > 0 &&
               !string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }
}
