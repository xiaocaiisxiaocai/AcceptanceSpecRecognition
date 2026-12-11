using AcceptanceSpecSystem.Core.Matching.Interfaces;
using AcceptanceSpecSystem.Core.Matching.Models;
using AcceptanceSpecSystem.Core.Matching.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace AcceptanceSpecSystem.Core.Tests;

/// <summary>
/// 历史规格内容冲突与快捷层强制人工门禁回归测试
/// （OpenSpec: update-smart-fill-historical-conflict-gates）。
/// </summary>
public class HistoricalConflictMatchingTests
{
    // ── 冲突判定规则 ──────────────────────────────────────────

    [Fact]
    public void Conflicts_WhenAcceptanceDiffers_ShouldBeTrue()
    {
        HistoricalSpecContentConflict.Conflicts(
                Candidate(1, acceptance: "≥10MΩ"),
                Candidate(2, acceptance: "≥20MΩ"))
            .Should().BeTrue();
    }

    [Fact]
    public void Conflicts_WhenRemarkDiffers_ShouldBeTrue()
    {
        HistoricalSpecContentConflict.Conflicts(
                Candidate(1, acceptance: "OK", remark: "按A机型"),
                Candidate(2, acceptance: "OK", remark: "按B机型"))
            .Should().BeTrue();
    }

    [Fact]
    public void Conflicts_WhenOneSideIsEmpty_ShouldBeFalse()
    {
        HistoricalSpecContentConflict.Conflicts(
                Candidate(1, acceptance: "OK"),
                Candidate(2, acceptance: "  "))
            .Should().BeFalse();
    }

    [Fact]
    public void Conflicts_WhenOnlyCaseOrWhitespaceDiffers_ShouldBeFalse()
    {
        HistoricalSpecContentConflict.Conflicts(
                Candidate(1, acceptance: "ok", remark: "目视  检查"),
                Candidate(2, acceptance: " OK ", remark: "目视 检查"))
            .Should().BeFalse();
    }

    [Fact]
    public void KeepConflictingVersions_ShouldDropDuplicatesAndKeepConflicts()
    {
        var ordered = new List<MatchCandidate>
        {
            Candidate(1, acceptance: "OK", remark: "复核"),
            Candidate(2, acceptance: "OK"),          // 与 1 一致（仅缺备注）→ 重复
            Candidate(3, acceptance: null),          // 全空 → 重复
            Candidate(4, acceptance: "NG需返工")      // 与 1 冲突 → 保留
        };

        var kept = HistoricalSpecContentConflict.KeepConflictingVersions(ordered);

        kept.Select(candidate => candidate.SpecId).Should().Equal(1, 4);
    }

    // ── 精确层 ────────────────────────────────────────────────

    [Fact]
    public async Task BatchMatch_ExactShortcutWithConflictingHistory_ShouldRequireManualReview()
    {
        var service = CreateService(embeddingSimilarity: 1.0);

        var result = await service.BatchMatchAsync(
            [new MatchSource { Project = "绝缘", Specification = "绝缘电阻测试" }],
            [
                Candidate(1, "绝缘", "绝缘电阻测试", acceptance: "≥10MΩ"),
                Candidate(2, "绝缘", "绝缘电阻测试", acceptance: "≥20MΩ")
            ],
            new MatchingConfig { MinScoreThreshold = 0.0 });

        result.Results.Should().ContainSingle();
        var match = result.Results[0];
        match.Decision.Should().Be(MatchDecision.ManualReview);
        match.IsAmbiguous.Should().BeTrue();
        match.SelectionSummary.Should().Contain("历史规格存在 2 个");
        match.TopCandidates.Select(candidate => candidate.SpecId).Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public async Task BatchMatch_ExactShortcutWithConsistentDuplicates_ShouldStillAutoApply()
    {
        var service = CreateService(embeddingSimilarity: 1.0);

        var result = await service.BatchMatchAsync(
            [new MatchSource { Project = "绝缘", Specification = "绝缘电阻测试" }],
            [
                Candidate(1, "绝缘", "绝缘电阻测试", acceptance: "≥10MΩ"),
                Candidate(2, "绝缘", "绝缘电阻测试", acceptance: "≥10MΩ", remark: "复测")
            ],
            new MatchingConfig { MinScoreThreshold = 0.0 });

        result.Results.Should().ContainSingle();
        result.Results[0].Decision.Should().Be(MatchDecision.AutoApply);
        result.Results[0].IsAmbiguous.Should().BeFalse();
    }

    [Fact]
    public async Task BatchMatch_ExactShortcutConflict_SemanticPriorityShouldNotOverride()
    {
        var service = CreateService(
            embeddingSimilarity: 1.0,
            llmVerdict: LlmEquivalenceVerdict.Equivalent,
            llmConfidence: 1.0);

        var result = await service.BatchMatchAsync(
            [new MatchSource { Project = "绝缘", Specification = "绝缘电阻测试" }],
            [
                Candidate(1, "绝缘", "绝缘电阻测试", acceptance: "≥10MΩ"),
                Candidate(2, "绝缘", "绝缘电阻测试", acceptance: "≥20MΩ")
            ],
            new MatchingConfig
            {
                MinScoreThreshold = 0.0,
                EnableLlmSemanticPriority = true,
                LlmSemanticRecallThreshold = 0.5
            });

        result.Results[0].Decision.Should().Be(MatchDecision.ManualReview);
    }

    // ── 规范化层 ──────────────────────────────────────────────

    [Fact]
    public async Task BatchMatch_CanonicalShortcutWithConflictingHistory_ShouldRequireManualReview()
    {
        var service = CreateService(embeddingSimilarity: 0.5);

        var result = await service.BatchMatchAsync(
            [new MatchSource { Project = "功率要求", Specification = "功率等于7.5kW" }],
            [
                Candidate(1, "功率要求", "功率等于7500W", acceptance: "按铭牌核对"),
                Candidate(2, "功率要求", "功率等于7500W", acceptance: "实测功率不低于额定值")
            ],
            new MatchingConfig { MinScoreThreshold = 0.0 });

        result.Results.Should().ContainSingle();
        result.Results[0].Decision.Should().Be(MatchDecision.ManualReview);
        result.Results[0].IsAmbiguous.Should().BeTrue();
        result.Results[0].SelectionSummary.Should().Contain("历史规格存在");
    }

    // ── 快捷层歧义在语义优先模式下不得被绕过 ─────────────────

    [Fact]
    public async Task BatchMatch_SpecificationOnlyAmbiguity_SemanticPriorityShouldStillRequireManualReview()
    {
        var service = CreateService(
            embeddingSimilarity: 1.0,
            llmVerdict: LlmEquivalenceVerdict.Equivalent,
            llmConfidence: 1.0);

        var result = await service.BatchMatchAsync(
            [new MatchSource { Project = "任意", Specification = "外观无划伤" }],
            [
                Candidate(1, "项目A", "外观无划伤", acceptance: "OK"),
                Candidate(2, "项目B", "外观无划伤", acceptance: "OK")
            ],
            new MatchingConfig
            {
                MinScoreThreshold = 0.0,
                MatchingMode = MatchingMode.SpecificationOnly,
                EnableLlmSemanticPriority = true,
                LlmSemanticRecallThreshold = 0.5
            });

        result.Results.Should().ContainSingle();
        result.Results[0].IsAmbiguous.Should().BeTrue();
        result.Results[0].Decision.Should().Be(MatchDecision.ManualReview);
    }

    // ── Embedding 召回路径 ────────────────────────────────────

    [Fact]
    public async Task BatchMatch_RecalledCandidatesWithConflictingHistory_ShouldRequireManualReviewWithoutLlm()
    {
        var llm = new CountingLlmAdjudicationService(LlmEquivalenceVerdict.Equivalent, 1.0);
        var service = new SemanticKernelMatchingService(
            new FixedSimilarityEmbeddingService(0.98),
            NullLogger<SemanticKernelMatchingService>.Instance,
            llmEquivalenceAdjudicationService: llm);

        var result = await service.BatchMatchAsync(
            [new MatchSource { Project = "设备", Specification = "需具备过载保护" }],
            [
                Candidate(1, "设备", "应具备过载保护功能", acceptance: "功能测试通过"),
                Candidate(2, "设备", "应具备过载保护功能", acceptance: "查看出厂报告")
            ],
            new MatchingConfig
            {
                MinScoreThreshold = 0.0,
                RecallTopK = 2,
                EnableLlmSemanticPriority = true,
                LlmSemanticRecallThreshold = 0.5,
                EmbeddingSemanticAutoApplyThreshold = 0.9
            });

        result.Results.Should().ContainSingle();
        result.Results[0].Decision.Should().Be(MatchDecision.ManualReview);
        result.Results[0].IsAmbiguous.Should().BeTrue();
        result.Results[0].SelectionSummary.Should().Contain("历史规格存在");
        llm.CallCount.Should().Be(0, "历史内容冲突无法由 LLM 决定采用哪个版本，不应调用 LLM");
    }

    // ── 测试辅助 ──────────────────────────────────────────────

    private static MatchCandidate Candidate(
        int specId,
        string project = "项目",
        string specification = "规格",
        string? acceptance = null,
        string? remark = null)
    {
        return new MatchCandidate
        {
            SpecId = specId,
            Project = project,
            Specification = specification,
            Acceptance = acceptance,
            Remark = remark
        };
    }

    private static SemanticKernelMatchingService CreateService(
        double embeddingSimilarity,
        LlmEquivalenceVerdict? llmVerdict = null,
        double llmConfidence = 0)
    {
        ILlmEquivalenceAdjudicationService? llm = llmVerdict.HasValue
            ? new CountingLlmAdjudicationService(llmVerdict.Value, llmConfidence)
            : null;

        return new SemanticKernelMatchingService(
            new FixedSimilarityEmbeddingService(embeddingSimilarity),
            NullLogger<SemanticKernelMatchingService>.Instance,
            llmEquivalenceAdjudicationService: llm);
    }

    private sealed class FixedSimilarityEmbeddingService : IEmbeddingService
    {
        private readonly double _similarity;

        public FixedSimilarityEmbeddingService(double similarity) => _similarity = similarity;

        public bool IsAvailable => true;

        public Task<float[]> GenerateEmbeddingAsync(string text, int? serviceId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new[] { 1f });

        public Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, int? serviceId = null, CancellationToken cancellationToken = default)
            => Task.FromResult(texts.Select(_ => new[] { 1f }).ToList());

        public double ComputeSimilarity(float[] embedding1, float[] embedding2) => _similarity;
    }

    private sealed class CountingLlmAdjudicationService : ILlmEquivalenceAdjudicationService
    {
        private readonly LlmEquivalenceVerdict _verdict;
        private readonly double _confidence;
        private int _callCount;

        public CountingLlmAdjudicationService(LlmEquivalenceVerdict verdict, double confidence)
        {
            _verdict = verdict;
            _confidence = confidence;
        }

        public int CallCount => Volatile.Read(ref _callCount);

        public Task<LlmEquivalenceAdjudicationResult?> AdjudicateAsync(
            LlmEquivalenceAdjudicationRequest request,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult<LlmEquivalenceAdjudicationResult?>(new LlmEquivalenceAdjudicationResult
            {
                Verdict = _verdict,
                ReasonType = _verdict == LlmEquivalenceVerdict.Equivalent
                    ? LlmEquivalenceReasonType.EquivalentExpression
                    : LlmEquivalenceReasonType.Uncertain,
                Confidence = _confidence,
                Reason = "测试桩"
            });
        }

        public bool TryParseAdjudicationResult(string raw, out LlmEquivalenceAdjudicationResult result)
        {
            result = null!;
            return false;
        }
    }
}
