using System.Text;
using AcceptanceSpecSystem.Core.Matching.Interfaces;
using AcceptanceSpecSystem.Core.Matching.Models;
using AcceptanceSpecSystem.Core.Matching.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace AcceptanceSpecSystem.Core.Tests.Evaluation;

/// <summary>
/// 单个分类的评测统计。
/// </summary>
public sealed class MatchingCategoryMetrics
{
    public required string Category { get; init; }
    public int PositiveCount { get; set; }
    public int NegativeCount { get; set; }

    /// <summary>应自动采用且正确自动采用的行数。</summary>
    public int CorrectAutoApplyCount { get; set; }

    /// <summary>误填：自动采用了不该采用的行，或自动采用到了错误的历史规格。</summary>
    public int MisfillCount { get; set; }

    public List<string> MisfillCaseIds { get; } = [];

    public double Coverage => PositiveCount == 0 ? 0 : (double)CorrectAutoApplyCount / PositiveCount;
}

/// <summary>
/// 一次评测运行（某种配置）的结果。
/// </summary>
public sealed class MatchingEvaluationRun
{
    public required string ModeName { get; init; }
    public List<MatchingCategoryMetrics> Categories { get; } = [];

    public int TotalCases => Categories.Sum(category => category.PositiveCount + category.NegativeCount);
    public int TotalMisfill => Categories.Sum(category => category.MisfillCount);
    public int TotalPositive => Categories.Sum(category => category.PositiveCount);
    public int TotalCorrectAutoApply => Categories.Sum(category => category.CorrectAutoApplyCount);
    public double MisfillRate => TotalCases == 0 ? 0 : (double)TotalMisfill / TotalCases;
    public double Coverage => TotalPositive == 0 ? 0 : (double)TotalCorrectAutoApply / TotalPositive;
}

/// <summary>
/// 匹配质量离线评测：在已标注样本上统计"误填率"（首要指标，越低越好）与"自动采用覆盖率"。
/// 不依赖外部 AI 服务：Embedding 用确定性的字符 n-gram 代理向量，LLM 用可配置的桩，
/// 因此数值反映的是"确定性规则 + 门禁"的安全性，而不是线上模型的真实效果。
/// </summary>
public static class MatchingQualityEvaluator
{
    public static async Task<MatchingEvaluationRun> RunAsync(
        string modeName,
        IReadOnlyList<MatchingEvaluationDataset> datasets,
        MatchingConfig config,
        ILlmEquivalenceAdjudicationService? llm)
    {
        var run = new MatchingEvaluationRun { ModeName = modeName };
        var metricsByCategory = new Dictionary<string, MatchingCategoryMetrics>(StringComparer.Ordinal);

        foreach (var dataset in datasets)
        {
            var service = new SemanticKernelMatchingService(
                new CharNGramEmbeddingService(),
                NullLogger<SemanticKernelMatchingService>.Instance,
                llmEquivalenceAdjudicationService: llm);

            // 每次运行复制候选，避免 Embedding 缓存写回影响下一种配置。
            var pool = dataset.CandidatePool
                .Select(candidate => new MatchCandidate
                {
                    SpecId = candidate.SpecId,
                    Project = candidate.Project,
                    Specification = candidate.Specification,
                    Acceptance = candidate.Acceptance,
                    Remark = candidate.Remark
                })
                .ToList();

            var batch = await service.BatchMatchAsync(
                dataset.Cases.Select(item => item.Source),
                pool,
                config);

            for (var i = 0; i < dataset.Cases.Count; i++)
            {
                var item = dataset.Cases[i];
                var result = batch.Results[i];
                if (!metricsByCategory.TryGetValue(item.Category, out var metrics))
                {
                    metrics = new MatchingCategoryMetrics { Category = item.Category };
                    metricsByCategory[item.Category] = metrics;
                    run.Categories.Add(metrics);
                }

                var autoApplied = result.Decision == MatchDecision.AutoApply && result.MatchedSpecId.HasValue;
                var correctTarget = result.MatchedSpecId == item.ExpectedSpecId;

                if (item.ExpectAutoApply)
                {
                    metrics.PositiveCount++;
                    if (autoApplied && correctTarget)
                        metrics.CorrectAutoApplyCount++;
                }
                else
                {
                    metrics.NegativeCount++;
                }

                if (autoApplied && (!item.ExpectAutoApply || !correctTarget))
                {
                    metrics.MisfillCount++;
                    metrics.MisfillCaseIds.Add(item.CaseId);
                }
            }
        }

        return run;
    }

    /// <summary>
    /// 输出 Markdown 报告。
    /// </summary>
    public static string FormatReport(IEnumerable<MatchingEvaluationRun> runs)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# 智能填充匹配质量评测（离线）");
        builder.AppendLine();
        builder.AppendLine("误填 = 自动采用了不该采用的行，或自动采用到错误的历史规格；覆盖率 = 应自动采用的行中正确自动采用的比例。");
        builder.AppendLine();

        foreach (var run in runs)
        {
            builder.AppendLine($"## {run.ModeName}");
            builder.AppendLine();
            builder.AppendLine($"总计：{run.TotalCases} 行，误填 {run.TotalMisfill}（{run.MisfillRate:P1}），覆盖率 {run.Coverage:P1}");
            builder.AppendLine();
            builder.AppendLine("| 分类 | 正例 | 反例 | 正确自动采用 | 覆盖率 | 误填 | 误填样本 |");
            builder.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var category in run.Categories.OrderBy(category => category.Category, StringComparer.Ordinal))
            {
                var misfillIds = category.MisfillCaseIds.Count == 0
                    ? "-"
                    : string.Join(", ", category.MisfillCaseIds.Take(8)) + (category.MisfillCaseIds.Count > 8 ? " …" : string.Empty);
                builder.AppendLine(
                    $"| {category.Category} | {category.PositiveCount} | {category.NegativeCount} | " +
                    $"{category.CorrectAutoApplyCount} | {category.Coverage:P0} | {category.MisfillCount} | {misfillIds} |");
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }
}

/// <summary>
/// 确定性代理 Embedding：字符一元 + 二元组哈希到固定维度并做 L2 归一化。
/// 只用于离线评测，近似"字面相似度"，不代表真实语义模型。
/// </summary>
public sealed class CharNGramEmbeddingService : IEmbeddingService
{
    private const int Dimensions = 512;

    public bool IsAvailable => true;

    public Task<float[]> GenerateEmbeddingAsync(string text, int? serviceId = null, CancellationToken cancellationToken = default)
        => Task.FromResult(Embed(text));

    public Task<List<float[]>> GenerateEmbeddingsAsync(IEnumerable<string> texts, int? serviceId = null, CancellationToken cancellationToken = default)
        => Task.FromResult(texts.Select(Embed).ToList());

    public double ComputeSimilarity(float[] embedding1, float[] embedding2)
    {
        if (embedding1.Length != embedding2.Length || embedding1.Length == 0)
            return 0;

        double dot = 0;
        for (var i = 0; i < embedding1.Length; i++)
            dot += embedding1[i] * embedding2[i];

        return Math.Clamp(dot, 0, 1);
    }

    private static float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        var normalized = new string((text ?? string.Empty)
            .ToLowerInvariant()
            .Where(ch => !char.IsWhiteSpace(ch))
            .ToArray());

        for (var i = 0; i < normalized.Length; i++)
        {
            vector[Bucket(normalized.AsSpan(i, 1))] += 1f;
            if (i + 1 < normalized.Length)
                vector[Bucket(normalized.AsSpan(i, 2))] += 1f;
        }

        var norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++)
                vector[i] = (float)(vector[i] / norm);
        }

        return vector;
    }

    private static int Bucket(ReadOnlySpan<char> gram)
    {
        // FNV-1a，保证跨进程稳定（string.GetHashCode 每次进程随机）。
        uint hash = 2166136261;
        foreach (var ch in gram)
        {
            hash ^= ch;
            hash *= 16777619;
        }

        return (int)(hash % Dimensions);
    }
}

/// <summary>
/// 恒定结论的 LLM 等价裁决桩，用于"最坏情况"评测（LLM 总判等价时门禁能否兜住）。
/// </summary>
public sealed class ConstantLlmAdjudicationService(LlmEquivalenceVerdict verdict, double confidence)
    : ILlmEquivalenceAdjudicationService
{
    public Task<LlmEquivalenceAdjudicationResult?> AdjudicateAsync(
        LlmEquivalenceAdjudicationRequest request,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult<LlmEquivalenceAdjudicationResult?>(new LlmEquivalenceAdjudicationResult
        {
            Verdict = verdict,
            ReasonType = verdict == LlmEquivalenceVerdict.Equivalent
                ? LlmEquivalenceReasonType.EquivalentExpression
                : LlmEquivalenceReasonType.Uncertain,
            Confidence = confidence,
            Reason = "评测桩"
        });
    }

    public bool TryParseAdjudicationResult(string raw, out LlmEquivalenceAdjudicationResult result)
    {
        result = null!;
        return false;
    }
}
