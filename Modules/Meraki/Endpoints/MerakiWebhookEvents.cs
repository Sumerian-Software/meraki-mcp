using System.Text.Json;

namespace MerakiMcp.Modules.Meraki.Endpoints;

/// <summary>The parts of a Meraki webhook this server acts on.</summary>
internal sealed record MerakiWebhookEvent(string? SharedSecret, string? OrganizationId, string? NetworkId, string? DeviceSerial, string? AlertTypeId) {
    private const int MaxIdLength = 64;

    // https://developer.cisco.com/meraki/webhooks/ documents the default payload template these fields come from.
    internal static MerakiWebhookEvent? Parse(byte[] body) {
        try {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            return root.ValueKind != JsonValueKind.Object
                ? null
                : new MerakiWebhookEvent(
                    Text(root, "sharedSecret"), Id(root, "organizationId"), Id(root, "networkId"), Id(root, "deviceSerial"), Id(root, "alertTypeId"));
        } catch (JsonException) {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Id(JsonElement root, string name) =>
        Text(root, name)?.Trim() is { Length: > 0 and <= MaxIdLength } id && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? id : null;
}
