using Lod.EmailManagement.Mcp.Configuration;

namespace Lod.EmailManagement.Mcp.Tests;

public sealed class ApplicationVersionTests
{
    [Fact]
    public void Format_SemVerWithFullCommitSha_ReturnsVersionAndShortSha()
    {
        string result = ApplicationVersion.Format("1.0.4+acdc7cb10c1648f408d9c6c8deec91c21c69d6cf");

        Assert.Equal("v1.0.4 (acdc7cb)", result);
    }

    [Theory]
    [InlineData("v1.0.4+acdc7cb10c1648f408d9c6c8deec91c21c69d6cf")]
    [InlineData("V1.0.4+acdc7cb10c1648f408d9c6c8deec91c21c69d6cf")]
    public void Format_LeadingVPrefix_DoesNotDoublePrefix(string informationalVersion)
    {
        string result = ApplicationVersion.Format(informationalVersion);

        Assert.Equal("v1.0.4 (acdc7cb)", result);
    }

    [Fact]
    public void Format_PrereleaseWithCommitSha_PreservesPrereleaseAndShortSha()
    {
        string result = ApplicationVersion.Format("1.0.4-rc.1+acdc7cb10c1648f408d9c6c8deec91c21c69d6cf");

        Assert.Equal("v1.0.4-rc.1 (acdc7cb)", result);
    }

    [Fact]
    public void Format_BuildMetadataFollowedByCommitSha_ExtractsCommitSha()
    {
        string result = ApplicationVersion.Format("1.0.4+build.42.acdc7cb10c1648f408d9c6c8deec91c21c69d6cf");

        Assert.Equal("v1.0.4 (acdc7cb)", result);
    }

    [Fact]
    public void Format_UppercaseCommitSha_NormalizesToLowercase()
    {
        string result = ApplicationVersion.Format("1.0.4+ACDC7CB10C1648F408D9C6C8DEEC91C21C69D6CF");

        Assert.Equal("v1.0.4 (acdc7cb)", result);
    }

    [Fact]
    public void Format_NoBuildMetadata_ReturnsVersionOnly()
    {
        string result = ApplicationVersion.Format("1.0.4");

        Assert.Equal("v1.0.4", result);
    }

    [Fact]
    public void Format_NonHexBuildMetadata_IgnoresMetadata()
    {
        string result = ApplicationVersion.Format("1.0.4+build.nightly");

        Assert.Equal("v1.0.4", result);
    }

    [Fact]
    public void Format_NullOrWhitespaceInformationalVersion_FallsBackToAssemblyVersion()
    {
        Assert.Equal("v1.2", ApplicationVersion.Format(null, new Version(1, 2)));
        Assert.Equal("v1.2.3", ApplicationVersion.Format("   ", new Version(1, 2, 3, 0)));
        Assert.Equal("v1.2.3.4", ApplicationVersion.Format(string.Empty, new Version(1, 2, 3, 4)));
    }

    [Fact]
    public void Format_BothNull_ReturnsEmptyString()
    {
        Assert.Equal(string.Empty, ApplicationVersion.Format(null, null));
    }

    [Fact]
    public void Current_ReturnsPrefixedVersion()
    {
        Assert.False(string.IsNullOrWhiteSpace(ApplicationVersion.Current));
        Assert.StartsWith("v", ApplicationVersion.Current, StringComparison.Ordinal);
    }
}
