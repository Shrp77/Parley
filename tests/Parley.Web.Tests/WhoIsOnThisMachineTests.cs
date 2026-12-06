using System.Net;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Parley.Web.Tests;

/// <summary>
/// Which requests count as the person at this machine, whom the folder limit never holds (exchange 119).
/// </summary>
/// <remarks>
/// Review, lens 3 run 1 on 30c92fc5: every other-device test sent a forwarder's header, so the host-name and address tests
/// could be deleted with every test still green. Each is held alone here.
/// </remarks>
[Unit]
public sealed class WhoIsOnThisMachineTests
{
    private static DefaultHttpContext Request(string host, IPAddress? from = null, string? header = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Host = host;
        context.Connection.RemoteIpAddress = from;

        if (header is not null)
        {
            context.Request.Headers[header] = "1";
        }

        return context;
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST:5280")]
    [InlineData("127.0.0.1:5280")]
    [InlineData("[::1]:5280")]
    public void A_loopback_name_from_a_loopback_address_is_this_machine(string host)
    {
        Assert.True(FolderLimit.FromThisMachine(Request(host, IPAddress.Loopback)));
        Assert.True(FolderLimit.FromThisMachine(Request(host, IPAddress.IPv6Loopback)));
    }

    [Theory]
    [InlineData("tablet.example.ts.net")]
    [InlineData("devbox")]
    [InlineData("192.0.2.10:5280")]
    public void Any_other_name_is_another_device_even_from_loopback(string host)
    {
        Assert.False(FolderLimit.FromThisMachine(Request(host, IPAddress.Loopback)));
    }

    [Fact]
    public void A_loopback_name_from_another_address_is_another_device()
    {
        Assert.False(FolderLimit.FromThisMachine(Request("localhost", IPAddress.Parse("192.0.2.10"))));
    }

    [Theory]
    [InlineData("Forwarded")]
    [InlineData("X-Forwarded-For")]
    [InlineData("X-Forwarded-Host")]
    [InlineData("X-Forwarded-Proto")]
    [InlineData("X-Real-IP")]
    [InlineData("Tailscale-User-Login")]
    public void A_forwarders_header_is_another_device(string header)
    {
        Assert.False(FolderLimit.FromThisMachine(Request("localhost", IPAddress.Loopback, header)));
    }
}
