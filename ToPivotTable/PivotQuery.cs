using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;

namespace qyen.Pivot {
    internal sealed class PivotQueryResult<TKey> {
        public TKey Key { get; set; }
        public int Count { get; set; }
        public decimal[] Values { get; set; }
    }

    internal sealed class PivotQueryRow {
        internal object[] Keys;
        internal int Count;
        internal decimal[] Values;
    }

    internal static class PivotQuery {
        private static readonly ModuleBuilder Module = AssemblyBuilder
            .DefineDynamicAssembly(new AssemblyName("qyen.Pivot.QueryKeys"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("Keys");
        private static readonly Dictionary<string, Type> KeyTypes = new Dictionary<string, Type>();

        private static Type CreateKeyType(Type[] types) {
            var signature = string.Join("|", types.Select(t => t.AssemblyQualifiedName));
            lock (KeyTypes) {
                Type existing;
                if (KeyTypes.TryGetValue(signature, out existing)) return existing;
                var builder = Module.DefineType("PivotKey" + KeyTypes.Count,
                    TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.SequentialLayout, typeof(ValueType));
                for (var i = 0; i < types.Length; i++)
                    builder.DefineField("Key" + i, types[i], FieldAttributes.Public);
                var type = builder.CreateTypeInfo().AsType();
                KeyTypes.Add(signature, type);
                return type;
            }
        }

        private sealed class ReplaceParameter : ExpressionVisitor {
            private readonly ParameterExpression from;
            private readonly ParameterExpression to;
            internal ReplaceParameter(ParameterExpression from, ParameterExpression to) {
                this.from = from;
                this.to = to;
            }
            protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
        }

        private static Expression Replace(LambdaExpression expression, ParameterExpression parameter) =>
            new ReplaceParameter(expression.Parameters[0], parameter).Visit(expression.Body);

        internal static List<PivotQueryRow> Execute<T>(IQueryable<T> source, IList<PivotColumn<T>> columns,
                IList<PivotMeasure<T>> measures) {
            var providerAssembly = source.Provider.GetType().Assembly.GetName();
            if (providerAssembly.Name == "Microsoft.EntityFrameworkCore" && providerAssembly.Version.Major < 3)
                throw new NotSupportedException("EF Core versions before 3.0 can evaluate queries on the client and are not supported.");
            var parameter = Expression.Parameter(typeof(T), "item");
            var keys = columns.Select(column => {
                Expression key = column.ValueExpression == null
                    ? Expression.Property(parameter, column.PropertyName)
                    : Replace(column.ValueExpression, parameter);
                if (key.NodeType == ExpressionType.Convert && key.Type == typeof(object))
                    key = ((UnaryExpression)key).Operand;
                return key;
            }).ToArray();
            var keyType = CreateKeyType(keys.Select(k => k.Type).ToArray());
            var fields = keyType.GetFields().OrderBy(f => int.Parse(f.Name.Substring(3))).ToArray();
            var keyInit = Expression.MemberInit(Expression.New(keyType),
                fields.Select((field, i) => Expression.Bind(field, keys[i])));
            var keySelector = Expression.Lambda(keyInit, parameter);
            var groupBy = Expression.Call(typeof(Queryable), "GroupBy", new[] { typeof(T), keyType },
                source.Expression, Expression.Quote(keySelector));
            var groupingType = typeof(IGrouping<,>).MakeGenericType(keyType, typeof(T));
            var group = Expression.Parameter(groupingType, "group");
            var count = Expression.Call(typeof(Enumerable), "Count", new[] { typeof(T) }, group);
            var values = new List<Expression>();
            foreach (var measure in measures) {
                if (measure.Kind == PivotAggregate.Count) {
                    values.Add(Expression.Convert(count, typeof(decimal)));
                    continue;
                }
                Expression value = measure.ValueExpression == null
                    ? Expression.Property(parameter, measure.PropertyName)
                    : Replace(measure.ValueExpression, parameter);
                var underlyingType = Nullable.GetUnderlyingType(value.Type);
                var numericType = underlyingType ?? value.Type;
                if (measure.ValueExpression == null && numericType != typeof(decimal)
                    && numericType != typeof(int) && numericType != typeof(short) && numericType != typeof(byte))
                    throw new NotSupportedException("Query measures by property name support decimal, int, short and byte. Use an expression for other types.");
                if (underlyingType != null)
                    value = Expression.Coalesce(value, Expression.Default(underlyingType));
                if (value.Type != typeof(decimal))
                    value = Expression.Convert(value, typeof(decimal));
                var selector = Expression.Lambda<Func<T, decimal>>(value, parameter);
                var method = measure.Kind == PivotAggregate.Min ? "Min"
                    : measure.Kind == PivotAggregate.Max ? "Max" : "Sum";
                values.Add(Expression.Call(typeof(Enumerable), method, new[] { typeof(T) }, group, selector));
            }
            var resultType = typeof(PivotQueryResult<>).MakeGenericType(keyType);
            var result = Expression.MemberInit(Expression.New(resultType),
                Expression.Bind(resultType.GetProperty("Key"), Expression.Property(group, "Key")),
                Expression.Bind(resultType.GetProperty("Count"), count),
                Expression.Bind(resultType.GetProperty("Values"), Expression.NewArrayInit(typeof(decimal), values)));
            var select = Expression.Call(typeof(Queryable), "Select", new[] { groupingType, resultType },
                groupBy, Expression.Quote(Expression.Lambda(result, group)));
            var query = source.Provider.CreateQuery(select);
            var rows = new List<PivotQueryRow>();
            foreach (var item in (IEnumerable)query) {
                var key = resultType.GetProperty("Key").GetValue(item);
                rows.Add(new PivotQueryRow {
                    Keys = fields.Select(f => f.GetValue(key)).ToArray(),
                    Count = (int)resultType.GetProperty("Count").GetValue(item),
                    Values = (decimal[])resultType.GetProperty("Values").GetValue(item)
                });
            }
            return rows;
        }
    }
}
