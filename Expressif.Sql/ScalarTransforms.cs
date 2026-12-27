using Expressif.Planning;
using Q = DubUrl.QueryModel;

namespace Expressif.Sql;

internal sealed partial class PredicateWriter
{
    private Scalar Transform(Scalar input, LogicalCall call)
    {
        var name = call.Function.CanonicalName;
        if (name.StartsWith("numeric::", StringComparison.Ordinal))
            return Arithmetic(input, call);

        if (call.Arguments.Count != 0)
            throw Unsupported(call);
        if (name.StartsWith("special::coerce-", StringComparison.Ordinal))
            return Convert(input, call);
        if (name.StartsWith("temporal::", StringComparison.Ordinal))
            return Component(input, call);
        if (input.Type != "text")
            throw Unsupported(call);

        var text = input.Expression;
        return name switch
        {
            "text::upper" => new(new Q.Call(Q.Function.Upper, text), "text"),
            "text::lower" => new(new Q.Call(Q.Function.Lower, text), "text"),
            "text::trim" => new(new Q.Call(Q.Function.Trim, text), "text"),
            "text::length" => new(Length(text), "integer"),
            _ => throw Unsupported(call),
        };
    }

    private Scalar Arithmetic(Scalar input, LogicalCall call)
    {
        if (!input.Numeric || call.Arguments is not
            [{ Parameter.Name: "value", Value: LogicalLiteral { Type: "decimal", Value: decimal value } }, ..])
            throw Unsupported(call);
        var op = call.Function.CanonicalName switch
        {
            "numeric::add" => Q.ArithmeticOperator.Add,
            "numeric::subtract" => Q.ArithmeticOperator.Subtract,
            "numeric::multiply" => Q.ArithmeticOperator.Multiply,
            "numeric::divide" => Q.ArithmeticOperator.Divide,
            _ => throw Unsupported(call),
        };
        Q.Expression argument = Bind("operand", value);
        if (op is Q.ArithmeticOperator.Add or Q.ArithmeticOperator.Subtract &&
            call.Arguments is [_, { Parameter.Name: "times", Value: LogicalLiteral { Type: "decimal", Value: decimal times } }]
            && times is >= 0 and <= int.MaxValue && times == decimal.Truncate(times))
            argument = new Q.Arithmetic(argument, Q.ArithmeticOperator.Multiply, Bind("times", (int)times));
        else if (call.Arguments is not ([_] or [_, { Parameter.Name: "times", Value: null, IsExplicit: false }]))
            throw Unsupported(call);
        return new(new Q.Arithmetic(input.Expression, op, argument), "decimal");
    }

    private static Scalar Component(Scalar input, LogicalCall call)
    {
        // Expressif 3.1.1 evaluates clock components on TimeOnly as null.
        // Extracting the database clock here would change the predicate result.
        if (input.Type == "time")
            throw new NotSupportedException("Expressif 3.1.1 does not extract components from TimeOnly values.");
        var part = call.Function.CanonicalName switch
        {
            "temporal::year-of-era" => Q.DatePart.Year,
            "temporal::month-of-year" => Q.DatePart.Month,
            "temporal::day-of-month" => Q.DatePart.Day,
            "temporal::hour-of-day" => Q.DatePart.Hour,
            "temporal::minute-of-hour" => Q.DatePart.Minute,
            "temporal::second-of-minute" => Q.DatePart.Second,
            _ => throw Unsupported(call),
        };
        try
        {
            return new(new Q.Extract(input.Expression, part, input.Kind), "integer");
        }
        catch (ArgumentException error)
        {
            throw new NotSupportedException($"Cannot extract {part} from {input.Type}.", error);
        }
    }

    private static Scalar Convert(Scalar input, LogicalCall call)
    {
        var target = call.Function.CanonicalName switch
        {
            "special::coerce-numeric" => "numeric",
            "special::coerce-int" => "integer",
            "special::coerce-text" => "text",
            "special::coerce-boolean" => "boolean",
            "special::coerce-date" => "date",
            "special::coerce-time" => "time",
            "special::coerce-datetime" => "datetime",
            _ => throw Unsupported(call),
        };
        var output = new Scalar(input.Expression, target);
        if (input.Kind == output.Kind)
            return output;
        if (!Q.ScalarConversion.Supports(input.Kind, output.Kind))
            throw new NotSupportedException($"Unsupported conversion from '{input.Type}' to '{target}'.");

        Q.Expression result = new Q.ScalarConversion(input.Expression, input.Kind, output.Kind);
        if (input.Kind == Q.ScalarType.Decimal && output.Kind == Q.ScalarType.Integer)
        {
            // Expressif accepts only exact integers. Discard a truncated fraction.
            var exact = new Q.Comparison(input.Expression, Q.ComparisonOperator.Equal, result);
            result = new Q.Conditional(exact, result, Q.Literal.From(null));
        }
        return new(result, target);
    }

    private static Q.Predicate Keyword(Q.Expression text, string keyword)
    {
        var normalized = new Q.Call(Q.Function.Lower, new Q.Call(Q.Function.Trim, text));
        return new Q.IsTrue(new Q.Comparison(normalized, Q.ComparisonOperator.Equal, Q.Literal.From(keyword)));
    }

    private static Q.Predicate MissingText(Q.Expression text)
        => new Q.Logical(new Q.NullTest(text), Q.LogicalOperator.Or, Keyword(text, "(null)"));

    private static Q.Expression Length(Q.Expression text)
    {
        // Expressif counts null and empty as zero but whitespace-only text has no count.
        var zero = Q.Literal.From(0);
        var special = new Q.Logical(MissingText(text), Q.LogicalOperator.Or, Keyword(text, "(empty)"));
        var length = new Q.Call(Q.Function.Length, text);
        var trimmed = new Q.Call(Q.Function.Length, new Q.Call(Q.Function.Trim, text));
        var blank = new Q.Logical(new Q.Comparison(length, Q.ComparisonOperator.GreaterThan, zero),
            Q.LogicalOperator.And, new Q.Comparison(trimmed, Q.ComparisonOperator.Equal, zero));
        return new Q.Conditional(special, zero, new Q.Conditional(blank, Q.Literal.From(null), length));
    }

    private Q.Predicate Match(Scalar input, LogicalCall call)
    {
        if (input.Type != "text" || call.Arguments is not
            [{ Parameter.Name: "reference", Value: LogicalLiteral { Type: "text", Value: string value } },
                { Parameter.Name: "comparer", IsExplicit: false, Value: null }])
            throw Unsupported(call);
        var op = call.Function.CanonicalName switch
        {
            "text::starts-with" => Q.TextMatchOperator.StartsWith,
            "text::ends-with" => Q.TextMatchOperator.EndsWith,
            "text::contains" => Q.TextMatchOperator.Contains,
            _ => throw Unsupported(call),
        };
        var text = input.Expression;
        var present = new Q.Not(MissingText(text));
        if (value.Length == 0 || value.Trim().Equals("(empty)", StringComparison.OrdinalIgnoreCase))
            return present;
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("(null)", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("A blank or special null search has no portable literal matching semantics.");
        var searchable = new Q.Logical(present, Q.LogicalOperator.And, new Q.Not(Keyword(text, "(empty)")));
        var search = new Q.TextMatch(text, op, Bind("search", value), Q.TextComparison.IgnoreCase);
        return new Q.Logical(searchable, Q.LogicalOperator.And, new Q.IsTrue(search));
    }
}
