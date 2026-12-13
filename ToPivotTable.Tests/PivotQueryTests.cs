using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using qyen.Pivot;
using Xunit;

public class PivotQueryTests {
    public class Sale {
        public int Id { get; set; }
        public string Region { get; set; }
        public string Category { get; set; }
        public decimal Amount { get; set; }
        public decimal? OptionalAmount { get; set; }
        public long LargeAmount { get; set; }
    }

    private sealed class Database : DbContext {
        private readonly SqliteConnection connection;
        private readonly QueryCounter counter;
        public Database(SqliteConnection connection, QueryCounter counter) {
            this.connection = connection;
            this.counter = counter;
        }
        public DbSet<Sale> Sales { get; set; }
        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseSqlite(connection).AddInterceptors(counter);
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Sale>().Property(s => s.Region).HasColumnType("TEXT COLLATE NOCASE");
    }

    private sealed class QueryCounter : DbCommandInterceptor {
        public readonly List<string> Commands = new List<string>();
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result) {
            Commands.Add(command.CommandText);
            return result;
        }
    }

#if NET10_0
    private sealed class SqlServerDatabase : DbContext {
        public DbSet<Sale> Sales { get; set; }
        protected override void OnConfiguring(DbContextOptionsBuilder options) =>
            options.UseSqlServer("Server=unused;Database=unused;Trusted_Connection=True;TrustServerCertificate=True");
    }

    private sealed class CapturedSqlException : Exception { }

    private sealed class CapturingProvider : IQueryProvider {
        private readonly IQueryProvider inner;
        public string Sql;
        public CapturingProvider(IQueryProvider inner) { this.inner = inner; }
        public IQueryable CreateQuery(Expression expression) {
            Sql = inner.CreateQuery(expression).ToQueryString();
            throw new CapturedSqlException();
        }
        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => inner.CreateQuery<TElement>(expression);
        public object Execute(Expression expression) => inner.Execute(expression);
        public TResult Execute<TResult>(Expression expression) => inner.Execute<TResult>(expression);
    }

    private sealed class CapturingQueryable<T> : IQueryable<T> {
        private readonly IQueryable<T> source;
        public CapturingQueryable(IQueryable<T> source) {
            this.source = source;
            Provider = new CapturingProvider(source.Provider);
        }
        public Type ElementType => typeof(T);
        public Expression Expression => source.Expression;
        public IQueryProvider Provider { get; }
        public IEnumerator<T> GetEnumerator() => source.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void SqlServerProviderTranslatesGroupingAndAggregates() {
        using var db = new SqlServerDatabase();
        var source = new CapturingQueryable<Sale>(db.Sales.Where(s => s.Amount > 0));
        var sum = PivotMeasure<Sale>.Sum(nameof(Sale.Amount));
        var avg = PivotMeasure<Sale>.Average(nameof(Sale.Amount));
        var count = PivotMeasure<Sale>.Count("count");
        Assert.Throws<CapturedSqlException>(() => source.ToPivotTable(
            PivotColumn<Sale>.Build(nameof(Sale.Region)), PivotColumn<Sale>.Build(nameof(Sale.Category)),
            new List<PivotMeasure<Sale>> { sum, avg, count }));
        var sql = ((CapturingProvider)source.Provider).Sql;
        Assert.Contains("GROUP BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SUM", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COUNT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GroupsAndAggregatesInOneSqlQueryAndCalculatesTotals() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var counter = new QueryCounter();
        using var db = new Database(connection, counter);
        db.Database.EnsureCreated();
        db.Sales.AddRange(
            new Sale { Region = "A", Category = "X", Amount = 1 },
            new Sale { Region = "A", Category = "X", Amount = 2 },
            new Sale { Region = "A", Category = "Y", Amount = 9 },
            new Sale { Region = "B", Category = "X", Amount = 8 });
        db.SaveChanges();
        counter.Commands.Clear();
        var rows = PivotColumn<Sale>.Build(nameof(Sale.Region));
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var sum = PivotMeasure<Sale>.Sum(nameof(Sale.Amount));
        var count = PivotMeasure<Sale>.Count("Count");
        var average = PivotMeasure<Sale>.Average(nameof(Sale.Amount));
        var min = PivotMeasure<Sale>.Min(nameof(Sale.Amount));
        var max = PivotMeasure<Sale>.Max(nameof(Sale.Amount));
        var pivot = db.Sales.Where(s => s.Amount > 0).ToPivotTable(rows, cols,
            new List<PivotMeasure<Sale>> { sum, count, average, min, max });
        var a = rows[0].Items.Single(c => c.Title == "A");
        var x = cols[0].Items.Single(c => c.Title == "X");
        var y = cols[0].Items.Single(c => c.Title == "Y");
        var b = rows[0].Items.Single(c => c.Title == "B");
        Assert.Equal(3m, pivot[a, x, sum]);
        Assert.Equal(4m, pivot[a, null, average]);
        Assert.Equal(3m, pivot[a, null, count]);
        Assert.Equal(1m, pivot[a, null, min]);
        Assert.Equal(9m, pivot[a, null, max]);
        Assert.Equal(0m, pivot[b, y, sum]);
        Assert.Equal(20m, pivot[null, null, sum]);
        Assert.Equal(3m, pivot.flip()[x, a, sum]);
        Assert.True(pivot.EqualsExpression(new Sale { Region = "A" }, a));
        Assert.False(pivot.EqualsExpression(new Sale { Region = "B" }, a));
        Assert.Throws<InvalidOperationException>(() =>
            db.Sales.ToPivotTable(rows, cols, new List<PivotMeasure<Sale>> { sum }));
        Assert.Single(counter.Commands);
        Assert.Contains("GROUP BY", counter.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SUM", counter.Commands[0], StringComparison.OrdinalIgnoreCase);
    }
#endif

    [Fact]
    public void QueryableObjectsSupportExpressionKeys() {
        var rows = new List<PivotColumn<Sale>> {
            PivotColumn<Sale>.FromExpression("initial", s => s.Region.Substring(0, 1))
        };
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var sum = PivotMeasure<Sale>.SumExpression("value", s => s.Amount * 2);
        var pivot = new[] {
            new Sale { Region = "AA", Category = "X", Amount = 2 },
            new Sale { Region = "AB", Category = "X", Amount = 3 }
        }.AsQueryable().ToPivotTable(rows, cols, new List<PivotMeasure<Sale>> { sum });
        Assert.Equal(10m, pivot[rows[0].Items.Single(), cols[0].Items.Single(), sum]);
    }

#if NET10_0
    [Fact]
    public void QueryKeysUseConfiguredDatabaseEquality() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new Database(connection, new QueryCounter());
        db.Database.EnsureCreated();
        db.Sales.AddRange(
            new Sale { Region = "a", Category = "X", Amount = 2 },
            new Sale { Region = "A", Category = "Y", Amount = 3 });
        db.SaveChanges();
        var rows = PivotColumn<Sale>.Build(nameof(Sale.Region));
        rows[0].KeyEqualityComparer = StringComparer.OrdinalIgnoreCase;
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var sum = PivotMeasure<Sale>.Sum(nameof(Sale.Amount));
        var pivot = db.Sales.ToPivotTable(rows, cols, new List<PivotMeasure<Sale>> { sum });
        var row = Assert.Single(rows[0].Items);
        Assert.Equal(5m, pivot[row, null, sum]);
    }

    [Fact]
    public void ComputedExpressionsAreTranslatedAndUnsupportedDelegatesAreRejected() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var counter = new QueryCounter();
        using var db = new Database(connection, counter);
        db.Database.EnsureCreated();
        db.Sales.Add(new Sale { Region = "AA", Category = "X", Amount = 2 });
        db.SaveChanges();
        counter.Commands.Clear();
        var rows = new List<PivotColumn<Sale>> {
            PivotColumn<Sale>.FromExpression("initial", s => s.Region.Substring(0, 1))
        };
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var sum = PivotMeasure<Sale>.SumExpression("double", s => s.Amount * 2);
        var pivot = db.Sales.ToPivotTable(rows, cols, new List<PivotMeasure<Sale>> { sum });
        Assert.Equal(4m, pivot[rows[0].Items.Single(), cols[0].Items.Single(), sum]);
        Assert.Single(counter.Commands);
        Assert.Contains("GROUP BY", counter.Commands[0], StringComparison.OrdinalIgnoreCase);

        var unsupported = PivotMeasure<Sale>.Sum("custom", s => s.Amount * 2);
        Assert.Throws<NotSupportedException>(() =>
            db.Sales.ToPivotTable(PivotColumn<Sale>.Build(nameof(Sale.Region)),
                PivotColumn<Sale>.Build(nameof(Sale.Category)), new List<PivotMeasure<Sale>> { unsupported }));
        var invalidKey = new List<PivotColumn<Sale>> {
            PivotColumn<Sale>.FromExpression("invalid", s => NotTranslatable(s.Region))
        };
        Assert.Throws<InvalidOperationException>(() =>
            db.Sales.ToPivotTable(invalidKey, PivotColumn<Sale>.Build(nameof(Sale.Category)),
                new List<PivotMeasure<Sale>> { sum }));
    }

    private static string NotTranslatable(string value) => value + "!";

    [Fact]
    public void HandlesNestedTotalsComplexMeasuresAndNullableValues() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new Database(connection, new QueryCounter());
        db.Database.EnsureCreated();
        db.Sales.AddRange(
            new Sale { Region = "A", Category = "X", Amount = 2, OptionalAmount = null },
            new Sale { Region = "A", Category = "X", Amount = 4, OptionalAmount = 6 },
            new Sale { Region = "A", Category = "Y", Amount = 9, OptionalAmount = 3 });
        db.SaveChanges();
        var rows = new List<PivotColumn<Sale>> {
            PivotColumn<Sale>.FromExpression("initial", s => s.Region.Substring(0, 1)),
            new PivotColumn<Sale>(nameof(Sale.Region))
        };
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var sum = PivotMeasure<Sale>.Sum(nameof(Sale.OptionalAmount));
        var average = PivotMeasure<Sale>.Average(nameof(Sale.OptionalAmount));
        var count = PivotMeasure<Sale>.Count("count");
        var complex = new ComplexPivotMeasure<Sale>("ratio",
            values => values[1] == 0 ? 0 : values[0] / values[1], sum, count);
        var pivot = db.Sales.ToPivotTable(rows, cols, new List<PivotMeasure<Sale>> { average, complex });
        var parent = rows[0].Items.Single();
        var child = Assert.Single(parent.Children);
        Assert.Equal(3m, pivot[parent, null, average]);
        Assert.Equal(3m, pivot[child, null, complex]);
        var empty = db.Sales.Where(s => s.Category == "missing").ToPivotTable(
            PivotColumn<Sale>.Build(nameof(Sale.Region)), PivotColumn<Sale>.Build(nameof(Sale.Category)),
            new List<PivotMeasure<Sale>> { count });
        Assert.Equal(0m, empty[null, null, count]);
    }

    [Fact]
    public void ExplicitMemoryPathMaterializesOnceAndAllowsDelegates() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var counter = new QueryCounter();
        using var db = new Database(connection, counter);
        db.Database.EnsureCreated();
        db.Sales.Add(new Sale { Region = "A", Category = "X", Amount = 2 });
        db.SaveChanges();
        counter.Commands.Clear();
        var rows = new List<PivotColumn<Sale>> {
            new PivotColumn<Sale>("custom", s => NotTranslatable(s.Region), s => s.Region)
        };
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var sum = PivotMeasure<Sale>.Sum("custom", s => s.Amount * 2);
        var pivot = db.Sales.ToPivotTableInMemory(rows, cols, new List<PivotMeasure<Sale>> { sum });
        Assert.Equal("A!", rows[0].Items.Single().Title);
        Assert.Equal(4m, pivot[rows[0].Items.Single(), cols[0].Items.Single(), sum]);
        Assert.Single(counter.Commands);
        Assert.DoesNotContain("GROUP BY", counter.Commands[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnsupportedNamedNumericTypeIsRejectedBeforeQuerying() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var counter = new QueryCounter();
        using var db = new Database(connection, counter);
        db.Database.EnsureCreated();
        counter.Commands.Clear();
        Assert.Throws<NotSupportedException>(() => db.Sales.ToPivotTable(
            PivotColumn<Sale>.Build(nameof(Sale.Region)), PivotColumn<Sale>.Build(nameof(Sale.Category)),
            PivotMeasure<Sale>.Build(nameof(Sale.LargeAmount))));
        Assert.Empty(counter.Commands);
    }
#endif

#if NET8_0
    [Fact]
    public void EfCore31ExecutesCountAsOneGroupedSqlQuery() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var counter = new QueryCounter();
        using var db = new Database(connection, counter);
        db.Database.EnsureCreated();
        db.Sales.AddRange(
            new Sale { Region = "A", Category = "X", Amount = 2 },
            new Sale { Region = "A", Category = "X", Amount = 3 });
        db.SaveChanges();
        counter.Commands.Clear();
        var rows = PivotColumn<Sale>.Build(nameof(Sale.Region));
        var cols = PivotColumn<Sale>.Build(nameof(Sale.Category));
        var count = PivotMeasure<Sale>.Count("count");
        var pivot = db.Sales.Where(s => s.Category == "X").ToPivotTable(rows, cols,
            new List<PivotMeasure<Sale>> { count });
        Assert.Equal(2m, pivot[rows[0].Items.Single(), cols[0].Items.Single(), count]);
        Assert.Single(counter.Commands);
        Assert.Contains("GROUP BY", counter.Commands[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COUNT", counter.Commands[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EfCore31SqliteRejectsUnsupportedDecimalSum() {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var db = new Database(connection, new QueryCounter());
        db.Database.EnsureCreated();
        Assert.Throws<InvalidOperationException>(() => db.Sales.ToPivotTable(
            PivotColumn<Sale>.Build(nameof(Sale.Region)), PivotColumn<Sale>.Build(nameof(Sale.Category)),
            PivotMeasure<Sale>.Build(nameof(Sale.Amount))));
    }
#endif
}
