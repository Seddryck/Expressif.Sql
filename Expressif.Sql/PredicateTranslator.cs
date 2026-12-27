using Expressif.Planning;
using Q = DubUrl.QueryModel;

namespace Expressif.Sql;

/// <summary>Translate an analyzed predicate using canonical calls and the original record declaration.</summary>
public static class PredicateTranslator
{
    /// <summary>Build a portable predicate and a separate, immutable set of named bindings.</summary>
    /// <exception cref="NotSupportedException">The input, analysis or an operation cannot be represented.</exception>
    public static PredicateTranslation Translate(AnalyzedLogicalPlan analyzed, RecordLogicalSchema declaredInput)
    {
        ArgumentNullException.ThrowIfNull(analyzed);
        ArgumentNullException.ThrowIfNull(declaredInput);
        if (analyzed.Plan.Definitions.Count != 0 ||
            analyzed.Plan.Pipeline.Items is not [LogicalCall field, LogicalCall first, ..])
            throw new NotSupportedException("Expected a declared record field followed by a predicate.");

        var writer = new PredicateWriter(declaredInput);
        var input = writer.Field(field);
        var predicate = writer.Pipeline(input, analyzed.Plan.Pipeline.Items.Skip(1));
        ValidateAnalysis(analyzed.Analysis, input, first);
        return new PredicateTranslation(predicate, writer.Bindings);
    }

    private static void ValidateAnalysis(SchemaAnalysis analysis, Scalar input, LogicalCall first)
    {
        var name = ((Q.Column)input.Expression).Name;
        if (analysis.Output is not ScalarLogicalSchema { Type: "boolean" } ||
            analysis.Input is not RecordLogicalSchema record || !record.Fields.TryGetValue(name, out var field))
            throw new NotSupportedException("Analysis does not establish a Boolean result for the declared input.");

        // Expressif 3.1.1 constrains the receiver of AND/OR to Boolean even when
        // both predicate branches consume the same numeric or text field. Each
        // branch has already been checked recursively against the declaration.
        if (first.Function.CanonicalName is "boolean::and" or "boolean::or" &&
            analysis.Diagnostics is [{ Code: "schema.conflict" } diagnostic] &&
            diagnostic.Path == $"plan.input.{name}" &&
            diagnostic.Message == $"Schema constraints '{input.Type}' and 'boolean' are incompatible.")
            return;

        if (analysis.Diagnostics.Count != 0 || field.Schema is not ScalarLogicalSchema scalar || scalar.Type != input.Type)
            throw new NotSupportedException("Analysis conflicts with the declared input or contains diagnostics.");
    }
}

internal readonly record struct Scalar(Q.Expression Expression, string Type)
{
    internal bool Numeric => Type is "decimal" or "integer" or "numeric";

    internal Q.ScalarType Kind => Type switch
    {
        "integer" => Q.ScalarType.Integer,
        "decimal" or "numeric" => Q.ScalarType.Decimal,
        "boolean" => Q.ScalarType.Boolean,
        "text" => Q.ScalarType.Text,
        "date" => Q.ScalarType.Date,
        "time" => Q.ScalarType.Time,
        "datetime" => Q.ScalarType.DateTime,
        "datetimeoffset" => Q.ScalarType.DateTimeOffset,
        _ => throw new NotSupportedException($"Unsupported scalar type '{Type}'."),
    };
}

internal sealed partial class PredicateWriter(RecordLogicalSchema schema)
{
    internal Dictionary<string, object?> Bindings { get; } = new(StringComparer.Ordinal);

    private Q.Parameter Bind(string name, object value)
    {
        // Preserve the original 'threshold' key for a single comparison.
        var key = name;
        for (var index = 2; !Bindings.TryAdd(key, value); index++)
            key = name + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new Q.Parameter(key);
    }

    internal Scalar Field(LogicalCall field)
    {
        if (field is not
            {
                ContextDepth: 0,
                Function: { CanonicalName: "record::field", Kind: "function" },
                Arguments: [{ IsSpread: false, Parameter.Name: "name", Value: LogicalLiteral { Type: "text", Value: string name } }],
            } || string.IsNullOrWhiteSpace(name))
            throw new NotSupportedException("Expected a top-level record field with a literal name.");
        if (!schema.Fields.TryGetValue(name, out var column))
            throw new NotSupportedException($"Unknown field '{name}'.");
        if (column.Schema is not ScalarLogicalSchema scalar)
            throw new NotSupportedException($"Expected a scalar field for '{name}'.");
        return new Scalar(new Q.Column(name), scalar.Type);
    }

    internal Q.Predicate Pipeline(Scalar input, IEnumerable<LogicalValue> items)
    {
        var current = input;
        foreach (var item in items)
        {
            if (item is not LogicalCall { ContextDepth: 0 } call || call.Arguments.Any(a => a.IsSpread))
                throw new NotSupportedException("Expected a call in the current record context.");
            current = call.Function.Kind switch
            {
                "predicate" => new Scalar(Predicate(current, call), "boolean"),
                "function" => Transform(current, call),
                _ => throw Unsupported(call),
            };
        }
        return current.Expression as Q.Predicate
            ?? throw new NotSupportedException("The pipeline must end with a predicate.");
    }

    private Q.Predicate Predicate(Scalar input, LogicalCall call)
    {
        var name = call.Function.CanonicalName;
        if (name is "boolean::and" or "boolean::or" && call.Arguments is
            [{ Parameter.Name: "left", Value: LogicalPipeline left }, { Parameter.Name: "right", Value: LogicalPipeline right }])
            return new Q.Logical(Pipeline(input, left.Items),
                name == "boolean::and" ? Q.LogicalOperator.And : Q.LogicalOperator.Or,
                Pipeline(input, right.Items));

        if (name.StartsWith("numeric::", StringComparison.Ordinal))
            return Compare(input, call);
        if (name.StartsWith("text::", StringComparison.Ordinal))
            return Match(input, call);
        if (call.Arguments.Count != 0)
            throw Unsupported(call);
        if (name is "special::is-null" or "special::is-not-null")
        {
            var negative = name == "special::is-not-null";
            if (input.Type != "text")
                return new Q.NullTest(input.Expression, negative ? Q.NullOperator.IsNotNull : Q.NullOperator.IsNull);
            var missing = MissingText(input.Expression);
            return negative ? new Q.Not(missing) : missing;
        }
        if (input.Type != "boolean")
            throw Unsupported(call);

        // A nullable Boolean field is neither true nor false when missing.
        // Predicates produced by this writer already have two-valued semantics.
        Q.Predicate Is(bool expected) => input.Expression is Q.Predicate predicate
            ? expected ? predicate : new Q.Not(predicate)
            : new Q.IsTrue(new Q.Comparison(input.Expression, Q.ComparisonOperator.Equal, Q.Literal.From(expected)));
        return name switch
        {
            "boolean::is-true" => Is(true),
            "boolean::is-false" => Is(false),
            "boolean::is-true-or-null" => new Q.Not(Is(false)),
            "boolean::is-false-or-null" or "boolean::not" => new Q.Not(Is(true)),
            _ => throw Unsupported(call),
        };
    }

    private Q.Predicate Compare(Scalar input, LogicalCall call)
    {
        if (!input.Numeric)
            throw new NotSupportedException($"Unsupported implicit coercion of '{input.Type}' to a numeric value.");
        var op = call.Function.CanonicalName switch
        {
            "numeric::is-equal-to" => Q.ComparisonOperator.Equal,
            "numeric::is-greater-than" => Q.ComparisonOperator.GreaterThan,
            "numeric::is-greater-than-or-equal" => Q.ComparisonOperator.GreaterThanOrEqual,
            "numeric::is-less-than" => Q.ComparisonOperator.LessThan,
            "numeric::is-less-than-or-equal" => Q.ComparisonOperator.LessThanOrEqual,
            _ => throw Unsupported(call),
        };
        Q.Expression reference = call.Arguments switch
        {
            [{ Parameter.Name: "reference", Value: LogicalLiteral { Type: "decimal", Value: decimal value } }]
                => Bind("threshold", value),
            [{ Parameter.Name: "reference", Value: LogicalPipeline { Items: [LogicalCall field] } }]
                => NumericReference(Field(field)),
            _ => throw Unsupported(call),
        };
        return new Q.IsTrue(new Q.Comparison(input.Expression, op, reference));
    }

    private static Q.Expression NumericReference(Scalar reference)
    {
        if (!reference.Numeric)
            throw new NotSupportedException($"A comparison requires a numeric reference, found '{reference.Type}'.");
        // Expressif resolves a missing decimal reference to default(decimal).
        // A missing receiver, on the other hand, makes the comparison false.
        var column = reference.Expression;
        return new Q.Conditional(new Q.NullTest(column), Q.Literal.From(0m), column);
    }

    private static NotSupportedException Unsupported(LogicalCall call)
        => new($"Unsupported operator or operand '{call.Function.CanonicalName}'.");
}
