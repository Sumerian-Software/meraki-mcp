namespace MerakiMcp.Modules.Common;

internal static partial class HotPathLog {
    [LoggerMessage(EventId = 1000, Message = "HTTP {Method} {Path} → {StatusCode} | req={RequestBytes}B res={ResponseBytes}B elapsed={ElapsedMs}ms")]
    public static partial void HttpRequestCompleted(
        this ILogger logger, LogLevel level, string method, string path, int statusCode,
        long requestBytes, long responseBytes, long elapsedMs);

    [LoggerMessage(EventId = 1100, Level = LogLevel.Warning, Message = "Auth rejected — no Bearer token | path={Path} method={Method}")]
    public static partial void AuthNoBearer(this ILogger logger, string path, string method);

    [LoggerMessage(EventId = 1101, Level = LogLevel.Warning, Message = "Auth rejected — invalid/expired session | mcp={Hint} path={Path} elapsed={ElapsedMs}ms")]
    public static partial void AuthInvalidSession(this ILogger logger, string hint, string path, long elapsedMs);

    [LoggerMessage(EventId = 1103, Level = LogLevel.Information, Message = "Auth OK | mcp={Hint} expiresIn={ExpiresIn}m path={Path} elapsed={ElapsedMs}ms")]
    public static partial void AuthOk(this ILogger logger, string hint, int expiresIn, string path, long elapsedMs);

    [LoggerMessage(EventId = 1200, Level = LogLevel.Debug, Message = "handler_audit user={User} handler={Handler} ts={Ts:O} traceId={TraceId} phase=start")]
    public static partial void HandlerAuditStart(this ILogger logger, string? user, string handler, DateTimeOffset ts, string traceId);

    [LoggerMessage(EventId = 1201, Level = LogLevel.Information, Message = "handler_audit user={User} handler={Handler} ts={Ts:O} traceId={TraceId} status=ok")]
    public static partial void HandlerAuditOk(this ILogger logger, string? user, string handler, DateTimeOffset ts, string traceId);

    [LoggerMessage(EventId = 1202, Level = LogLevel.Information, Message = "tool_audit user={User} tool={Tool} args_hash={ArgsHash} ts={Ts:O} traceId={TraceId} status={Status}")]
    public static partial void ToolAudit(
        this ILogger logger, string? user, string tool, string argsHash, DateTimeOffset ts, string traceId, string status);

    [LoggerMessage(EventId = 1203, Level = LogLevel.Warning, Message = "tool_audit user={User} tool={Tool} args_hash={ArgsHash} ts={Ts:O} traceId={TraceId} status={Status}")]
    public static partial void ToolAuditFailed(
        this ILogger logger, Exception exception, string? user, string tool, string argsHash, DateTimeOffset ts, string traceId, string status);

    [LoggerMessage(EventId = 1300, Level = LogLevel.Debug, Message = "Meraki {Method} {Endpoint}")]
    public static partial void MerakiRequest(this ILogger logger, string method, string endpoint);

    [LoggerMessage(EventId = 1301, Level = LogLevel.Debug, Message = "Meraki {Method} {Endpoint} | req={RequestBytes}B")]
    public static partial void MerakiRequestWithBody(this ILogger logger, string method, string endpoint, int requestBytes);

    [LoggerMessage(EventId = 1305, Level = LogLevel.Information, Message = "Meraki {Method} {Endpoint} | status={StatusCode} req={RequestBytes}B res={ResponseBytes}B elapsed={ElapsedMs}ms")]
    public static partial void MerakiResponse(
        this ILogger logger, string method, string endpoint, int statusCode, int requestBytes, int responseBytes, long elapsedMs);

    [LoggerMessage(EventId = 1306, Level = LogLevel.Error, Message = "Meraki {Operation} failed | status={StatusCode} bodyBytes={BodyBytes} elapsed={ElapsedMs}ms")]
    public static partial void MerakiFailure(this ILogger logger, string operation, int statusCode, int bodyBytes, long elapsedMs);

    [LoggerMessage(EventId = 1307, Level = LogLevel.Warning, Message = "Meraki {Operation} rejected | status={StatusCode} body={Body}")]
    public static partial void MerakiFailureBody(this ILogger logger, string operation, int statusCode, string body);

    [LoggerMessage(EventId = 1308, Level = LogLevel.Warning, Message = "Meraki {Operation} rate limited | waitMs={WaitMs} attempt={Attempt}")]
    public static partial void MerakiThrottled(this ILogger logger, string operation, long waitMs, int attempt);
}
