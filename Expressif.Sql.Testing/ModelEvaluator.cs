using System.Globalization;
using Q = DubUrl.QueryModel;

namespace Expressif.Sql.Testing;

// Interpret the translated tree independently of Expressif and of any SQL dialect.
internal sealed class ModelEvaluator(
    IReadOnlyDictionary<string, object?> row, IReadOnlyDictionary<string, object?> bindings)
{
    internal object? Evaluate(Q.Expression tree) => tree switch
    {
        Q.Column c => row[c.Name] is DBNull ? null : row[c.Name],
        Q.Parameter p => bindings[p.Name],
        Q.Literal l => l.Value,
        Q.IsTrue t => Evaluate(t.Operand) is true,
        Q.Not n => !(bool?)Evaluate(n.Operand),
        Q.NullTest t => (Evaluate(t.Operand) is null) == (t.Operator == Q.NullOperator.IsNull),
        Q.Comparison c => Compare(c),
        Q.Logical l => l.Operator == Q.LogicalOperator.And
            ? (bool?)Evaluate(l.Left) & (bool?)Evaluate(l.Right)
            : (bool?)Evaluate(l.Left) | (bool?)Evaluate(l.Right),
        Q.Conditional c => Evaluate(c.Test) is true ? Evaluate(c.WhenTrue) : Evaluate(c.Otherwise),
        Q.Arithmetic a => Arithmetic(a),
        Q.TextMatch m => Match(m),
        Q.Call c => Call(c),
        Q.Extract e => Part(e),
        Q.ScalarConversion c => ConvertValue(c),
        _ => throw new AssertionException($"Unexpected node {tree}"),
    };

    private bool? Compare(Q.Comparison test)
    {
        var left = Evaluate(test.Left);
        var right = Evaluate(test.Right);
        if (left is null || right is null) return null;
        var order = left switch
        {
            string s => string.CompareOrdinal(s, (string)right),
            bool b => b.CompareTo((bool)right),
            _ => Convert.ToDecimal(left).CompareTo(Convert.ToDecimal(right)),
        };
        return test.Operator switch
        {
            Q.ComparisonOperator.Equal => order == 0,
            Q.ComparisonOperator.NotEqual => order != 0,
            Q.ComparisonOperator.LessThan => order < 0,
            Q.ComparisonOperator.LessThanOrEqual => order <= 0,
            Q.ComparisonOperator.GreaterThan => order > 0,
            Q.ComparisonOperator.GreaterThanOrEqual => order >= 0,
            _ => throw new AssertionException("Unknown comparison"),
        };
    }

    private decimal? Arithmetic(Q.Arithmetic op)
    {
        if (Evaluate(op.Left) is not { } left || Evaluate(op.Right) is not { } right) return null;
        var a = Convert.ToDecimal(left);
        var b = Convert.ToDecimal(right);
        return op.Operator switch
        {
            Q.ArithmeticOperator.Add => a + b,
            Q.ArithmeticOperator.Subtract => a - b,
            Q.ArithmeticOperator.Multiply => a * b,
            Q.ArithmeticOperator.Divide => b == 0 ? null : a / b,
            _ => throw new AssertionException("Unknown operator"),
        };
    }

    private object? Call(Q.Call call)
    {
        if (Evaluate(call.Arguments.Single()) is not string text) return null;
        if (call.Function == Q.Function.Trim) return text.Trim(' ', '\t', '\r', '\n');
        if (call.Function == Q.Function.Upper) return text.ToUpperInvariant();
        if (call.Function == Q.Function.Lower) return text.ToLowerInvariant();
        if (call.Function == Q.Function.Length) return text.Length;
        throw new AssertionException("Unknown text function");
    }

    private bool? Match(Q.TextMatch match)
    {
        if (Evaluate(match.Operand) is not string text || Evaluate(match.Search) is not string value) return null;
        var mode = match.Comparison == Q.TextComparison.IgnoreCase
            ? StringComparison.InvariantCultureIgnoreCase : StringComparison.InvariantCulture;
        return match.Operator switch
        {
            Q.TextMatchOperator.StartsWith => text.StartsWith(value, mode),
            Q.TextMatchOperator.EndsWith => text.EndsWith(value, mode),
            Q.TextMatchOperator.Contains => text.Contains(value, mode),
            _ => throw new AssertionException("Unknown text match"),
        };
    }

    private int? Part(Q.Extract part)
    {
        var value = Evaluate(part.Operand);
        if (value is null) return null;
        var date = value switch
        {
            DateTime d => d,
            DateOnly d => d.ToDateTime(TimeOnly.MinValue),
            TimeOnly t => DateOnly.MinValue.ToDateTime(t),
            DateTimeOffset d => d.DateTime,
            _ => throw new AssertionException("Unexpected temporal value"),
        };
        return part.Part switch
        {
            Q.DatePart.Year => date.Year,
            Q.DatePart.Month => date.Month,
            Q.DatePart.Day => date.Day,
            Q.DatePart.Hour => date.Hour,
            Q.DatePart.Minute => date.Minute,
            Q.DatePart.Second => date.Second,
            _ => throw new AssertionException("Unknown date part"),
        };
    }

    private object? ConvertValue(Q.ScalarConversion c)
    {
        var value = Evaluate(c.Operand);
        var culture = CultureInfo.InvariantCulture;
        if (value is null) return null;
        if (value is string text)
        {
            return c.Target switch
            {
                Q.ScalarType.Decimal => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, culture, out var n) ? n : null,
                Q.ScalarType.Integer => int.TryParse(text, NumberStyles.Integer, culture, out var i) ? i : null,
                Q.ScalarType.Boolean => text.ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null },
                Q.ScalarType.Date => DateOnly.TryParseExact(text, "yyyy-MM-dd", culture, DateTimeStyles.None, out var d) ? d : null,
                Q.ScalarType.Time => TimeOnly.TryParseExact(text, "HH:mm:ss", culture, DateTimeStyles.None, out var t) ? t : null,
                Q.ScalarType.DateTime => DateTime.TryParseExact(text, "yyyy-MM-ddTHH:mm:ss", culture, DateTimeStyles.None, out var dt) ? dt : null,
                _ => throw new AssertionException("Unexpected text conversion"),
            };
        }
        return c.Target switch
        {
            Q.ScalarType.Integer => decimal.Truncate(Convert.ToDecimal(value)) is > int.MaxValue or < int.MinValue
                ? null : (int)Convert.ToDecimal(value),
            Q.ScalarType.Decimal => Convert.ToDecimal(value),
            Q.ScalarType.Text => Convert.ToString(value, culture),
            Q.ScalarType.Boolean => Convert.ToDecimal(value) != 0,
            Q.ScalarType.Date => DateOnly.FromDateTime((DateTime)value),
            Q.ScalarType.Time => TimeOnly.FromDateTime((DateTime)value),
            _ => throw new AssertionException("Unexpected conversion"),
        };
    }
}
