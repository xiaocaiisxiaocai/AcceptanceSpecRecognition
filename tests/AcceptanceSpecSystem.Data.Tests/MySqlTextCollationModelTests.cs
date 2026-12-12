using System.Text.RegularExpressions;
using AcceptanceSpecSystem.Data;
using AcceptanceSpecSystem.Data.Context;
using AcceptanceSpecSystem.Data.Migrations;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AcceptanceSpecSystem.Data.Tests;

/// <summary>
/// 不连接 MySQL，直接用 Pomelo 生成当前模型的建表 DDL，确保每个文本列与每张表都显式带
/// utf8mb4_unicode_ci，防止新增列再落到 MySQL 8 的 utf8mb4_0900_ai_ci。
/// 真实 MySQL 上的结果由 MySqlProductionContractTests 在 CI 中兜底验证。
/// </summary>
public sealed class MySqlTextCollationModelTests
{
    private const string ExpectedCollation = "utf8mb4_unicode_ci";

    [Fact]
    public void MySqlModel_ShouldDeclareUnicodeCollationForEveryTextColumnAndTable()
    {
        var sql = GenerateCreateScriptForCurrentModel();

        var textColumnsWithCharset = Regex.Matches(sql, @"`\w+` [^,\n]*CHARACTER SET utf8mb4[^,\n]*");
        textColumnsWithCharset.Should().NotBeEmpty("模型中存在文本列");
        textColumnsWithCharset
            .Select(match => match.Value)
            .Where(column => !column.Contains($"COLLATE {ExpectedCollation}", StringComparison.Ordinal))
            .Should().BeEmpty("文本列必须显式使用 {0}，否则 MySQL 8 会落到 utf8mb4_0900_ai_ci", ExpectedCollation);

        var tableOptions = Regex.Matches(sql, @"\n\) (?<options>[^;]*);")
            .Select(match => match.Groups["options"].Value)
            .ToArray();
        tableOptions.Should().NotBeEmpty();
        tableOptions.Should().OnlyContain(
            options => options.Contains($"COLLATE={ExpectedCollation}", StringComparison.Ordinal),
            "新建表的默认排序规则也必须是 {0}", ExpectedCollation);
    }

    [Fact]
    public void NonMySqlModel_ShouldNotCarryMySqlCollation()
    {
        using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"collation-model-{Guid.NewGuid():N}")
                .Options);

        context.GetService<IDesignTimeModel>().Model.GetCollation().Should().BeNull(
            "SQLite 等测试 provider 不支持 utf8mb4_unicode_ci，排序规则声明只能在 MySQL provider 下生效");
    }

    [Fact]
    public void TextColumnCollationMigration_ShouldCoverEveryTableCreatedOrAlteredAfterDatabaseCollationMigration()
    {
        EnforceTextColumnCollation.AffectedTables.Should().BeEquivalentTo(
        [
            "AcceptanceSpecCleanupDeletionRecords",
            "AcceptanceSpecCleanupScanItems",
            "AcceptanceSpecCleanupScans",
            "AcceptanceSpecContentVersions",
            "AcceptanceSpecReferenceEvents",
            "AcceptanceSpecs",
            "DocumentImportExecutions",
            "DocumentTemplateRegions",
            "ExecutionHistoryRecords",
            "WordFiles"
        ]);
        DatabaseInitializer.ClassifyMigration(DatabaseInitializer.ControlledTextColumnCollationMigrationId)
            .Should().Be(DatabaseMigrationRisk.Destructive, "整表重建只能在维护窗口受控执行");
    }

    private static string GenerateCreateScriptForCurrentModel()
    {
        using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseMySql(
                    "Server=localhost;Database=collation_model_test;User=test;Password=test;",
                    new MySqlServerVersion(new Version(8, 0, 36)))
                .Options);

        var model = context.GetService<IDesignTimeModel>().Model;
        var operations = context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(null, model.GetRelationalModel());
        var commands = context.GetService<IMigrationsSqlGenerator>().Generate(operations, model);
        return string.Join("\n", commands.Select(command => command.CommandText));
    }
}
