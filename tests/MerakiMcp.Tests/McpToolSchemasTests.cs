using System.Text.Json;
using MerakiMcp.Modules.Mcp;
using Xunit;

namespace MerakiMcp.Tests;

public class McpToolSchemasTests {
    [Fact]
    public void Optional_nullable_parameters_drop_the_null_type_default_and_Optional_prefix() {
        var schema = JsonElement.Parse("""
            {"type":"object","properties":{
              "serial":{"description":"Device serial","type":"string"},
              "search":{"description":"Optional case-insensitive substring","type":["string","null"],"default":null},
              "vlan":{"description":"Optional VLAN","type":["integer","null"],"default":null},
              "detail":{"description":"Include more","type":"boolean","default":false},
              "query":{"description":"Optional query"}},
             "required":["serial"]}
            """);

        var compact = McpToolSchemas.Compact(schema).GetRawText();

        Assert.Equal(
            """{"type":"object","properties":{"serial":{"description":"Device serial","type":"string"},"search":{"description":"Case-insensitive substring","type":"string"},"vlan":{"description":"VLAN","type":"integer"},"detail":{"description":"Include more","type":"boolean","default":false},"query":{"description":"Query"}},"required":["serial"]}""",
            compact);
    }

    [Fact]
    public void Arguments_still_accept_explicit_nulls_after_compaction() {
        var schema = McpToolSchemas.Compact(JsonElement.Parse("""{"type":"object","properties":{"search":{"type":["string","null"],"default":null}}}"""));
        var arguments = new Dictionary<string, JsonElement> { ["search"] = JsonElement.Parse("null") };

        Assert.Null(McpToolArguments.Problem(schema, arguments));
    }
}
