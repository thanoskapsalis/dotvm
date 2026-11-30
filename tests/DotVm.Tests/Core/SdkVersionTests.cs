using DotVm.Core;

namespace DotVm.Tests.Core;

public class SdkVersionTests
{
    [Theory]
    [InlineData("10.0.303", 10, 0, 303, null)]
    [InlineData("9.0.100", 9, 0, 100, null)]
    [InlineData("3.1.426", 3, 1, 426, null)]
    [InlineData("11.0.100-rc.2.25502.107", 11, 0, 100, "rc.2.25502.107")]
    [InlineData(" 8.0.404 ", 8, 0, 404, null)]
    [InlineData("8.0.404+abc", 8, 0, 404, null)]
    public void TryParse_ValidVersions(string text, int major, int minor, int patch, string? pre)
    {
        Assert.True(SdkVersion.TryParse(text, out var v));
        Assert.Equal(major, v.Major);
        Assert.Equal(minor, v.Minor);
        Assert.Equal(patch, v.Patch);
        Assert.Equal(pre, v.Prerelease);
    }

    [Theory]
    [InlineData("")]
    [InlineData("10")]
    [InlineData("10.0")]
    [InlineData("10.0.3xx")]
    [InlineData("10.0.303.1")]
    [InlineData("v10.0.303")]
    [InlineData("10.0.303-")]
    [InlineData("-1.0.0")]
    [InlineData("a.b.c")]
    public void TryParse_InvalidVersions(string text) => Assert.False(SdkVersion.TryParse(text, out _));

    [Fact]
    public void FeatureBand_IsHundredsDigit()
    {
        Assert.Equal(3, SdkVersion.Parse("10.0.303").FeatureBand);
        Assert.Equal(1, SdkVersion.Parse("9.0.112").FeatureBand);
    }

    [Theory]
    [InlineData("10.0.303", "10.0.304")]
    [InlineData("9.0.999", "10.0.100")]
    [InlineData("10.0.199", "10.0.200")]
    [InlineData("11.0.100-preview.7.1", "11.0.100-rc.1.1")]
    [InlineData("11.0.100-rc.1.25451.107", "11.0.100-rc.2.25502.107")]
    [InlineData("11.0.100-rc.2", "11.0.100")]
    [InlineData("11.0.100-rc.2.9", "11.0.100-rc.2.10")]
    public void Ordering(string lower, string higher)
    {
        Assert.True(SdkVersion.Parse(lower) < SdkVersion.Parse(higher));
        Assert.True(SdkVersion.Parse(higher) > SdkVersion.Parse(lower));
    }

    [Fact]
    public void Equality_And_ToString_RoundTrip()
    {
        Assert.Equal(SdkVersion.Parse("10.0.303"), SdkVersion.Parse("10.0.303"));
        Assert.Equal("11.0.100-rc.2.25502.107", SdkVersion.Parse("11.0.100-rc.2.25502.107").ToString());
        Assert.Equal("10.0", SdkVersion.Parse("10.0.303").Channel);
    }
}
