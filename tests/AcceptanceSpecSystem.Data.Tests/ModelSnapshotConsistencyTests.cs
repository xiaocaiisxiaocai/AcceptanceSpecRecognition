using AcceptanceSpecSystem.Data.Context;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace AcceptanceSpecSystem.Data.Tests;

/// <summary>
/// 迁移快照必须与当前 EF 模型一致：手写/合并迁移时漏改快照会让下一次 <c>migrations add</c> 生成多余变更。
/// 只做模型比较，不连接数据库。
/// </summary>
public class ModelSnapshotConsistencyTests
{
    [Fact]
    public void 迁移快照应与当前模型一致()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(
                "Server=127.0.0.1;Database=snapshot_check;User=test;Password=test;",
                new MySqlServerVersion(new Version(8, 0, 36)))
            .Options;
        using var context = new AppDbContext(options);

        var migrationsAssembly = ((IInfrastructure<IServiceProvider>)context).Instance
            .GetService(typeof(IMigrationsAssembly)) as IMigrationsAssembly;
        var differ = ((IInfrastructure<IServiceProvider>)context).Instance
            .GetService(typeof(IMigrationsModelDiffer)) as IMigrationsModelDiffer;
        var designTimeModel = ((IInfrastructure<IServiceProvider>)context).Instance
            .GetService(typeof(IDesignTimeModel)) as IDesignTimeModel;
        var initializer = ((IInfrastructure<IServiceProvider>)context).Instance
            .GetService(typeof(IModelRuntimeInitializer)) as IModelRuntimeInitializer;

        var snapshotModel = migrationsAssembly!.ModelSnapshot!.Model;
        if (snapshotModel is IMutableModel mutable)
        {
            snapshotModel = mutable.FinalizeModel();
        }

        snapshotModel = initializer!.Initialize(snapshotModel);

        var operations = differ!.GetDifferences(
            snapshotModel.GetRelationalModel(),
            designTimeModel!.Model.GetRelationalModel());

        operations.Should().BeEmpty(
            "快照与模型不一致：{0}",
            string.Join("; ", operations.Select(operation => operation.GetType().Name)));
    }
}
