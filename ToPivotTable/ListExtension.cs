using System.Collections.Generic;
using System.Linq;
using System;

namespace qyen.Pivot {
    public static class ListExtension {
        /// <summary>
        /// build pivot table
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="source"></param>
        /// <param name="rowHeaders"></param>
        /// <param name="colHeaders"></param>
        /// <param name="measures"></param>
        /// <returns></returns>
        public static PivotTable<T> ToPivotTable<T>(this IEnumerable<T> source, IList<PivotColumn<T>> rowHeaders, IList<PivotColumn<T>> colHeaders, IList<PivotMeasure<T>> measures) {
            return new PivotTable<T>(source, rowHeaders, colHeaders, measures);
        }

        public static PivotTable<T> ToPivotTable<T>(this IQueryable<T> source, IList<PivotColumn<T>> rowHeaders, IList<PivotColumn<T>> colHeaders, IList<PivotMeasure<T>> measures) {
            return new PivotTable<T>(source, rowHeaders, colHeaders, measures);
        }

        public static PivotTable<T> ToPivotTableInMemory<T>(this IEnumerable<T> source, IList<PivotColumn<T>> rowHeaders, IList<PivotColumn<T>> colHeaders, IList<PivotMeasure<T>> measures) {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (rowHeaders == null) throw new ArgumentNullException(nameof(rowHeaders));
            if (colHeaders == null) throw new ArgumentNullException(nameof(colHeaders));
            if (measures == null) throw new ArgumentNullException(nameof(measures));
            return new PivotTable<T>(source.ToList(), rowHeaders, colHeaders, measures);
        }
    }
    public enum PivotOrder { Ascending,Descending}
}
