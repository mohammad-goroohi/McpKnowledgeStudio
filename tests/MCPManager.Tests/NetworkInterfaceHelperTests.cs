using System.Net;
using MCPManager.Core.Services;
using MCPManager.Core.Utilities;

namespace MCPManager.Tests;

public class NetworkInterfaceHelperTests
{
    [Theory]
    [InlineData("192.168.1.50", true)]
    [InlineData("10.0.0.15", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("", false)]
    [InlineData("not-an-ip", false)]
    public void TryParseNonLoopbackIpv4_ValidatesCorrectly(string input, bool expected)
    {
        bool actual = NetworkInterfaceHelper.TryParseNonLoopbackIpv4(input, out _);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void IsLoopbackLocalAddress_DistinguishesLoopbackFromLanIp()
    {
        Assert.True(NetworkInterfaceHelper.IsLoopbackLocalAddress(IPAddress.Loopback, IPAddress.Loopback));
        Assert.True(NetworkInterfaceHelper.IsLoopbackLocalAddress(IPAddress.IPv6Loopback, IPAddress.IPv6Loopback));
        Assert.False(NetworkInterfaceHelper.IsLoopbackLocalAddress(IPAddress.Parse("192.168.1.50"), IPAddress.Loopback));
    }

    [Theory]
    [InlineData("/mcp/kb/api-guide", true, "api-guide")]
    [InlineData("/mcp/kb/api-guide/", true, "api-guide")]
    [InlineData("/mcp", false, "")]
    [InlineData("/health", false, "")]
    [InlineData("/mcp/kb/", false, "")]
    [InlineData("/mcp/kb/a/b", false, "")]
    public void TryExtractPerKbSlugFromPath_ParsesPathsAccurately(string path, bool expectedMatch, string expectedSlug)
    {
        bool matched = McpHostService.TryExtractPerKbSlugFromPath(path, out var slug);
        Assert.Equal(expectedMatch, matched);
        Assert.Equal(expectedSlug, slug);
    }
}
