using System.Text.Json;
using AcceptanceSpecSystem.Core.Matching.Models;
using FluentAssertions;
using Xunit.Abstractions;

namespace AcceptanceSpecSystem.Core.Tests.Evaluation;

/// <summary>
/// 匹配质量离线评测门禁：在 400 条已标注样本上统计误填率与覆盖率。
/// - 后端默认配置、无 LLM：误填必须为 0（确定性规则不得自行填错）。
/// - 其余配置：误填不得高于、正确自动采用不得低于 Fixtures/MatchingQualityBaseline.json 记录的基线，
///   防止匹配规则改动造成质量回退；指标变好后应同步收紧基线。
/// </summary>
public sealed class MatchingQualityEvaluationTests(ITestOutputHelper output)
{
    private const string DeterministicMode = "后端默认配置 · 无 LLM";
    private const string AdversarialMode = "后端默认配置 · LLM 恒判等价（最坏情况）";
    private const string LegacyFrontendMode = "旧前端默认（语义优先 + 高相似0.9）· LLM 恒判不确定";

    [Fact]
    public async Task Evaluate_ShouldNotMisfill_AndShouldNotRegressFromBaseline()
    {
        var datasets = MatchingEvaluationDatasetLoader.LoadAll();
        datasets.Sum(dataset => dataset.Cases.Count).Should().BeGreaterThan(300, "评测集应完整加载");

        var runs = new List<MatchingEvaluationRun>
        {
            await MatchingQualityEvaluator.RunAsync(
                DeterministicMode,
                datasets,
                new MatchingConfig(),
                llm: null),
            await MatchingQualityEvaluator.RunAsync(
                AdversarialMode,
                datasets,
                new MatchingConfig(),
                new ConstantLlmAdjudicationService(LlmEquivalenceVerdict.Equivalent, 1.0)),
            await MatchingQualityEvaluator.RunAsync(
                LegacyFrontendMode,
                datasets,
                new MatchingConfig
                {
                    EnableLlmSemanticPriority = true,
                    LlmSemanticRecallThreshold = 0.5,
                    EmbeddingSemanticAutoApplyThreshold = 0.9
                },
                new ConstantLlmAdjudicationService(LlmEquivalenceVerdict.Uncertain, 0.5))
        };

        var report = MatchingQualityEvaluator.FormatReport(runs);
        output.WriteLine(report);

        var deterministic = runs.Single(run => run.ModeName == DeterministicMode);
        deterministic.TotalMisfill.Should().Be(
            0,
            "后端默认配置下不依赖 LLM 的确定性规则不得自动填错。评测报告：\n{0}",
            report);

        var baseline = LoadBaseline();
        var violations = new List<string>();
        foreach (var run in runs)
        {
            if (!baseline.TryGetValue(run.ModeName, out var expected))
            {
                violations.Add($"缺少基线：\"{run.ModeName}\": {{ \"maxMisfill\": {run.TotalMisfill}, \"minCorrectAutoApply\": {run.TotalCorrectAutoApply} }}");
                continue;
            }

            if (run.TotalMisfill > expected.MaxMisfill)
                violations.Add($"{run.ModeName}：误填 {run.TotalMisfill} 高于基线 {expected.MaxMisfill}");
            if (run.TotalCorrectAutoApply < expected.MinCorrectAutoApply)
                violations.Add($"{run.ModeName}：正确自动采用 {run.TotalCorrectAutoApply} 低于基线 {expected.MinCorrectAutoApply}");
        }

        violations.Should().BeEmpty(
            "匹配质量不得低于基线（指标变好时请同步收紧 Fixtures/MatchingQualityBaseline.json）。评测报告：\n{0}",
            report);
    }

    private static Dictionary<string, BaselineEntry> LoadBaseline()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "AcceptanceSpecSystem.sln")))
            current = current.Parent;

        var path = Path.Combine(
            current?.FullName ?? throw new DirectoryNotFoundException("未找到仓库根目录"),
            "tests", "AcceptanceSpecSystem.Core.Tests", "Fixtures", "MatchingQualityBaseline.json");

        if (!File.Exists(path))
            return [];

        return JsonSerializer.Deserialize<Dictionary<string, BaselineEntry>>(
                   File.ReadAllText(path),
                   new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
               ?? [];
    }

    private sealed class BaselineEntry
    {
        public int MaxMisfill { get; set; }
        public int MinCorrectAutoApply { get; set; }
    }
}
