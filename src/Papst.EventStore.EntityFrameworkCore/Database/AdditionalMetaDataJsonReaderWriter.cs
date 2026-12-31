using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage.Json;

namespace Papst.EventStore.EntityFrameworkCore.Database;

/// <summary>
/// Stores <see cref="EventStreamDocumentMetaDataEntity.Additional"/> as JSON object within the meta data column
/// </summary>
public sealed class AdditionalMetaDataJsonReaderWriter : JsonValueReaderWriter<Dictionary<string, string>>
{
  /// <summary>
  /// The instance used by Entity Framework Core
  /// </summary>
  public static AdditionalMetaDataJsonReaderWriter Instance { get; } = new();

  private AdditionalMetaDataJsonReaderWriter()
  { }

  /// <inheritdoc />
  public override Dictionary<string, string> FromJsonTyped(ref Utf8JsonReaderManager manager, object? existingObject = null)
  {
    Dictionary<string, string> additional = [];
    while (manager.MoveNext() != JsonTokenType.EndObject)
    {
      string key = manager.CurrentReader.GetString()!;
      manager.MoveNext();
      additional[key] = manager.CurrentReader.GetString()!;
    }

    return additional;
  }

  /// <inheritdoc />
  public override void ToJsonTyped(Utf8JsonWriter writer, Dictionary<string, string> value)
    => JsonSerializer.Serialize(writer, value);

  /// <inheritdoc />
  public override Expression ConstructorExpression
    => Expression.Property(null, typeof(AdditionalMetaDataJsonReaderWriter), nameof(Instance));
}
