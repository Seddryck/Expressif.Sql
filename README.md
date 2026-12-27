# Expressif.Sql

Translate an analyzed Expressif predicate into a [DubUrl.QueryModel](https://github.com/Seddryck/DubUrl.QueryModel) predicate and named parameter values. The package references Expressif.Core and DubUrl.QueryModel. It works on .NET 8, 9 and 10 without a database connection.

## Example

Add `Expressif.Sql` to your application. This example also uses `Expressif.Library` 3.1.1 to plan expressions with the built-in vocabulary. The library itself depends on `Expressif.Core` 3.1.1 and `DubUrl.QueryModel` 0.2.0.

Expressif 3.1.1 loads XML documentation when starting the planner. Include the following property in the application project so the SDK copies these files from NuGet packages.

```xml
<PropertyGroup>
  <CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>
</PropertyGroup>
```

```csharp
using Expressif.Library.Composition;
using Expressif.Planning;
using Expressif.Sql;
using Expressif.Syntax;

var schema = new RecordLogicalSchema(
    new Dictionary<string, LogicalSchemaField>
    {
        ["amount"] = new(new ScalarLogicalSchema("decimal", true))
    },
    AllowsAdditionalFields: false);

var syntax = ExpressionParser.Parse(".amount | greater-than(100) | is-false");
var plan = LogicalPlannerFactory.Create().Build(syntax);
var analyzed = LogicalSchemaAnalyzer.AnalyzePlan(plan, schema);
var result = PredicateTranslator.Translate(analyzed, schema);
```

`result.Predicate` is the following tree. `result.Bindings["threshold"]` contains the decimal value `100m`.

```csharp
new Not(new IsTrue(new Comparison(
    new Column("amount"),
    ComparisonOperator.GreaterThan,
    new Parameter("threshold"))))
```

Use the predicate in a QueryModel projection or filter. Pass the bindings separately to the renderer. The database provider chooses the SQL syntax and placeholder order.

## Supported plans

Start with a declared top-level scalar field. The translator follows the planner's canonical calls and returns a Boolean predicate. Pass the original schema to both analysis and translation so inferred fields cannot silently become database columns.

| Operation | Example |
|---|---|
| Numeric comparison | `.amount \| less-than-or-equal(100)` |
| Arithmetic | `.amount \| add(5) \| multiply(2) \| greater-than(100)` |
| Field comparison | `.amount \| greater-than(.limit)` |
| Boolean tests | `.active \| is-false-or-null` |
| Logical composition | `.amount \| greater-than(2) \|AND less-than(5)` |
| Null tests | `.name \| is-not-null` |
| Text transforms | `.name \| trim \| length \| greater-than(3)` |
| Literal text search | `.name \| contains("50%_off")` |
| Numeric date or time parts | `.created \| year-of-era \| greater-than(2020)` |
| Explicit conversions | `.amountText \| coerce-numeric \| greater-than(100)` |

The numeric comparisons are equal-to, greater-than, greater-than-or-equal, less-than and less-than-or-equal. Use a decimal literal or a numeric column from the same record as the reference. A null receiver compares false. Expressif 3.1.1 uses zero for a missing numeric reference. Addition, subtraction, multiplication and fractional division use bound literals. Division by zero returns null.

Truth tests include is-true, is-false, is-true-or-null, is-false-or-null and not. A nullable Boolean field differs from a comparison whose result has already been normalized. For the example above, a null amount matches after is-false. AND and OR preserve the planner's branch structure. The translator validates each branch against the same receiver, including the specific receiver-type conflict reported by the 3.1.1 planner for these combinators. Other diagnostics are rejected.

Trim, upper, lower and length can precede a predicate. Starts-with, ends-with and contains use the default ignore-case comparer and treat search strings literally. Text null tests also recognize the trimmed, case-insensitive `(null)` marker. Length counts null and empty as zero and returns null for untrimmed whitespace-only text. Exact Unicode casing, whitespace and length behavior depends on the target engine. Explicit comparer arguments, whitespace-only searches and special null search values are rejected.

For dates and date-times use year-of-era, month-of-year and day-of-month. For date-times use hour-of-day, minute-of-hour and second-of-minute. Expressif 3.1.1 does not extract these components from TimeOnly. A direct time-only component call therefore raises NotSupportedException. Offset-aware extraction requires a provider that preserves the stored offset.

### Explicit conversions

| Source | Supported targets |
|---|---|
| Text | Numeric, integer, Boolean, ISO date, time and local date-time |
| Integer | Numeric, Boolean, text |
| Decimal or numeric | Exact integer, Boolean |
| Boolean | Integer, text |
| Date-time | Date, time |

Use coerce-numeric, coerce-int, coerce-boolean, coerce-text, coerce-date, coerce-time or coerce-datetime. Direct numeric comparison on a text field is rejected. Use invariant decimal strings without grouping, true/false or 1/0, and ISO calendar dates and clock times with seconds. Culture-specific input formats and arbitrary precision are outside the portable subset. The renderer may reject a supported model node if its dialect cannot implement it.

The result contains named values for user literals. A first numeric threshold keeps the key `threshold`. Further comparisons use `threshold2` and so on. The renderer determines physical parameter order and may repeat a binding. The package does not reference a database provider.

## Build and test

Use the .NET 10 SDK, the .NET 8, 9 and 10 runtimes and PowerShell 7.3 or later.

```powershell
./build/Test.ps1
./build/Pack.ps1
```

The test script restores locked packages, builds the solution and runs each target framework. The pack script checks the NuGet package, symbols and dependency groups, then runs the example above against the packaged library. No database or sibling checkout is required.

## Releases

Expressif.Sql has its own version in `Directory.Build.props`. Update `Version` for the next release and refresh the lock files when dependencies change. Changes to `ExpressifVersion` select the published Expressif packages used by the translator and tests.

Pull requests and pushes to `main` run CI on Linux and Windows and build a package for review. Before the first release configure NuGet trusted publishing for owner `Seddryck`, repository `Seddryck/Expressif.Sql`, workflow `ci.yml` and package `Expressif.Sql`.

To release a merged version, push a matching Git tag, for example `v0.2.0`. The workflow checks that the tagged commit belongs to `main`, runs the tests, publishes the verified package and symbols to NuGet, then attaches the same artifacts to a GitHub release. Expressif releases do not trigger this workflow.
