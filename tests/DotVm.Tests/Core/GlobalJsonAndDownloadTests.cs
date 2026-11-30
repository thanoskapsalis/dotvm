using DotVm.Core;

namespace DotVm.Tests.Core;

public class GlobalJsonTests
{
    [Fact]
    public void Find_WalksUpToParent()
    {
        using var temp = new TempDir();
        var nested = Directory.CreateDirectory(temp.Combine("a", "b", "c")).FullName;
        File.WriteAllText(temp.Combine("a", "global.json"), """{ "sdk": { "version": "9.0.308" } }""");

        Assert.Equal(temp.Combine("a", "global.json"), GlobalJson.Find(nested));
    }

    [Fact]
    public void Read_ExactVersion_IgnoresRollForwardAndComments()
    {
        using var temp = new TempDir();
        var path = temp.Combine("global.json");
        File.WriteAllText(path, """
            {
              // pinned for CI
              "sdk": { "version": "9.0.308", "rollForward": "latestFeature", },
            }
            """);

        Assert.Equal(SdkVersion.Parse("9.0.308"), GlobalJson.ReadSdkVersion(path));
    }

    [Theory]
    [InlineData("""{ "msbuild-sdks": {} }""")]
    [InlineData("""{ "sdk": { "rollForward": "latestMajor" } }""")]
    [InlineData("""{ "sdk": { "version": "nine" } }""")]
    [InlineData("""{ "sdk": { "version": "11.0.100-rc.2.1" } }""")]
    [InlineData("""not json""")]
    public void Read_Invalid_IsInvalidInput(string content)
    {
        using var temp = new TempDir();
        var path = temp.Combine("global.json");
        File.WriteAllText(path, content);

        Assert.Equal(ExitCodes.InvalidInput, Assert.Throws<DotVmException>(() => GlobalJson.ReadSdkVersion(path)).ExitCode);
    }
}

public class DownloadTests
{
    [Fact]
    public async Task VerifySha512_AcceptsMatchingHash_CaseInsensitive()
    {
        using var temp = new TempDir();
        var path = temp.Combine("file.bin");
        await File.WriteAllTextAsync(path, "hello", TestContext.Current.CancellationToken);
        var hash = await Downloads.ComputeSha512Async(path, TestContext.Current.CancellationToken);

        Assert.Equal("9b71d224bd62f3785d96d46ad3ea3d73319bfbc2890caadae2dff72519673ca72323c3d99ba5c11d7c7acc6e14b8c5da0c4663475c2e5c3adef46f73bcdec043", hash);
        await Downloads.VerifySha512Async(path, hash.ToUpperInvariant(), TestContext.Current.CancellationToken);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task VerifySha512_Mismatch_DeletesFileAndFails()
    {
        using var temp = new TempDir();
        var path = temp.Combine("file.bin");
        await File.WriteAllTextAsync(path, "tampered", TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<DotVmException>(() => Downloads.VerifySha512Async(path, new string('0', 128), TestContext.Current.CancellationToken));
        Assert.Equal(ExitCodes.VerificationFailed, ex.ExitCode);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("http://builds.dotnet.microsoft.com/x.tar.gz")]
    [InlineData("ftp://example.test/x")]
    [InlineData("not a url")]
    public void RequireHttps_RejectsOtherSchemes(string url) =>
        Assert.Equal(ExitCodes.VerificationFailed, Assert.Throws<DotVmException>(() => Downloads.RequireHttps(url)).ExitCode);
}
