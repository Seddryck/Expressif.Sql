# Expressif.Sql

Translate an analyzed Expressif predicate into a [DubUrl.QueryModel](https://github.com/Seddryck/DubUrl.QueryModel) predicate and named parameter values. The package references Expressif.Core and DubUrl.QueryModel. It works on .NET 8, 9 and 10 without a database connection.

## Example

Add `Expressif.Sql` to your application. This example also uses `Expressif.Library` 3.1.1 to plan expressions with the built-in vocabulary. The library itself depends on `Expressif.Core` 3.1.1 and `DubUrl.QueryModel` 0.1.0.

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

The first call must read a declared top-level numeric field (`integer`, `decimal` or `numeric`). The next call must be `greater-than` with a decimal literal. Zero or more `is-false` calls can follow. Translation uses the canonical calls resolved by the planner, so aliases produce the same tree.

Expressif treats a comparison against a null amount as false. `IsTrue` converts the unknown comparison result to false before negation. The example therefore matches 99, 100 and null, and excludes 101.

Pass the same declared record schema to analysis and translation. Analysis can infer additional field requirements. Translation checks the original declaration to reject unknown fields. Unsupported plans, implicit conversions and analysis diagnostics cause a `NotSupportedException`.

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

To release a merged version, push a matching Git tag, for example `v0.1.0`. The workflow checks that the tagged commit belongs to `main`, runs the tests, publishes the verified package and symbols to NuGet, then attaches the same artifacts to a GitHub release. Expressif releases do not trigger this workflow.
