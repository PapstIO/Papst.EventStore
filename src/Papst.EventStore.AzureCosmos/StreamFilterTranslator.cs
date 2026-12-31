using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Azure.Cosmos.Linq;
using Papst.EventStore.AzureCosmos.Database;
using Papst.EventStore.Documents;

namespace Papst.EventStore.AzureCosmos;

/// <summary>
/// Rewrites a condition on <see cref="EventStreamMetaData"/> to the index document of the stream
/// </summary>
internal static class StreamFilterTranslator
{
  public static Expression<Func<EventStreamIndexEntity, bool>> Translate(Expression<Func<EventStreamMetaData, bool>> filter)
  {
    ParameterExpression index = Expression.Parameter(typeof(EventStreamIndexEntity), "index");
    Visitor visitor = new(filter.Parameters[0], Expression.Property(index, nameof(EventStreamIndexEntity.MetaData)));
    return Expression.Lambda<Func<EventStreamIndexEntity, bool>>(visitor.Visit(filter.Body), index);
  }

  private sealed class Visitor(ParameterExpression parameter, Expression metaData) : ExpressionVisitor
  {
    private static readonly MethodInfo _isDefined = typeof(CosmosLinqExtensions)
      .GetMethod(nameof(CosmosLinqExtensions.IsDefined), [typeof(object)])!;

    private static readonly PropertyInfo _indexer = typeof(Dictionary<string, string>).GetProperty("Item")!;

    protected override Expression VisitParameter(ParameterExpression node) => node == parameter ? metaData : node;

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
      // the Cosmos SDK supports the indexer of a Dictionary, but not ContainsKey
      if (node.Method.Name == nameof(Dictionary<string, string>.ContainsKey)
        && node.Object?.Type == typeof(Dictionary<string, string>))
      {
        return Expression.Call(
          _isDefined,
          Expression.Call(Visit(node.Object), _indexer.GetMethod!, Visit(node.Arguments[0])));
      }

      return base.VisitMethodCall(node);
    }
  }
}
