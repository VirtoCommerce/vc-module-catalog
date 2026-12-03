using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using VirtoCommerce.MCP.Core;

namespace VirtoCommerce.CatalogModule.MCP.Services;

// How the tools read the objects an agent sends: with the names the agent sees, and a field the object does not have is
// refused, not ignored, so a misspelled field never changes nothing silently.
internal static class InputJson
{
    public static JsonSerializerOptions Options { get; } = new(McpSerialization.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    // Whether the error is the refusal of a field the object does not have: "The JSON property 'colour' could not be
    // mapped ...".
    public static bool IsUnmappedField(string message)
    {
        return message?.Contains("could not be mapped", StringComparison.Ordinal) == true;
    }
}
