using AcceptanceSpecSystem.Application.Services;
using AcceptanceSpecSystem.Core.Matching.Models;
using FluentAssertions;

namespace AcceptanceSpecSystem.Api.Tests;

/// <summary>
/// 应用层精确匹配结果构造器：历史规格内容冲突转人工（预览与执行共用）。
/// </summary>
public sealed class ExactMatchShortcutResultFactoryTests
{
    [Fact]
    public void BuildBatchResult_WhenExactCandidatesHaveConflictingAcceptance_ShouldRequireManualReview()
    {
        var result = ExactMatchShortcutResultFactory.BuildBatchResult(
            [new MatchSource { Project = "绝缘", Specification = "绝缘电阻测试" }],
            [
                new MatchCandidate { SpecId = 1, Project = "绝缘", Specification = "绝缘电阻测试", Acceptance = "≥10MΩ" },
                new MatchCandidate { SpecId = 2, Project = "绝缘", Specification = "绝缘电阻测试", Acceptance = "≥20MΩ" }
            ],
            new MatchingConfig());

        var match = result.Results.Should().ContainSingle().Subject;
        match.Decision.Should().Be(MatchDecision.ManualReview);
        match.IsAmbiguous.Should().BeTrue();
        match.SelectionSummary.Should().Contain("历史规格存在 2 个");
        match.TopCandidates.Should().HaveCount(2);
        match.RecalledCandidateCount.Should().Be(2);
    }

    [Fact]
    public void BuildBatchResult_WhenExactCandidatesAreConsistent_ShouldAutoApplyWithSingleCandidate()
    {
        var result = ExactMatchShortcutResultFactory.BuildBatchResult(
            [new MatchSource { Project = "绝缘", Specification = "绝缘电阻测试" }],
            [
                new MatchCandidate { SpecId = 1, Project = "绝缘", Specification = "绝缘电阻测试", Acceptance = "≥10MΩ" },
                new MatchCandidate { SpecId = 2, Project = "绝缘", Specification = "绝缘电阻测试", Acceptance = "≥10MΩ", Remark = "复测" }
            ],
            new MatchingConfig());

        var match = result.Results.Should().ContainSingle().Subject;
        match.Decision.Should().Be(MatchDecision.AutoApply);
        match.IsAmbiguous.Should().BeFalse();
        match.SelectionSummary.Should().Be("项目与规格精确一致，直接命中");
        match.TopCandidates.Should().ContainSingle();
        match.MatchedSpecId.Should().Be(2, "内容更完整（带备注）的记录优先");
    }

    [Fact]
    public void BuildBatchResult_WhenNoExactCandidate_ShouldReturnManualReviewWithoutMatch()
    {
        var result = ExactMatchShortcutResultFactory.BuildBatchResult(
            [new MatchSource { Project = "绝缘", Specification = "耐压测试" }],
            [new MatchCandidate { SpecId = 1, Project = "绝缘", Specification = "绝缘电阻测试", Acceptance = "OK" }],
            new MatchingConfig());

        var match = result.Results.Should().ContainSingle().Subject;
        match.MatchedSpecId.Should().BeNull();
        match.Decision.Should().Be(MatchDecision.ManualReview);
    }
}
