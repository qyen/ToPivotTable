# ToPivotTable

IQueryable&lt;T>またはIEnumerable&lt;T>をPivotTable風に変換するライブラリ。


![images/ss1.png](images/ss1.png)

↓

![](images/ss2.png)

mvc5で使えるようヘルパを同梱してる。

## つかいかた

```cs
public class MockData {
    public int id { get; set; }
    public string first_name { get; set; }
    public string last_name { get; set; }
    public string company { get; set; }
    public string gender { get; set; }
    public string car { get; set; }
    public string country { get; set; }
    public string Job { get; set; }
    public string stock_market { get; set; }
    public decimal stock { get; set; }
    public decimal cash { get; set; }
}
```

というモデルに対して

```cs
    var pivot = SampleDB.Data.ToPivotTableInMemory(
        PivotColumn<MockData>.Build("country", "gender"), // 行に展開される軸
        PivotColumn<MockData>.Build("stock_market"), // 列に展開される軸
        PivotMeasure<MockData>.Build("stock") // 集計する値
    );
```

とするだけでピボットが作成できる。サンプルはメモリ内のデータを使用する。

### データベースで集計する

EFの`IQueryable<T>`には`ToPivotTable()`を使用する。行・列の軸で`GroupBy`し、
各軸の組み合わせの集計結果を一度に取得する。ヘッダー、小計、合計は取得後に作成する。

```cs
var pivot = db.Set<MockData>().Where(x => x.stock > 0).ToPivotTable(
    PivotColumn<MockData>.Build("country", "gender"),
    PivotColumn<MockData>.Build("stock_market"),
    new List<PivotMeasure<MockData>> {
        PivotMeasure<MockData>.Sum("stock"),
        PivotMeasure<MockData>.Count("件数"),
        PivotMeasure<MockData>.Average("stock")
    });
```

計算式を使う場合は、SQLに変換可能な式を指定する。

```cs
var rows = new List<PivotColumn<MockData>> {
    PivotColumn<MockData>.FromExpression("initial", x => x.car.Substring(0, 1))
};
var measures = new List<PivotMeasure<MockData>> {
    PivotMeasure<MockData>.SumExpression("double stock", x => x.stock * 2)
};
var pivot = db.Set<MockData>().ToPivotTable(
    rows, PivotColumn<MockData>.Build("country"), measures);
```

`AverageExpression`、`MinExpression`、`MaxExpression`も使用できる。
小計の平均は各グループの合計と件数から計算する。nullableなプロパティを名前で
指定した場合、nullは従来のメモリ内集計と同じく0として扱う。
プロパティ名による集計はdecimal、int、short、byte（nullableを含む）に対応する。
それ以外の型は式を明示し、DBでの変換と精度を確認する。

**注意:**

- `ToPivotTable()`の実行時にクエリが実行されるため、その時点で`DbContext`が必要。
  集計結果はメモリに保持される。軸の組み合わせが多い場合は結果も大きくなる。
- `PivotColumn`には作成したヘッダーが保持されるため、ピボットごとに新しい
  インスタンスを使用する。
- SQL変換はEFとDBプロバイダーに依存する。変換できない式はプロバイダーの例外になる。
  たとえばEF Core 3.1のSQLiteではdecimalの`Sum`などに制約がある。
  クライアント評価を行うEF Core 3.0未満はこの経路では使用できない。
- `IQueryable`経路は実行時に型を生成するため、Native AOTには対応していない。
- `Func`によるカスタム値取得・タイトル取得や独自集計はSQL化できないため、
  `ToPivotTableInMemory()`を使う。これは入力を一度メモリに読み込んでから集計する。
  従来の`IEnumerable<T>.ToPivotTable()`も引き続き使用できる。
- グループの等価性はDBの照合順序と一致させる必要がある。既定は.NETの等価比較。
  異なる照合順序の場合は各`PivotColumn`の`KeyEqualityComparer`をDBと一致する
  比較子に設定する。一致しない場合はヘッダーや小計が正しくならない。
  たとえばDBの規則が.NETの`StringComparer.OrdinalIgnoreCase`と一致する場合は
  `rows[0].KeyEqualityComparer = StringComparer.OrdinalIgnoreCase;`と設定できる。

MVC5を使用している場合はビューの`cshtml`内で

```cs
@Html.RenderPivotTable(Model.pivot, Model.Option)
```

と、するだけでいい感じに描画してくれる。

## 集計方法のカスタマイズ

### 集計項目を増やす
複数項目で集計する場合は

```cs
    PivotMeasure<MockData>.Build("stock","cash") 
```
と列挙する。

### 平均や個数など合計以外の集計を行う

```cs
model.pivot = SampleDB.Data.ToPivotTableInMemory(
        PivotColumn<MockData>.Build("country", "gender"),
        PivotColumn<MockData>.Build("stock_market"),
        new List<PivotMeasure<MockData>>() {
            PivotMeasure<MockData>.Count("Count",(t)=>t.stock),
            PivotMeasure<MockData>.Sum("Sum",(t)=>t.stock),
            PivotMeasure<MockData>.Average("Avg",(t)=>t.stock),
            PivotMeasure<MockData>.Min("Min",(t)=>t.stock),
            PivotMeasure<MockData>.Max("Max",(t)=>t.stock),
        }
    );
```

### 集計結果を元に値を再計算する集計を行う

```cs
model.pivot = SampleDB.Data.ToPivotTableInMemory(
        PivotColumn<MockData>.Build("country", "gender"),
        PivotColumn<MockData>.Build("stock_market"),
        new List<PivotMeasure<MockData>>() {
            PivotMeasure<MockData>.Count("Count",(t)=>t.stock),
            PivotMeasure<MockData>.Sum("Sum",(t)=>t.stock),
            PivotMeasure<MockData>.Average("Avg",(t)=>t.stock),
            PivotMeasure<MockData>.Min("Min",(t)=>t.stock),
            new ComplexPivotMeasure<MockData>(
                "AvgPrice",
                (values)=> (values.Length==2 && values[0]!=0)?(values[1] / values[0]):0,
                PivotMeasure<MockData>.Sum("Sum",(t)=>t.stock),
                PivotMeasure<MockData>.Sum("Sum",(t)=>t.cost)
            ),
        }
    );
```
ComplexPivotMeasure を使用するとMeasureの値を元に再計算を行える。

### 計算結果を集計軸に使用する

```cs
model.pivot = DB.ToPivotTableInMemory(
        new List<PivotColumn<MockData>>() {
            new PivotColumn<MockData>("initial",(t)=>t.car.Substring(0,1),(t)=>t.car.Substring(0,1)){
                Order=PivotOrder.Descending,
            },
            new PivotColumn<MockData>("car"),
        },
        new List<PivotColumn<MockData>>() {
            new PivotColumn<MockData>("category",(t)=>t.Job.Split(' ').First(),(t)=>t.Job.Split(' ').First()),
            new PivotColumn<MockData>("Job",(t)=>string.Join(" ",t.Job.Split(' ').Skip(1))),
        },
        new List<PivotMeasure<MockData>>() {
            PivotMeasure<MockData>.Average("Avg.Cash",(t)=>t.cash),
        }
    );
```

とする。

```cs
public PivotColumn(string PropertyName, Func<T, string> titleGetter = null, Func<T, dynamic> valueGetter = null) 
```

|パラメータ|設定値|
|---|---|
|PropertyName|プロパティ名、valueGetterが設定されていない場合は`T.PropertyName`を値として参照する。|
|titleGetter|列や行のタイトルとして表示される値を取得する。未設定の場合は値の`ToString()`が使用される。|
|valueGetter|列や行の集計対象の値を取得する。|

### 行列を入れ替える

```cs
var pivot = SampleDB.Data.ToPivotTableInMemory(
        PivotColumn<MockData>.Build("country", "gender"), // 行に展開される軸
        PivotColumn<MockData>.Build("stock_market"), // 列に展開される軸
        PivotMeasure<MockData>.Build("stock") // 集計する値
    ).flip();
```

`flip()`を使う

### 小計や合計を表示する。

```cs
    model.Option.Header[HeaderType.Row].RenderTotal = true;
    model.Option.HeaderCellOption[model.pivot.ColumnByName("country")].RenderTotal = true;
```

`PivotTableRenderOption.Header`や`PivotTableRenderOption.HeaderCellOption`の`RenderTotal`をtrueに設定する。

[PivotTableRenderOption](ToPivotTable.MVC5/PivotTableRenderOption.cs)

## デザインのカスタマイズ

[Site.less](Samples/ASP.Net-Sample/Content/Site.less)
```less
table.pivot {
    display: table;
    border-collapse: separate;
    border-spacing: 0px;
    @ColHeaderBaseColor: #1E5799;
    @RowHeaderBaseColor: #608060;
    @BorderColor: #ddd;
    @measureTitleColor: #b0d0d0;

    .number {
        text-align: right;
    }

    .rowtitle {
        .gradientCell(darken(@RowHeaderBaseColor,10%));
    }

    th, td {
        padding: 5px;
        white-space: nowrap;
    }

    .cornerHeader {
        background-color: white;
    }

    .gradientCell(@CellBaseColor) {
        color: white;
        background: @CellBaseColor;
        background: -moz-linear-gradient(top, @CellBaseColor 0%, darken(@CellBaseColor,10%) 60%, lighten(@CellBaseColor,10%) 100%); /* FF3.6-15 */
        background: -webkit-linear-gradient(top, @CellBaseColor 0%, darken(@CellBaseColor,10%) 60%, lighten(@CellBaseColor,10%) 100%); /* Chrome10-25,Safari5.1-6 */
        background: linear-gradient(to bottom, @CellBaseColor 0%, darken(@CellBaseColor,10%) 60%, lighten(@CellBaseColor,10%) 100%); /* W3C, IE10+, FF16+, Chrome26+, Opera12+, Safari7+ */
    }

    .headerRowMixin(@ColHeaderBGColor: @ColHeaderBaseColor) {
        th {
            color: white;
            border-right: #ccc 1px solid;
            border-bottom: #ccc 1px solid;
        }

        .coltitle {
            background-color: darken(@ColHeaderBGColor,5%);
        }

        .cell {
            .gradientCell(@ColHeaderBGColor);
        }

        .colGrandTotal {
            .gradientCell(darken(@ColHeaderBGColor,10%));
        }
    }

    tr.headerRow:nth-child(1) {
        .headerRowMixin(@ColHeaderBaseColor)
    }

    tr.headerRow:nth-child(2) {
        .headerRowMixin(lighten(@ColHeaderBaseColor,10%));
    }

    tr.headerRow:nth-child(3) {
        .headerRowMixin(lighten(@ColHeaderBaseColor,20%));
    }

    tr.headerRow:nth-child(4) {
        .headerRowMixin(lighten(@ColHeaderBaseColor,30%));
    }

    .measureTitle {
        .gradientCell(@measureTitleColor);
        white-space: nowrap;
    }

    tr.dataRow {
        td, th {
            border-bottom: @BorderColor 1px solid;
        }

        &:hover {
            background-color: #eee;
        }

        th.cell {
            vertical-align: top;
            border-right: #ccc 1px solid;
            border-bottom: #ccc 1px solid;

            &.ch-0 {
                .gradientCell(lighten(@RowHeaderBaseColor,10%));
            }

            &.ch-1 {
                .gradientCell(lighten(@RowHeaderBaseColor,20%));
            }

            &.ch-2 {
                .gradientCell(lighten(@RowHeaderBaseColor,30%));
            }

            &.GrandTotal {
                .gradientCell(darken(@RowHeaderBaseColor,10%));
            }
        }
    }
}
```

## ヘッダの固定

```css
div.pivot-host {
    height: 800px;
    width: 100%;
    overflow: auto;
}
```

```js
$(function () {
    let table = $("table.pivot");
    let fixedRow = table.data("hrows");
    let fixedCol = table.data("hcols");
    let top = 0;
    for (let i = 0; i < fixedRow; i++) {
        let cell = $("table.pivot>thead>tr.headerRow>.cell.rh-" + i);
        if (cell.length === 0) break;
        $("table.pivot>thead>tr.headerRow>.rh-" + i).css({
            "position": "sticky",
            "top": top,
            "z-index": 1
        });
        top += cell.outerHeight();
    }
    $("table.pivot>thead>tr.headerRow>.measureTitle").css({
        "position": "sticky",
        "top": top,
        "z-index": 1
    });
    $("table.pivot>thead>tr.headerRow>.rowtitle").css({
        "position": "sticky",
        "top": top,
        "z-index": 1
    });

    let left = 0;
    for (let i = 0; i < fixedCol; i++) {
        let cell = $("table.pivot tr.dataRow .ch-" + i);
        if (cell.length === 0) break;
        $("table.pivot .ch-" + i).css({
            "position": "sticky",
            "left": left,
            "z-index": 2
        });
        left += cell.outerWidth();
    }
    $("table.pivot tr.dataRow .measureTitle").css({
        "position": "sticky",
        "left": left,
        "z-index": 2
    });
    $(".cornerHeader").css("z-index", 3);
    $(".coltitle ,.rowtitle").css("z-index", 3);

});
```

