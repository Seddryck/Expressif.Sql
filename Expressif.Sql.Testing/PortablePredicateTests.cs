using Expressif.Bindings;
using Expressif.Library.Composition;
using Expressif.Planning;
using Expressif.Syntax;
using Q = DubUrl.QueryModel;

namespace Expressif.Sql.Testing;

public class PortablePredicateTests
{
    private static PredicateTranslation Translate(string text, string type, string referenceType = "decimal")
    {
        var schema = new RecordLogicalSchema(new Dictionary<string, LogicalSchemaField>
        {
            ["v"] = new(new ScalarLogicalSchema(type, true)),
            ["ref"] = new(new ScalarLogicalSchema(referenceType, true)),
        }, false);
        var plan = LogicalPlannerFactory.Create().Build(ExpressionParser.Parse(text));
        return PredicateTranslator.Translate(LogicalSchemaAnalyzer.AnalyzePlan(plan, schema), schema);
    }

    private static PredicateTranslation Check(string text, string type, params object?[] values)
    {
        var result = Translate(text, type);
        var actual = new ExpressionFactory(new ExpressionBinder()).Create(text);
        foreach (var value in values)
        {
            var row = new Dictionary<string, object?> { ["v"] = value };
            var expected = actual.Evaluate(row);
            var evaluated = new ModelEvaluator(row, result.Bindings).Evaluate(result.Predicate);
            Assert.That(evaluated, Is.EqualTo(expected), $"{text} on '{value ?? "NULL"}'");
        }
        return result;
    }

    [TestCase("equal-to", Q.ComparisonOperator.Equal)]
    [TestCase("is-greater-than-or-equal", Q.ComparisonOperator.GreaterThanOrEqual)]
    [TestCase("less-than", Q.ComparisonOperator.LessThan)]
    [TestCase("less-than-or-equal", Q.ComparisonOperator.LessThanOrEqual)]
    public void ComparisonsPreserveBoundaries(string call, Q.ComparisonOperator op)
    {
        foreach (var type in new[] { "integer", "numeric", "decimal" })
        {
            var comparison = Check($".v | {call}(3)", type, 2, 3, 4, null);
            Assert.That(comparison.Predicate, Is.EqualTo(new Q.IsTrue(
                new Q.Comparison(new Q.Column("v"), op, new Q.Parameter("threshold")))));
            Check($".v | {call}(3) | is-false", type, 2, 3, 4, null);
        }
    }

    [TestCase("add(5) | multiply(2) | greater-than(10)")]
    [TestCase("subtract(3) | divide(2) | less-than(1.75)")]
    [TestCase("divide(0) | greater-than(1) | is-false")]
    [TestCase("multiply(-2) | less-than(3)")]
    public void ArithmeticPreservesPipelineOrder(string operations)
        => Check(".v | " + operations, "decimal", null, -2m, 0m, 1.5m, 6m, 7m);

    [TestCase("is-true")]
    [TestCase("is-false")]
    [TestCase("is-true-or-null")]
    [TestCase("is-false-or-null")]
    [TestCase("not")]
    public void TruthTablesDistinguishNullableFieldsFromPredicates(string test)
    {
        Check(".v | " + test, "boolean", true, false, null);
        Check(".v | greater-than(0) | " + test, "decimal", -1, 0, 1, null);
    }

    [TestCase("greater-than(2) |AND less-than(5)")]
    [TestCase("less-than(0) |OR greater-than(5)")]
    [TestCase("less-than(0) |OR greater-than(1) |AND less-than(5)")]
    public void LogicalBranchesShareInputAndHaveDistinctBindings(string condition)
    {
        var result = Check(".v | " + condition, "decimal", -1m, 0m, 1m, 2m, 3m, 5m, 10m, null);
        Assert.That(result.Predicate, Is.TypeOf<Q.Logical>());
        Assert.That(result.Bindings.Keys, Does.Contain("threshold2"));
        Assert.That(result.Bindings.Count, Is.EqualTo(condition.Count(c => c == '(')));
    }

    [TestCase("is-null")]
    [TestCase("is-not-null")]
    public void NullTestsRecognizeSpecialText(string test)
    {
        Check(".v | " + test, "text", null, DBNull.Value, "", "(null)", " (NULL) ", "hello");
        Check(".v | " + test, "boolean", null, true, false);
        Assert.That(Check(".v | " + test, "integer", 0, null).Bindings, Is.Empty);
    }

    [TestCase("trim | length | greater-than(2)")]
    [TestCase("upper | lower | length | equal-to(0)")]
    [TestCase("length | less-than(1)")]
    [TestCase("trim | upper | starts-with(\"AB\")")]
    [TestCase("lower | ends-with(\"é\")")]
    [TestCase("contains(\"%_!'\")")]
    [TestCase("contains(\"\")")]
    [TestCase("contains(\"A\") |OR starts-with(\"%\")")]
    public void TextOperatorsPreserveLiteralInput(string pipeline)
        => Check(".v | " + pipeline, "text", null, "", "   ", "aB", " ab ", "Été", "x%_!'x", "(null)", "(empty)");

    [TestCase("year-of-era", 2024)]
    [TestCase("month-of-year", 2)]
    [TestCase("day-of-month", 29)]
    [TestCase("hour-of-day", 23)]
    [TestCase("minute-of-hour", 59)]
    [TestCase("second-of-minute", 58)]
    public void ExtractsNumericComponents(string part, int value)
        => Check($".v | {part} | equal-to({value})", "datetime",
            new DateTime(2024, 2, 29, 23, 59, 58), new DateTime(2025, 1, 1), null);

    [Test]
    public void ExplicitConversionsPreserveNullAndInvalidValues()
    {
        Check(".v | coerce-numeric | greater-than(2)", "text", "2.5", null, "", "-10", "bad");
        Check(".v | coerce-int | greater-than(2)", "text", "2147483648", null, "4", "bad");
        Check(".v | coerce-int | greater-than(2)", "decimal", 3m, 3.5m, 2147483648m, null);
        Check(".v | coerce-boolean | is-true", "text", "true", "0", "1", "false", null, "bad");
        Check(".v | coerce-text | starts-with(\"1\")", "integer", 12, 3, -1, null);
        Check(".v | coerce-date | day-of-month | equal-to(29)", "text", "2024-02-29", "bad", null);
        Check(".v | coerce-time | is-not-null", "text", "22:01:02", "bad", null);
        Check(".v | coerce-datetime | year-of-era | greater-than(2000)", "text", "2024-02-29T23:59:58", "bad", null);
    }

    [TestCase(".v | greater-than(.ref)")]
    [TestCase(".v | equal-to(.ref) | is-false")]
    [TestCase(".v | less-than-or-equal(.ref)")]
    [TestCase(".v | greater-than(.v)")]
    public void ReferencesAreColumnsWithoutLiteralBindings(string text)
    {
        var result = Translate(text, "decimal");
        Assert.That(result.Bindings, Is.Empty);
        var expression = new ExpressionFactory(new ExpressionBinder()).Create(text);
        decimal?[] values = [null, -1, 0, 1];
        foreach (var v in values)
        foreach (var reference in values)
        {
            var row = new Dictionary<string, object?> { ["v"] = v, ["ref"] = reference };
            Assert.That(new ModelEvaluator(row, result.Bindings).Evaluate(result.Predicate),
                Is.EqualTo(expression.Evaluate(row)), $"left={v}, right={reference}");
        }
    }

    [TestCase(".v | coerce-time | hour-of-day | equal-to(22)", "text")]
    [TestCase(".v | greater-than(.missing)", "decimal")]
    [TestCase(".v | greater-than(.ref)", "decimal")]
    [TestCase(".v | greater-than(1) |AND contains(\"text\")", "decimal")]
    [TestCase(".v | greater-than(3)", "text")]
    [TestCase(".v | coerce-date | hour-of-day | greater-than(0)", "text")]
    [TestCase(".v | contains(\"test\", \"unknown\")", "text")]
    [TestCase(".v | greater-than(2) |OR is-positive", "decimal")]
    public void RejectsUnsupportedTypesAndBranches(string text, string type)
        => Assert.Throws<NotSupportedException>(() => Translate(text, type, "text"));
}
