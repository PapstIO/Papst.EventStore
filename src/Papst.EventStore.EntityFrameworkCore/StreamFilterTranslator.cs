using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Papst.EventStore.Documents;
using Papst.EventStore.EntityFrameworkCore.Database;

namespace Papst.EventStore.EntityFrameworkCore;

/// <summary>
/// Rewrites a condition on <see cref="EventStreamMetaData"/> to the columns of <see cref="EventStreamEntity"/>
/// </summary>
internal static class StreamFilterTranslator
{
  /// <summary>
  /// Tries to rewrite <paramref name="filter"/>. This is not possible when it uses <see cref="EventStreamMetaData.Additional"/>,
  /// which is stored as JSON text, or the Meta Data object itself.
  /// </summary>
  public static bool TryTranslate(
    Expression<Func<EventStreamMetaData, bool>> filter,
    [NotNullWhen(true)] out Expression<Func<EventStreamEntity, bool>>? translated)
  {
    Visitor visitor = new(filter.Parameters[0]);
    Expression body = visitor.Visit(filter.Body);
    translated = visitor.IsTranslatable
      ? Expression.Lambda<Func<EventStreamEntity, bool>>(body, visitor.Stream)
      : null;
    return translated is not null;
  }

  private sealed class Visitor(ParameterExpression metaData) : ExpressionVisitor
  {
    public ParameterExpression Stream { get; } = Expression.Parameter(typeof(EventStreamEntity), "stream");

    public bool IsTranslatable { get; private set; } = true;

    protected override Expression VisitMember(MemberExpression node)
    {
      string? column = node.Expression != metaData
        ? null
        : node.Member.Name switch
        {
          nameof(EventStreamMetaData.UserId) => nameof(EventStreamEntity.MetaDataUserId),
          nameof(EventStreamMetaData.UserName) => nameof(EventStreamEntity.MetaDataUserName),
          nameof(EventStreamMetaData.TenantId) => nameof(EventStreamEntity.MetaDataTenantId),
          nameof(EventStreamMetaData.Comment) => nameof(EventStreamEntity.MetaDataComment),
          _ => null
        };

      return column is null ? base.VisitMember(node) : Expression.Property(Stream, column);
    }

    protected override Expression VisitParameter(ParameterExpression node)
    {
      // every use of the meta data that has not been replaced by a column ends up here
      if (node == metaData)
      {
        IsTranslatable = false;
      }

      return node;
    }
  }
}
