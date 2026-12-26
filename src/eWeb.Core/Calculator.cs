using System.Globalization;

namespace eWeb.Core;

/// <summary>Evaluates arithmetic typed in the address bar: + - * / % ^, parentheses and decimals.</summary>
public static class Calculator
{
    private const int MaxLength = 200;

    /// <returns>The result as text, or null if the input is not a complete calculation.</returns>
    public static string? TryEvaluate(string input)
    {
        var text = input.Trim().TrimEnd('=').Replace('×', '*').Replace('÷', '/').Replace("**", "^");
        // Something like "2024" or "-5" is not a calculation, and a date such as 2024-01-02 rarely is one either.
        if (text.Length is < 3 or > MaxLength || !text.Any(char.IsDigit) || DateOnly.TryParseExact(text, "yyyy-M-d", out _)) return null;
        if (text.TrimStart('-', '+').IndexOfAny(['+', '-', '*', '/', '%', '^']) < 0) return null;

        var parser = new Parser(text);
        return parser.TryParse(out var value) && double.IsFinite(value)
            ? value.ToString("0.##########", CultureInfo.CurrentCulture) : null;
    }

    private sealed class Parser(string text)
    {
        private int _position;
        private bool _failed;

        public bool TryParse(out double value)
        {
            value = Sum();
            return !_failed && Peek() == '\0';
        }

        private double Sum()
        {
            var value = Product();
            while (!_failed)
            {
                if (Take('+')) value += Product();
                else if (Take('-')) value -= Product();
                else break;
            }
            return value;
        }

        private double Product()
        {
            var value = Signed();
            while (!_failed)
            {
                if (Take('*')) value *= Signed();
                else if (Take('/')) value /= Signed();
                else if (Take('%')) value %= Signed();
                else break;
            }
            return value;
        }

        private double Signed() => Take('-') ? -Signed() : Take('+') ? Signed() : Power();

        private double Power()
        {
            var value = Operand();
            return Take('^') ? Math.Pow(value, Signed()) : value;
        }

        private double Operand()
        {
            if (Take('('))
            {
                var value = Sum();
                if (!Take(')')) _failed = true;
                return value;
            }
            Peek();
            var start = _position;
            while (_position < text.Length && (char.IsAsciiDigit(text[_position]) || text[_position] is '.' or ',')) _position++;
            if (double.TryParse(text[start.._position].Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)) return number;
            _failed = true;
            return 0;
        }

        private bool Take(char expected)
        {
            if (Peek() != expected) return false;
            _position++;
            return true;
        }

        private char Peek()
        {
            while (_position < text.Length && text[_position] == ' ') _position++;
            return _position < text.Length ? text[_position] : '\0';
        }
    }
}
