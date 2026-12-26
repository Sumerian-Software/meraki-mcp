using System.Text.Json;
using MerakiMcp.Modules.Meraki.Services;

namespace MerakiMcp.Modules.Mcp;

/// <summary>
/// A validated Meraki write on one device: what it calls, a summary a person can approve, and how to run it.
/// </summary>
internal sealed record WritePlan(string Method, string Path, string Serial, string Summary) {
    public object? Body { get; init; }

    /// <summary>Reads the settings the write changes, so the preview can show what they are now.</summary>
    public string? CurrentPath { get; init; }

    /// <summary>Waits for a result Meraki makes available later; otherwise the write's own answer is the result.</summary>
    public Func<MerakiClient, JsonElement, CancellationToken, Task<JsonElement>>? Await { get; init; }
}
