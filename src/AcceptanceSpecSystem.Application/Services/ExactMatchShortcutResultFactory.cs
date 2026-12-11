using AcceptanceSpecSystem.Core.Matching.Models;
using AcceptanceSpecSystem.Core.Matching.Services;

namespace AcceptanceSpecSystem.Application.Services;

/// <summary>
/// 应用层"仅精确匹配 / 全部精确命中"路径的结果构造器。
/// 预览与执行共用同一实现，保证两端对同一行给出一致的匹配结论（执行端放行令牌依赖这一点）。
/// </summary>
internal static class ExactMatchShortcutResultFactory
{
    /// <summary>
    /// 按精确键为每个源行构造匹配结果；未命中的行返回人工确认的空结果。
    /// </summary>
    public static BatchMatchResult BuildBatchResult(
        IReadOnlyList<MatchSource> sources,
        IReadOnlyList<MatchCandidate> candidates,
        MatchingConfig config)
    {
        var lookup = BuildLookup(candidates, config);

        return new BatchMatchResult
        {
            Results = sources
                .Select(source =>
                {
                    var key = BuildLookupKey(source.Project, source.Specification, config);
                    return lookup.TryGetValue(key, out var candidatesForKey)
                        ? CreateExactMatchResult(source, candidatesForKey, config)
                        : CreateNoMatchResult(source, config);
                })
                .ToList()
        };
    }

    /// <summary>
    /// 是否存在精确键未命中的源行（需要进入语义匹配）。
    /// </summary>
    public static bool RequiresSemanticMatching(
        IReadOnlyList<MatchSource> sources,
        IReadOnlyList<MatchCandidate> candidates,
        MatchingConfig config)
    {
        if (sources.Count == 0)
        {
            return false;
        }

        var lookup = BuildLookup(candidates, config);

        return sources.Any(source =>
            !lookup.ContainsKey(BuildLookupKey(source.Project, source.Specification, config)));
    }

    /// <summary>
    /// 构造未命中的空结果（人工确认）。
    /// </summary>
    public static MatchResult CreateNoMatchResult(MatchSource source, MatchingConfig config)
    {
        return new MatchResult
        {
            SourceText = source.CombinedText,
            MinScoreThreshold = config.MinScoreThreshold,
            HighConfidenceThreshold = config.HighConfidenceThreshold,
            Decision = MatchDecision.ManualReview
        };
    }

    private static Dictionary<string, List<MatchCandidate>> BuildLookup(
        IReadOnlyList<MatchCandidate> candidates,
        MatchingConfig config)
    {
        return candidates
            .GroupBy(candidate => BuildLookupKey(candidate.Project, candidate.Specification, config))
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(candidate => HasText(candidate.Acceptance))
                    .ThenByDescending(candidate => HasText(candidate.Remark))
                    .ThenByDescending(candidate => candidate.SpecId)
                    .ToList());
    }

    private static string BuildLookupKey(
        string? project,
        string? specification,
        MatchingConfig config)
    {
        return config.MatchingMode == MatchingMode.SpecificationOnly
            ? MatchingCandidateProvider.BuildCandidateDedupKey(null, specification)
            : MatchingCandidateProvider.BuildCandidateDedupKey(project, specification);
    }

    private static MatchResult CreateExactMatchResult(
        MatchSource source,
        IReadOnlyList<MatchCandidate> candidates,
        MatchingConfig config)
    {
        var candidate = candidates[0];
        var isSpecificationOnly = config.MatchingMode == MatchingMode.SpecificationOnly;
        var hasHistoricalConflict = HistoricalSpecContentConflict.HasConflict(candidates);
        var hasMultipleCandidates = isSpecificationOnly && candidates.Count > 1;
        var requiresManualReview = hasMultipleCandidates || hasHistoricalConflict;
        var showAllCandidates = isSpecificationOnly || hasHistoricalConflict;
        var scoreDetails = new Dictionary<string, double>
        {
            ["Final"] = 1,
            ["Embedding"] = 1,
            ["Exact"] = 1
        };

        var equivalence = new LlmEquivalenceAdjudicationResult
        {
            Verdict = LlmEquivalenceVerdict.Equivalent,
            ReasonType = LlmEquivalenceReasonType.EquivalentExpression,
            Reason = isSpecificationOnly
                ? "规格文本完全一致，已按用户选择的仅规格模式命中"
                : "项目与规格文本完全一致，已直接视为等价",
            Confidence = 1
        };

        var selectionSummary = hasHistoricalConflict
            ? $"历史规格存在 {HistoricalSpecContentConflict.CountDistinctContentVersions(candidates)} 个验收/备注内容不一致的版本，需人工确认"
            : isSpecificationOnly
                ? hasMultipleCandidates
                    ? "规格精确一致，但同规格存在多条候选，需人工确认"
                    : "规格精确一致，按仅规格模式直接命中"
                : "项目与规格精确一致，直接命中";
        var matchBasis = isSpecificationOnly ? MatchBasis.Specification : MatchBasis.ProjectSpecification;

        return new MatchResult
        {
            SourceText = source.CombinedText,
            MatchedText = candidate.CombinedText,
            MatchedSpecId = candidate.SpecId,
            MatchedProject = candidate.Project,
            MatchedSpecification = candidate.Specification,
            MatchedAcceptance = candidate.Acceptance,
            MatchedRemark = candidate.Remark,
            Score = 1,
            EmbeddingScore = 1,
            ScoreDetails = scoreDetails,
            Decision = requiresManualReview ? MatchDecision.ManualReview : MatchDecision.AutoApply,
            SelectionMode = MatchSelectionMode.ExactShortcut,
            SelectionSummary = selectionSummary,
            MatchBasis = matchBasis,
            RecalledCandidateCount = showAllCandidates ? candidates.Count : 1,
            IsAmbiguous = requiresManualReview,
            MinScoreThreshold = config.MinScoreThreshold,
            HighConfidenceThreshold = config.HighConfidenceThreshold,
            LlmEquivalence = equivalence,
            TopCandidates = candidates
                .Take(showAllCandidates ? 3 : 1)
                .Select((item, index) => new MatchCandidateSnapshot
                {
                    Rank = index + 1,
                    SpecId = item.SpecId,
                    Project = item.Project,
                    Specification = item.Specification,
                    Acceptance = item.Acceptance,
                    Remark = item.Remark,
                    Score = 1,
                    EmbeddingScore = 1,
                    ScoreDetails = scoreDetails,
                    SelectionMode = MatchSelectionMode.ExactShortcut,
                    SelectionSummary = isSpecificationOnly
                        ? "规格精确一致"
                        : index == 0
                            ? "项目与规格精确一致，直接命中"
                            : "项目与规格一致的另一历史版本",
                    MatchBasis = matchBasis,
                    LlmEquivalence = index == 0 ? equivalence : null
                })
                .ToList()
        };
    }

    private static bool HasText(string? value)
    {
        return !string.IsNullOrWhiteSpace(value);
    }
}
