using System.Reflection;
using AcceptanceSpecSystem.Api.Controllers;
using FluentAssertions;

namespace AcceptanceSpecSystem.Api.Tests;

/// <summary>
/// 轮询类 GET 借用 AuditOperation 仅为覆盖权限码，不应每次成功都写审计日志。
/// </summary>
public class PollingEndpointAuditTests
{
    [Theory]
    [InlineData(typeof(MatchingTaskController), "GetStatus", "matching")]
    [InlineData(typeof(MatchingPreviewController), "GetBatchPreviewProgress", "matching")]
    [InlineData(typeof(SpecCleanupController), "GetScanStatus", "spec-cleanup")]
    public void PollingEndpoints_ShouldUseReadPermissionWithoutSuccessAudit(
        Type controllerType,
        string actionName,
        string resource)
    {
        var method = controllerType.GetMethod(actionName, BindingFlags.Public | BindingFlags.Instance);

        method.Should().NotBeNull();
        method!.GetCustomAttributes<AuditOperationAttribute>(inherit: true)
            .Should().ContainSingle(attribute =>
                attribute.Operation == "read" &&
                attribute.Resource == resource &&
                !attribute.RecordSuccessful);
    }
}
