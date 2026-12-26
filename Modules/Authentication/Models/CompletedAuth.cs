using MerakiMcp.Modules.Authentication.Services;

namespace MerakiMcp.Modules.Authentication.Models;

/// <summary>
/// A finished Meraki sign-in waiting behind a short-lived authorization code.
/// </summary>
internal sealed class CompletedAuth : IExpiring {
    /// <summary>The serialized <see cref="Meraki.SignIn.MerakiSession"/>.</summary>
    public required string Credential { get; init; }
    public string? Principal { get; init; }
    public required string ClientCodeChallenge { get; init; }
    public required long Expires { get; init; }
    public string? ClientId { get; init; }
    public string? ClientRedirectUri { get; init; }
    /// <summary>RFC 8707 resource indicator bound at authorize time.</summary>
    public string? Resource { get; init; }
}
