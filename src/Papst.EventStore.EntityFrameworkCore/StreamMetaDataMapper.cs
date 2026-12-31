using System.Text.Json;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;

namespace Papst.EventStore.EntityFrameworkCore;

internal static class StreamMetaDataMapper
{
  public static EventStreamMetaData Map(EventStreamEntity stream) => new()
  {
    UserId = stream.MetaDataUserId,
    UserName = stream.MetaDataUserName,
    TenantId = stream.MetaDataTenantId,
    Comment = stream.MetaDataComment,
    Additional = DeserializeAdditional(stream.MetaDataAdditionJson)
  };

  public static string SerializeAdditional(Dictionary<string, string>? additional)
    => JsonSerializer.Serialize(additional ?? []);

  private static Dictionary<string, string>? DeserializeAdditional(string? json)
  {
    if (string.IsNullOrEmpty(json))
    {
      return [];
    }

    using JsonDocument document = JsonDocument.Parse(json);
    JsonElement root = document.RootElement;

    // before V7.3, updating the meta data stored the complete meta data object instead of the additional values
    if (root.ValueKind == JsonValueKind.Object
      && root.TryGetProperty(nameof(EventStreamMetaData.Additional), out JsonElement additional)
      && additional.ValueKind is JsonValueKind.Object or JsonValueKind.Null
      && root.TryGetProperty(nameof(EventStreamMetaData.TenantId), out _)
      && root.TryGetProperty(nameof(EventStreamMetaData.UserId), out _))
    {
      root = additional;
    }

    return root.Deserialize<Dictionary<string, string>>() ?? [];
  }
}
