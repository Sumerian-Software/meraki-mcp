using System.Net;
using MerakiMcp.Modules.Meraki.Services;
using Xunit;

namespace MerakiMcp.Tests;

public class MerakiResponseSanitizerTests {
    [Fact]
    public void SafeFailureMessage_omits_upstream_body() {
        var msg = MerakiResponseSanitizer.SafeFailureMessage("API GET /devices", HttpStatusCode.BadRequest);
        Assert.Equal("API GET /devices failed (400).", msg);
        Assert.DoesNotContain("administrator", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(400, """{"errors":["'vlan' is out of range","Name is required"]}""", "'vlan' is out of range; Name is required")]
    [InlineData(400, """{"message":"Bad port"}""", "Bad port")]
    [InlineData(400, "Plain reason", "Plain reason")]
    [InlineData(400, "<html>Bad request</html>", null)]
    [InlineData(400, """{"unknown":"shape"}""", null)]
    [InlineData(500, """{"errors":["internal detail"]}""", null)]
    public void Only_the_readable_reason_of_a_4xx_reaches_the_user(int status, string body, string? expected) =>
        Assert.Equal(expected, MerakiResponseSanitizer.ClientErrorMessage((HttpStatusCode)status, body));

    [Fact]
    public void Secrets_echoed_in_an_error_are_masked() {
        var message = MerakiResponseSanitizer.ClientErrorMessage(HttpStatusCode.BadRequest,
            """{"errors":["psk=hunter2 is too short","Bearer abc.def refused"]}""");

        Assert.DoesNotContain("hunter2", message, StringComparison.Ordinal);
        Assert.DoesNotContain("abc.def", message, StringComparison.Ordinal);
        Assert.Contains("too short", message, StringComparison.Ordinal);
    }
}
