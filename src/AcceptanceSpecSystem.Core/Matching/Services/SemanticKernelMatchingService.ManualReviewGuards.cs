using AcceptanceSpecSystem.Core.Matching.Interfaces;
using AcceptanceSpecSystem.Core.Matching.Models;

namespace AcceptanceSpecSystem.Core.Matching.Services;

/// <summary>
/// 强制人工确认守卫：快捷层歧义与历史规格内容冲突。
/// 写入 <see cref="EvaluatedCandidate.ForcedManualReviewReason"/> 后，
/// <see cref="DetermineDecision"/> 在任何模式下都会先返回人工确认。
/// </summary>
public partial class SemanticKernelMatchingService : IMatchingService
{
    private const string ShortcutAmbiguityReason = "同规格存在多条候选，需人工确认";

    /// <summary>
    /// 快捷层（精确/规范化/近似）命中后的强制人工守卫。
    /// </summary>
    private static void ApplyShortcutManualReviewGuard(
        EvaluatedCandidate primary,
        IReadOnlyList<MatchCandidate> candidatesForKey,
        bool isAmbiguous,
        bool hasHistoricalConflict)
    {
        if (hasHistoricalConflict)
        {
            var reason = BuildHistoricalConflictReason(candidatesForKey);
            primary.ForcedManualReviewReason = reason;
            primary.SelectionSummary = reason;
            return;
        }

        if (isAmbiguous)
        {
            primary.ForcedManualReviewReason = ShortcutAmbiguityReason;
        }
    }

    /// <summary>
    /// Embedding 召回路径的历史冲突守卫：Top-K 中与最佳候选规范化键相同、但验收/备注内容冲突的候选
    /// 说明历史数据存在分歧（同文本不同内容的候选 Embedding 完全相同，排序先后没有意义），强制人工。
    /// </summary>
    private bool ApplyRecalledHistoricalConflictGuard(
        EvaluatedCandidate best,
        IReadOnlyList<EvaluatedCandidate> orderedCandidates,
        MatchingConfig config)
    {
        if (orderedCandidates.Count < 2)
        {
            return false;
        }

        var bestKey = BuildCanonicalMatchKey(best.Candidate.Project, best.Candidate.Specification, config);
        if (string.IsNullOrEmpty(bestKey))
        {
            return false;
        }

        var sameKeyCandidates = new List<MatchCandidate> { best.Candidate };
        foreach (var other in orderedCandidates)
        {
            if (ReferenceEquals(other, best))
            {
                continue;
            }

            var otherKey = BuildCanonicalMatchKey(other.Candidate.Project, other.Candidate.Specification, config);
            if (string.Equals(bestKey, otherKey, StringComparison.Ordinal))
            {
                sameKeyCandidates.Add(other.Candidate);
            }
        }

        if (sameKeyCandidates.Count < 2 || !HistoricalSpecContentConflict.HasConflict(sameKeyCandidates))
        {
            return false;
        }

        var reason = BuildHistoricalConflictReason(sameKeyCandidates);
        best.ForcedManualReviewReason = reason;
        best.SelectionSummary = AppendReason(best.SelectionSummary, reason);
        return true;
    }

    private static string BuildHistoricalConflictReason(IReadOnlyList<MatchCandidate> candidates)
    {
        var versionCount = HistoricalSpecContentConflict.CountDistinctContentVersions(candidates);
        return $"历史规格存在 {versionCount} 个验收/备注内容不一致的版本，需人工确认";
    }
}
