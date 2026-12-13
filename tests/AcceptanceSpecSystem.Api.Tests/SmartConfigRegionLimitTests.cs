using System.Reflection;
using AcceptanceSpecSystem.Application;
using AcceptanceSpecSystem.Application.Services;
using FluentAssertions;

namespace AcceptanceSpecSystem.Api.Tests;

public class SmartConfigRegionLimitTests
{
    [Fact]
    public void ValidateSubmittedRegions_WhenRegionCountExceedsLimit_ShouldReject()
    {
        var regions = Enumerable.Range(0, SmartConfigurationAppService.MaxConfirmRegionCount + 1)
            .Select(index => new SmartConfigurationConfirmRegion { RegionIndex = index, DataEndRowIndex = index + 10 })
            .ToList();
        var method = typeof(SmartConfigurationAppService).GetMethod(
            "ValidateSubmittedRegions", BindingFlags.NonPublic | BindingFlags.Static)!;

        var act = () => method.Invoke(null, [regions]);

        act.Should().Throw<TargetInvocationException>()
            .WithInnerException<ApplicationServiceException>()
            .Where(ex => ex.Code == 400 && ex.Message.Contains("数据区域数量"));
    }
}
