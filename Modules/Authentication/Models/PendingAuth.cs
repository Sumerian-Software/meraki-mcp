using MerakiMcp.Modules.Authentication.Services;
using MerakiMcp.Modules.Meraki.SignIn;

namespace MerakiMcp.Modules.Authentication.Models;

/// <summary>
/// Tracks a pending sign-in: the MCP client's redirect and PKCE details, plus the half-finished Meraki
/// login while the user enters a verification code.
/// </summary>
internal sealed record PendingAuth : IExpiring {
    public required string ClientRedirectUri { get; init; }
    public string? ClientState { get; init; }
    public required string ClientCodeChallenge { get; init; }
    public required string ClientCode { get; init; }
    public required long Expires { get; init; }
    public bool IsDirectLogin { get; init; }
    /// <summary>OAuth client_id of the requesting MCP client (DCR-issued).</summary>
    public string? ClientId { get; init; }
    /// <summary>RFC 8707 resource indicator bound at authorize time.</summary>
    public string? Resource { get; init; }
    /// <summary>The Meraki login waiting for a verification code; null until the password was accepted.</summary>
    public MerakiSession? Login { get; init; }
    public MerakiCodeSource CodeSource { get; init; }
    /// <summary>The account signing in, so failed codes count against it.</summary>
    public string? Email { get; init; }
}
