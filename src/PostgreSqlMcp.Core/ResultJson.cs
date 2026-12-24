// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PostgreSqlMcp.Core;

/// <summary>The JSON format of every result. Results are serialized only here, so the trimming justification is stated once.</summary>
public static class ResultJson
{
    private const string TrimJustification =
        "Published builds use TrimMode=partial, which keeps this application's own types whole, and leave reflection-based JSON on.";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    internal static void Write<T>(Utf8JsonWriter writer, T value) => JsonSerializer.Serialize(writer, value, Options);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, Options);
}
