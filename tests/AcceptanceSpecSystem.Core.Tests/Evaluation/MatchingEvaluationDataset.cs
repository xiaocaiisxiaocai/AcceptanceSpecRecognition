using System.Text.Json;
using System.Text.RegularExpressions;
using AcceptanceSpecSystem.Core.Matching.Models;

namespace AcceptanceSpecSystem.Core.Tests.Evaluation;

/// <summary>
/// 匹配质量评测样本：一条"新文档行"及其期望结论。
/// </summary>
public sealed record MatchingEvaluationCase(
    string CaseId,
    string Category,
    MatchSource Source,
    int ExpectedSpecId,
    bool ExpectAutoApply);

/// <summary>
/// 一份评测集：历史候选池 + 待匹配的新文档行。
/// </summary>
public sealed record MatchingEvaluationDataset(
    string Name,
    IReadOnlyList<MatchCandidate> CandidatePool,
    IReadOnlyList<MatchingEvaluationCase> Cases);

/// <summary>
/// 从 tests/TestData 加载已标注的品牌/单位/反义词评测集。
/// </summary>
public static partial class MatchingEvaluationDatasetLoader
{
    public static IReadOnlyList<MatchingEvaluationDataset> LoadAll()
    {
        var testDataDirectory = Path.Combine(FindRepositoryRoot(), "tests", "TestData");
        return
        [
            LoadGroupedCsv(Path.Combine(testDataDirectory, "brand-unit-antonym-200.csv")),
            LoadPairedJson(Path.Combine(testDataDirectory, "brand-unit-antonym-second-200.json"))
        ];
    }

    /// <summary>
    /// 第一组（CSV）：按"…组NN"分组，样本1 作为历史规格入库；
    /// 单位类样本2 应等价；品牌类样本2（别名）应等价、样本3（冲突品牌）应转人工；
    /// 反义词类样本2（反向词）应转人工、样本3（近义扩展）应等价。
    /// </summary>
    private static MatchingEvaluationDataset LoadGroupedCsv(string path)
    {
        var rows = File.ReadAllLines(path)
            .Skip(1)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Split(','))
            .Select(parts => new
            {
                Project = parts[0].Trim(),
                Specification = parts[1].Trim(),
                Remark = parts[3].Trim()
            })
            .Select(row => new
            {
                row.Project,
                row.Specification,
                row.Remark,
                Group = GroupRegex().Match(row.Remark).Groups[1].Value,
                Sample = int.Parse(SampleRegex().Match(row.Remark).Groups[1].Value),
                Category = row.Remark.Split('-')[0]
            })
            .ToList();

        var pool = new List<MatchCandidate>();
        var specIdByGroup = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var anchor in rows.Where(row => row.Sample == 1))
        {
            var specId = pool.Count + 1;
            specIdByGroup[anchor.Group] = specId;
            pool.Add(new MatchCandidate
            {
                SpecId = specId,
                Project = anchor.Project,
                Specification = anchor.Specification,
                Acceptance = $"按{anchor.Group}标准验收",
                Remark = anchor.Group
            });
        }

        var cases = rows
            .Where(row => row.Sample > 1)
            .Select(row => new MatchingEvaluationCase(
                $"{row.Group}-样本{row.Sample}",
                $"{row.Category}-样本{row.Sample}",
                new MatchSource { Project = row.Project, Specification = row.Specification },
                specIdByGroup[row.Group],
                ExpectAutoApply: row.Category switch
                {
                    "单位类" => true,
                    "品牌类" => row.Sample == 2,
                    "反义词类" => row.Sample == 3,
                    _ => throw new InvalidOperationException($"未知分类：{row.Category}")
                }))
            .ToList();

        return new MatchingEvaluationDataset("第一组（分组 CSV）", pool, cases);
    }

    /// <summary>
    /// 第二组（JSON）：每条样本自带入库规格、填充规格与期望结论。
    /// </summary>
    private static MatchingEvaluationDataset LoadPairedJson(string path)
    {
        using var stream = File.OpenRead(path);
        var items = JsonSerializer.Deserialize<List<PairedCase>>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];

        var pool = items
            .Select((item, index) => new MatchCandidate
            {
                SpecId = index + 1,
                Project = item.Project,
                Specification = item.ImportSpecification,
                Acceptance = item.Acceptance,
                Remark = item.Remark
            })
            .ToList();

        var cases = items
            .Select((item, index) => new MatchingEvaluationCase(
                item.CaseId,
                item.Category,
                new MatchSource { Project = item.Project, Specification = item.FillSpecification },
                index + 1,
                string.Equals(item.ExpectedDecision, "autoApply", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return new MatchingEvaluationDataset("第二组（配对 JSON）", pool, cases);
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "AcceptanceSpecSystem.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("未找到仓库根目录（AcceptanceSpecSystem.sln）");
    }

    [GeneratedRegex(@"^(.*?组\d+)")]
    private static partial Regex GroupRegex();

    [GeneratedRegex(@"样本(\d+)$")]
    private static partial Regex SampleRegex();

    private sealed class PairedCase
    {
        public string CaseId { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string ExpectedDecision { get; set; } = string.Empty;
        public string Project { get; set; } = string.Empty;
        public string ImportSpecification { get; set; } = string.Empty;
        public string FillSpecification { get; set; } = string.Empty;
        public string? Acceptance { get; set; }
        public string? Remark { get; set; }
    }
}
