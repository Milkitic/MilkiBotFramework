using System.Text.Json;
using System.Text.Json.Serialization;

namespace MilkiBotFramework.Platforms.QQ.Connecting;

/// <summary>两种传输共用的 QQ 信封。保留原文供分发器解析具体事件。</summary>
internal readonly record struct QPayload
{
    public const int MaxBytes = 1024 * 1024;

    [JsonPropertyName("op")] public required OpCode Op { get; init; }
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("s")] public int? Sequence { get; init; }
    [JsonPropertyName("t")] public string? Type { get; init; }
    [JsonPropertyName("d")] public JsonElement Data { get; init; }

    public bool IsEvent => Op == OpCode.Dispatch && !string.IsNullOrWhiteSpace(Type)
        && Type is not ("READY" or "RESUMED") && Data.ValueKind == JsonValueKind.Object;
}
