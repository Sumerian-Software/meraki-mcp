using System.Text.Json.Serialization;

namespace MerakiMcp.Modules.Authentication.Models;

/// <summary>
/// Per-session record. Credential is the user's Meraki session (held server-side, never exposed).
/// McpRefreshToken is the opaque rotating refresh credential we hand out to the MCP client; it is distinct
/// from the bearer access token so a stolen bearer cannot be replayed at /token.
/// </summary>
internal sealed record UserTokenEntry {
    [JsonPropertyName("credential")]
    public required string Credential { get; init; }

    [JsonPropertyName("session_id")]
    public string SessionId { get; init; } = string.Empty;

    [JsonPropertyName("created_at")]
    public long CreatedAt { get; init; }

    /// <summary>The Meraki user who signed in.</summary>
    [JsonPropertyName("principal")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Principal { get; init; }

    /// <summary>The OAuth client the session was issued to; only that client may redeem its refresh token.</summary>
    [JsonPropertyName("client_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClientId { get; init; }

    /// <summary>Created by the desktop /login page; stdio mode acts only as one of these.</summary>
    [JsonPropertyName("desktop")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Desktop { get; init; }

    [JsonPropertyName("server_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ServerVersion { get; init; }

    [JsonPropertyName("access_expires_at")]
    public long AccessExpiresAt { get; init; }

    [JsonPropertyName("access_token_hash")]
    public string? AccessTokenHash { get; init; }

    [JsonPropertyName("mcp_refresh_token_hash")]
    public string? McpRefreshTokenHash { get; init; }

    [JsonPropertyName("rotated_refresh_token_hashes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RotatedRefreshTokenHashes { get; init; }

    /// <summary>Raw refresh token from entries written before tokens were hashed; read only to migrate them.</summary>
    [JsonPropertyName("mcp_refresh_token")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyMcpRefreshToken { get; init; }

    [JsonIgnore]
    internal bool IsLegacy => string.IsNullOrEmpty(SessionId);
}
