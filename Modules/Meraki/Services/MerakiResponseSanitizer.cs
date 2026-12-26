using System.Net;
using MerakiMcp.Modules.Common;
using MerakiMcp.Modules.Common.Security;
using MerakiMcp.Modules.Common.Models;

namespace MerakiMcp.Modules.Meraki.Services;

/// <summary>
/// Prevents Meraki upstream response bodies (PII, token fragments)
/// from reaching logs, browser pages, or MCP tool output.
/// </summary>
internal static class MerakiResponseSanitizer {
    internal static string SafeFailureMessage(string operation, HttpStatusCode status) =>
        $"{operation} failed ({(int)status}).";

    internal static MerakiApiException ApiException(string operation, HttpStatusCode status) =>
        new(SafeFailureMessage(operation, status), status);

    internal const string ForbiddenReason =
        "the signed-in user's Meraki role doesn't allow this, or the organization doesn't.";

    internal static MerakiApiException ApiException(string operation, HttpStatusCode status, string? body) =>
        (ClientErrorMessage(status, body) ?? (status == HttpStatusCode.Forbidden ? ForbiddenReason : null)) is { } reason
            ? new($"{operation} failed ({(int)status}): {reason}", status)
            : ApiException(operation, status);

    internal const int MaxClientErrorChars = 300;
    private const int MaxPlainTextBody = 1000;

    /// <summary>
    /// The human message from a 4xx body: Meraki's <c>{"errors":["…"]}</c>, a JSON string, <c>message</c> or <c>error</c>
    /// of a JSON object, or short plain text. Never HTML, other JSON, stack traces or anything from a 5xx.
    /// </summary>
    internal static string? ClientErrorMessage(HttpStatusCode status, string? body) {
        if ((int)status is < 400 or >= 500 || string.IsNullOrWhiteSpace(body)) {
            return null;
        }
        var text = body.Trim();
        return CleanReason(text[0] is '{' or '[' or '"' ? JsonMessage(text) : PlainText(text));
    }

    private static string? CleanReason(string? message) {
        if (string.IsNullOrWhiteSpace(message)) {
            return null;
        }
        var clean = string.Join(' ', RedactText(LogValue.Clean(message.Replace("\n", " ", StringComparison.Ordinal)))
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length == 0 ? null
            : clean.Length <= MaxClientErrorChars ? clean
            : clean[..MaxClientErrorChars].TrimEnd() + "…";
    }

    private static string? JsonMessage(string text) {
        try {
            var json = System.Text.Json.JsonElement.Parse(text);
            return json.ValueKind switch {
                System.Text.Json.JsonValueKind.String => PlainText(json.GetString() ?? ""),
                System.Text.Json.JsonValueKind.Object => ErrorList(json) ?? json.EnumerateObject()
                    .Where(p => p.Name is "message" or "error" && p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                    .Select(p => p.Value.GetString())
                    .FirstOrDefault(),
                _ => null
            };
        } catch (System.Text.Json.JsonException) {
            return null;
        }
    }

    private static string? ErrorList(System.Text.Json.JsonElement json) {
        if (!json.TryGetProperty("errors", out var errors) || errors.ValueKind != System.Text.Json.JsonValueKind.Array) {
            return null;
        }
        var messages = errors.EnumerateArray()
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String)
            .Select(e => e.GetString())
            .ToList();
        return messages.Count == 0 ? null : string.Join("; ", messages);
    }

    private static string? PlainText(string text) {
        if (text.Length > MaxPlainTextBody || text.StartsWith('<')
            || text.Contains("<html", StringComparison.OrdinalIgnoreCase) || text.Contains("<!doctype", StringComparison.OrdinalIgnoreCase)) {
            return null;
        }
        var stack = text.IndexOf("   at ", StringComparison.Ordinal);
        return stack >= 0 ? text[..stack] : text;
    }

    private static readonly System.Text.RegularExpressions.Regex BearerPattern = new(
        @"(?i)\bbearer\s+\S+", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly System.Text.RegularExpressions.Regex JwtPattern = new(
        @"\beyJ[\w-]+\.[\w-]+\.[\w-]*", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly System.Text.RegularExpressions.Regex LongTokenPattern = new(
        @"[A-Za-z0-9+/=_-]{40,}", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly System.Text.RegularExpressions.Regex AssignmentPattern = new(
        """(?<key>[A-Za-z_][A-Za-z0-9_-]*)(?<sep>"?\s*[:=]\s*"?)(?<value>[^\s",;&]+)""",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Masks values of secret-like keys, bearer tokens, JWTs and long token-like runs in free text.</summary>
    internal static string RedactText(string text) {
        var masked = AssignmentPattern.Replace(text, m => RawApi.ApiRedactor.IsSecretName(m.Groups["key"].Value)
            ? m.Groups["key"].Value + m.Groups["sep"].Value + RawApi.ApiRedactor.Mask
            : m.Value);
        masked = BearerPattern.Replace(masked, "Bearer " + RawApi.ApiRedactor.Mask);
        masked = JwtPattern.Replace(masked, RawApi.ApiRedactor.Mask);
        return LongTokenPattern.Replace(masked, RawApi.ApiRedactor.Mask);
    }

    internal const string LogUpstreamErrorsEnv = "MERAKI_LOG_UPSTREAM_ERRORS";
    private const int UpstreamExcerptLength = 500;

    // Off by default: 4xx bodies can echo request data. Operators turn it on briefly to diagnose rejections.
    internal static bool LogUpstreamErrors =>
        AppSettings.Get(LogUpstreamErrorsEnv) is "1" or "true";

    internal static string UpstreamExcerpt(string body) {
        var clean = LogValue.Clean(body);
        return clean.Length <= UpstreamExcerptLength ? clean : clean[..UpstreamExcerptLength] + "…";
    }

    internal static void LogFailure(
        ILogger? logger,
        string operation,
        HttpStatusCode status,
        int bodyBytes,
        long elapsedMs,
        Func<string>? body = null) {
        logger?.MerakiFailure(operation, (int)status, bodyBytes, elapsedMs);
        if (logger is not null && body is not null && (int)status is >= 400 and < 500 && LogUpstreamErrors) {
            logger.MerakiFailureBody(operation, (int)status, UpstreamExcerpt(body()));
        }
    }
}
