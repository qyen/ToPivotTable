using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading.Tasks;

namespace qyen.Pivot {
    public class PivotTable<T> {
        private IList<PivotColumn<T>> __RowHeaders;
        private IList<PivotColumn<T>> __ColHeaders;
        private IList<PivotMeasure<T>> __Measures;
        private IEnumerable<T> __source;
        private List<PivotQueryRow> __groupedRows;
        private List<PivotColumn<T>> __groupedColumns;
        private List<System.Collections.IEqualityComparer> __groupedComparers;
        private List<PivotMeasure<T>> __groupedMeasures;
        public IEnumerable<PivotColumn<T>> RowHeaders => __RowHeaders.ToList();
        public IEnumerable<PivotColumn<T>> ColHeaders => __ColHeaders.ToList();
        /// <summary>
        /// Enumerate All(Column and Row) Headers
        /// </summary>
        public IEnumerable<PivotColumn<T>> AllHeaders {
            get {
                foreach (var c in __RowHeaders)
                    yield return c;
                foreach (var c in __ColHeaders)
                    yield return c;
            }
        }
        public PivotColumn<T> ColumnByName(string name) => AllHeaders.FirstOrDefault(c => c.PropertyName == name);
        public IEnumerable<PivotMeasure<T>> Measures => __Measures.ToList();

        internal PivotTable(IEnumerable<T> source, IList<PivotColumn<T>> rowHeaders, IList<PivotColumn<T>> colHeaders, IList<PivotMeasure<T>> measures) {
            __RowHeaders = rowHeaders.ToList();
            __ColHeaders = colHeaders.ToList();
            __Measures = measures.ToList();
            __source = source;
            BuildHeader(source);
        }

        internal PivotTable(IQueryable<T> source, IList<PivotColumn<T>> rowHeaders, IList<PivotColumn<T>> colHeaders, IList<PivotMeasure<T>> measures) {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (rowHeaders == null) throw new ArgumentNullException(nameof(rowHeaders));
            if (colHeaders == null) throw new ArgumentNullException(nameof(colHeaders));
            if (measures == null) throw new ArgumentNullException(nameof(measures));
            if (rowHeaders.Count == 0 || colHeaders.Count == 0)
                throw new ArgumentException("At least one row and one column header are required.");
            __RowHeaders = rowHeaders.ToList();
            __ColHeaders = colHeaders.ToList();
            __Measures = measures.ToList();
            __groupedColumns = __RowHeaders.Concat(__ColHeaders).ToList();
            if (__groupedColumns.Any(c => c == null) || __Measures.Any(m => m == null))
                throw new ArgumentException("Headers and measures cannot contain null.");
            if (__groupedColumns.Distinct().Count() != __groupedColumns.Count)
                throw new ArgumentException("Each header must use a distinct PivotColumn instance.");
            if (__groupedColumns.Any(c => c.HasBeenUsed))
                throw new InvalidOperationException("Create new PivotColumn instances for each pivot table.");
            if (__groupedColumns.Any(c => c.HasCustomTitle))
                throw new NotSupportedException("Custom title getters require ToPivotTableInMemory.");
            if (__groupedColumns.Any(c => c.HasCustomValue && c.ValueExpression == null))
                throw new NotSupportedException("Custom key delegates require ToPivotTableInMemory or PivotColumn.FromExpression.");
            __groupedComparers = __groupedColumns.Select(c => c.KeyEqualityComparer).ToList();
            __groupedMeasures = new List<PivotMeasure<T>>();
            foreach (var measure in __Measures) AddGroupedMeasure(measure);
            __groupedRows = PivotQuery.Execute(source, __groupedColumns, __groupedMeasures);
            BuildColumnExpressions(__RowHeaders);
            BuildColumnExpressions(__ColHeaders);
            BuildGroupedHeaderCells(__groupedRows, __RowHeaders.First());
            BuildGroupedHeaderCells(__groupedRows, __ColHeaders.First());
        }

        private void AddGroupedMeasure(PivotMeasure<T> measure) {
            var complex = measure as ComplexPivotMeasure<T>;
            if (complex != null) {
                foreach (var child in complex.measures) AddGroupedMeasure(child);
            } else {
                if (measure.GetType() != typeof(PivotMeasure<T>))
                    throw new NotSupportedException("Custom aggregates require ToPivotTableInMemory.");
                if (measure.HasCustomValue && measure.ValueExpression == null)
                    throw new NotSupportedException("Custom value delegates require ToPivotTableInMemory or an expression-based measure.");
                if (!__groupedMeasures.Contains(measure)) __groupedMeasures.Add(measure);
            }
        }

        private void BuildGroupedHeaderCells(IEnumerable<PivotQueryRow> source, PivotColumn<T> column, PivotHeaderCell<T> parent = null) {
            var index = __groupedColumns.IndexOf(column);
            var groups = source.GroupBy(row => row.Keys[index], new KeyComparer(__groupedComparers[index]));
            var ordered = column.Order == PivotOrder.Ascending
                ? groups.OrderBy(group => group.Key)
                : groups.OrderByDescending(group => group.Key);
            foreach (var group in ordered) {
                var cell = new PivotHeaderCell<T>(group.Key, column, true) { Parent = parent };
                column.Cells.Add(cell);
                if (parent != null) parent.__Children.Add(cell);
                if (column.LowerColumn != null) BuildGroupedHeaderCells(group, column.LowerColumn, cell);
            }
        }
        private sealed class KeyComparer : IEqualityComparer<object> {
            private readonly System.Collections.IEqualityComparer comparer;
            internal KeyComparer(System.Collections.IEqualityComparer comparer) { this.comparer = comparer; }
            public new bool Equals(object left, object right) => comparer.Equals(left, right);
            public int GetHashCode(object value) => value == null ? 0 : comparer.GetHashCode(value);
        }
        private PivotTable() { }

        public PivotTable<T> flip() {
            return new PivotTable<T>() {
                __RowHeaders = this.__ColHeaders,
                __ColHeaders = this.__RowHeaders,
                __Measures = this.__Measures,
                __source = this.__source,
                __groupedRows = this.__groupedRows,
                __groupedColumns = this.__groupedColumns,
                __groupedComparers = this.__groupedComparers,
                __groupedMeasures = this.__groupedMeasures,
            };
        }

        private void BuildHeader(IEnumerable<T> source) {
            BuildColumnExpressions(__RowHeaders);
            BuildColumnExpressions(__ColHeaders);
            BuildMeasureExpressions();
            BuildHeaderCells(source, __RowHeaders);
            BuildHeaderCells(source, __ColHeaders);
        }
        /// <summary>
        /// build headers expressions
        /// </summary>
        /// <param name="columns"></param>
        private void BuildColumnExpressions(IList<PivotColumn<T>> columns) {
            var EntityType = typeof(T);
            var listParameterExpression = Expression.Parameter(EntityType, "obj");
            PivotColumn<T> previousColumn = null;
            foreach (var column in columns) {
                column.HasBeenUsed = true;
                if (previousColumn != null) {
                    previousColumn.LowerColumn = column;
                    column.HigherColumn = previousColumn;
                }
                previousColumn = column;
                if (column.ValueGetter == null) {
                    var propertyExpression = Expression.Property(listParameterExpression, column.PropertyName);
                    column.ValueGetter = Expression.Lambda<Func<T, dynamic>>(
                        Expression.Convert(propertyExpression, typeof(object)),
                        listParameterExpression).Compile();
                }
                if (column.TitleGetter == null) {
                    column.TitleGetter = (obj) => Convert.ToString(column.ValueGetter(obj));
                }
            }
        }
        /// <summary>
        /// build header cell tree
        /// </summary>
        /// <param name="source"></param>
        /// <param name="columns">Row or Column Header List</param>
        private void BuildHeaderCells(IEnumerable<T> source, IList<PivotColumn<T>> columns) {
            BuildHeaderCells(source, columns.First());
        }

        /// <summary>
        /// Build Header Cell recursively
        /// </summary>
        /// <param name="source"></param>
        /// <param name="column"></param>
        /// <param name="parent"></param>
        private void BuildHeaderCells(IEnumerable<T> source, PivotColumn<T> column, PivotHeaderCell<T> parent = null) {
            var list = column.Order == PivotOrder.Ascending
                            ? source.GroupBy(column.KeySelector).OrderBy(grp => grp.Key)
                            : source.GroupBy(column.KeySelector).OrderByDescending(grp => grp.Key);
            foreach (var group in list) {
                var cell = new PivotHeaderCell<T>(group.First(), column);
                column.Cells.Add(cell);
                if (parent != null)
                    parent.__Children.Add(cell);
                cell.Parent = parent;
                if (column.LowerColumn != null) {
                    BuildHeaderCells(group, column.LowerColumn, cell);
                }
            }
        }
        /// <summary>
        /// build Measure Getter Expression
        /// </summary>
        /// <param name="columns"></param>
        private void BuildMeasureExpressions() {
            var EntityType = typeof(T);
            var listParameterExpression = Expression.Parameter(EntityType, "obj");
            var ConvertToDecimalMethod = typeof(Convert).GetMethod("ToDecimal", new Type[] { typeof(object) });
            foreach (var measure in __Measures) {
                if (measure.ValueGetter == null) {
                    var propertyExpression = Expression.Property(listParameterExpression, measure.PropertyName);
                    measure.ValueGetter = Expression.Lambda<Func<T, decimal>>(
                        Expression.Call(null, ConvertToDecimalMethod, Expression.Convert(propertyExpression, typeof(object))),
                        listParameterExpression).Compile();
                }
            }
        }

        /// <summary>
        /// Get Measure Value
        /// </summary>
        /// <param name="row"></param>
        /// <param name="col"></param>
        /// <param name="measure"></param>
        /// <returns></returns>
        public decimal this[PivotHeaderCell<T> row, PivotHeaderCell<T> col, PivotMeasure<T> measure] {
            get {
                return GetValue(row, col, measure);
            }
        }
        /// <summary>
        /// Get Measure Value
        /// </summary>
        /// <param name="row"></param>
        /// <param name="col"></param>
        /// <param name="measure"></param>
        /// <returns></returns>
        private decimal ComplexGetValue(PivotHeaderCell<T> row, PivotHeaderCell<T> col, ComplexPivotMeasure<T> measure) {
            var values = new List<decimal>();
            foreach (var ms in measure.measures) {
                values.Add(GetValue(row, col, ms));
            }
            return measure.values_aggregate(values.ToArray());
        }

        /// <summary>
        /// Get Measure Value
        /// </summary>
        /// <param name="row"></param>
        /// <param name="col"></param>
        /// <param name="measure"></param>
        /// <returns></returns>
        public decimal GetValue(PivotHeaderCell<T> row, PivotHeaderCell<T> col, PivotMeasure<T> measure) {
            if (measure == null) throw new ArgumentNullException(nameof(measure));
            if (__groupedRows != null) {
                ValidateGroupedCell(row, nameof(row));
                ValidateGroupedCell(col, nameof(col));
            }
            if (measure is ComplexPivotMeasure<T>) {
                return ComplexGetValue(row, col, measure as ComplexPivotMeasure<T>);
            }
            if (__groupedRows != null) {
                var index = __groupedMeasures.IndexOf(measure);
                if (index < 0) throw new ArgumentException("The measure is not part of this pivot table.", nameof(measure));
                var filtered = __groupedRows.Where(item => Matches(item, row) && Matches(item, col)).ToList();
                if (filtered.Count == 0) return 0;
                switch (measure.Kind) {
                    case PivotAggregate.Count: return filtered.Sum(item => (decimal)item.Count);
                    case PivotAggregate.Average: return filtered.Sum(item => item.Values[index]) / filtered.Sum(item => (decimal)item.Count);
                    case PivotAggregate.Min: return filtered.Min(item => item.Values[index]);
                    case PivotAggregate.Max: return filtered.Max(item => item.Values[index]);
                    default: return filtered.Sum(item => item.Values[index]);
                }
            }
            var query = __source.AsQueryable();
            var paramCell = new List<PivotHeaderCell<T>>();
            if (row != null) {
                var current = row;
                while (current != null) {
                    paramCell.Add(current);
                    current = current.Parent;
                }
            }
            if (col != null) {
                var current = col;
                while (current != null) {
                    paramCell.Add(current);
                    current = current.Parent;
                }
            }
            foreach (var item in paramCell) {
                query = query.Where(t => item.Column.EqualsExpression(t, item.LeadObject));
            }
            return measure.aggregate(query.Select(t => measure.ValueGetter(t)));
        }
        private void ValidateGroupedCell(PivotHeaderCell<T> cell, string name) {
            if (cell != null && (!cell.IsGrouped || !__groupedColumns.Contains(cell.Column)))
                throw new ArgumentException("The header is not part of this pivot table.", name);
        }
        private bool Matches(PivotQueryRow item, PivotHeaderCell<T> cell) {
            while (cell != null) {
                var index = __groupedColumns.IndexOf(cell.Column);
                if (index < 0 || !__groupedComparers[index].Equals(item.Keys[index], cell.Key)) return false;
                cell = cell.Parent;
            }
            return true;
        }
        public bool EqualsExpression(T obj, PivotHeaderCell<T> current) {
            if (current.IsGrouped) {
                if (__groupedColumns == null) throw new ArgumentException("The header is not part of this pivot table.", nameof(current));
                var index = __groupedColumns.IndexOf(current.Column);
                if (index < 0) throw new ArgumentException("The header is not part of this pivot table.", nameof(current));
                object value = current.Column.ValueGetter(obj);
                return __groupedComparers[index].Equals(value, current.Key);
            }
            var col = current.Column;
            var param = current.LeadObject;
            return col.ValueGetter(obj) == col.ValueGetter(param);
        }

    }
}
