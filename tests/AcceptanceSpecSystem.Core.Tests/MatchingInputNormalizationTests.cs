using AcceptanceSpecSystem.Core.Matching.Services;
using FluentAssertions;

namespace AcceptanceSpecSystem.Core.Tests;

/// <summary>LLM 置信度与数字千分位/小数逗号的规整，防止错误数值绕过冲突与置信度门槛。</summary>
public class MatchingInputNormalizationTests
{
    [Theory]
    [InlineData(0.85, 0.85)]
    [InlineData(85, 0.85)]
    [InlineData(100, 1.0)]
    [InlineData(1000, 1.0)]
    [InlineData(-3, 0.0)]
    [InlineData(double.NaN, 0.0)]
    public void NormalizeConfidence_ShouldTreatPercentValuesAsPercent(double raw, double expected)
    {
        LlmMatchingAssistService.NormalizeConfidence(raw).Should().BeApproximately(expected, 1e-9);
    }

    [Theory]
    [InlineData("1,000", "1000")]
    [InlineData("12,345.6", "12345.6")]
    [InlineData("0,5", "0.5")]
    [InlineData("3.14", "3.14")]
    public void NormalizeDecimalSeparator_ShouldDistinguishThousandsFromDecimalComma(string raw, string expected)
    {
        SpecCanonicalizer.NormalizeDecimalSeparator(raw).Should().Be(expected);
    }
}
