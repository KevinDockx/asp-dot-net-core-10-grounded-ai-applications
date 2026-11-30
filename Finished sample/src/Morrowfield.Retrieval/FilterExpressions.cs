using System.Linq.Expressions;
using Morrowfield.Knowledge;

namespace Morrowfield.Retrieval;

/// <summary>
/// Joins two typed filters into one, so the provider receives a single expression it can translate.
/// </summary>
internal static class FilterExpressions
{
    public static Expression<Func<KnowledgeRecord, bool>> And(
        Expression<Func<KnowledgeRecord, bool>> left, Expression<Func<KnowledgeRecord, bool>> right) =>
        Combine(left, right, Expression.AndAlso);

    public static Expression<Func<KnowledgeRecord, bool>> Or(
        Expression<Func<KnowledgeRecord, bool>> left, Expression<Func<KnowledgeRecord, bool>> right) =>
        Combine(left, right, Expression.OrElse);

    private static Expression<Func<KnowledgeRecord, bool>> Combine(
        Expression<Func<KnowledgeRecord, bool>> left,
        Expression<Func<KnowledgeRecord, bool>> right,
        Func<Expression, Expression, BinaryExpression> join)
    {
        // Both lambdas declare their own record parameter. The right body is rewritten to use the left
        // one, because a translator only understands a single parameter.
        ParameterExpression record = left.Parameters[0];
        Expression rightBody = new ParameterReplacer(right.Parameters[0], record).Visit(right.Body);

        return Expression.Lambda<Func<KnowledgeRecord, bool>>(join(left.Body, rightBody), record);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }
}
