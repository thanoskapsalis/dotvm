using DotVm.Core;

namespace DotVm.Tests.Core;

public class VersionSpecTests
{
    [Fact]
    public void Parse_Exact()
    {
        var spec = Assert.IsType<VersionSpec.Exact>(VersionSpec.Parse("10.0.303"));
        Assert.Equal(SdkVersion.Parse("10.0.303"), spec.Version);
    }

    [Fact]
    public void Parse_Major()
    {
        var spec = Assert.IsType<VersionSpec.Major>(VersionSpec.Parse("9"));
        Assert.Equal(9, spec.Value);
    }

    [Theory]
    [InlineData("10.0.3xx")]
    [InlineData("10.0.3XX")]
    public void Parse_FeatureBand(string text)
    {
        var spec = Assert.IsType<VersionSpec.FeatureBand>(VersionSpec.Parse(text));
        Assert.Equal((10, 0, 3), (spec.MajorVersion, spec.Minor, spec.Band));
        Assert.Equal("10.0.3xx", spec.ToString());
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("LTS")]
    [InlineData("nightly")]
    [InlineData("11@latest")]
    [InlineData("10@nightly")]
    [InlineData("11.0.100-rc.2.25502.107")]
    public void Parse_RejectsUnsupportedForms(string text)
    {
        var ex = Assert.Throws<DotVmException>(() => VersionSpec.Parse(text));
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Contains("stable", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("10.0")]
    [InlineData("ten")]
    [InlineData("10.0.30x")]
    [InlineData("10.0.3xxx")]
    public void Parse_RejectsGarbage(string text)
    {
        var ex = Assert.Throws<DotVmException>(() => VersionSpec.Parse(text));
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Theory]
    [InlineData("10", "10.0.303", true)]
    [InlineData("10", "10.0.100-rc.1.1", false)]
    [InlineData("10", "9.0.303", false)]
    [InlineData("10.0.3xx", "10.0.399", true)]
    [InlineData("10.0.3xx", "10.0.400", false)]
    [InlineData("10.0.303", "10.0.303", true)]
    [InlineData("10.0.303", "10.0.304", false)]
    public void Matches(string spec, string version, bool expected) =>
        Assert.Equal(expected, VersionSpec.Parse(spec).Matches(SdkVersion.Parse(version)));

    [Fact]
    public void ParseExact_RequiresFullVersion()
    {
        Assert.Equal(SdkVersion.Parse("9.0.308"), VersionSpec.ParseExact("9.0.308"));
        Assert.Equal(ExitCodes.InvalidInput, Assert.Throws<DotVmException>(() => VersionSpec.ParseExact("9")).ExitCode);
    }
}
