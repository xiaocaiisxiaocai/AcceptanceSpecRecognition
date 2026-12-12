using System.Text.RegularExpressions;
using AcceptanceSpecSystem.Data.Context;
using AcceptanceSpecSystem.Data.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AcceptanceSpecSystem.Data.Tests;

/// <summary>
/// AppDbContext 忽略了 EF 告警 10622（必需关系的主端带全局查询过滤器而从属端没有）。
/// 这里用白名单把该忽略限定在已评估的关系上，并确保白名单关系不会被经导航加载。
/// </summary>
public sealed class RequiredRelationshipQueryFilterTests
{
    /// <summary>
    /// 已评估可接受的关系：MatchingFillTask 仅按 SourceFileId 标量引用 WordFile，
    /// 且文件删除清理必须能看到引用它的任务，因此任务不能带同款软删除过滤。
    /// </summary>
    private static readonly string[] ReviewedRelationships = ["MatchingFillTask -> WordFile"];

    [Fact]
    public void RequiredRelationshipsToFilteredPrincipals_ShouldMatchReviewedAllowList()
    {
        using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"required-filter-{Guid.NewGuid():N}")
                .Options);
        var model = context.GetService<IDesignTimeModel>().Model;

        var risky = model.GetEntityTypes()
            .SelectMany(entityType => entityType.GetForeignKeys())
            .Where(foreignKey =>
                foreignKey.IsRequired &&
                foreignKey.PrincipalEntityType.GetQueryFilter() != null &&
                foreignKey.DeclaringEntityType.GetQueryFilter() == null)
            .Select(foreignKey =>
                $"{foreignKey.DeclaringEntityType.ClrType.Name} -> {foreignKey.PrincipalEntityType.ClrType.Name}")
            .Distinct()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        risky.Should().BeEquivalentTo(
            ReviewedRelationships,
            "新的必需关系若指向带全局过滤的实体，须评估过滤导致的数据缺失后再加入白名单，或为从属端补齐过滤");
    }

    [Fact]
    public void MatchingFillTaskSourceFileNavigation_ShouldNotBeUsedOutsideModelConfiguration()
    {
        var sourceRoot = Path.Combine(TestPathHelper.GetRepositoryRoot(), "src");
        var navigationUsage = new Regex(@"\.SourceFile\b(?!Id|Name)", RegexOptions.CultureInvariant);

        var offenders = Directory
            .EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
                !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}") &&
                !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                !path.EndsWith($"{Path.DirectorySeparatorChar}AppDbContext.cs", StringComparison.Ordinal))
            .Where(path => navigationUsage.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(sourceRoot, path))
            .ToArray();

        offenders.Should().BeEmpty(
            "WordFile 带软删除过滤，经 MatchingFillTask.SourceFile 导航加载会在文件删除中被静默过滤；请改用 SourceFileId 查询");
    }
}
