using System.Globalization;

namespace FractalDive.Core.Lab;

/// <summary>Parses an Equation Lab iteration and formats its unfolded expression.</summary>
public static class EquationParser
{
    public const int MaxInputLength = 200;
    public const int MaxNodes = 96;
    public const int MaxDepth = 32;
    public const int MaxPower = 16;

    internal const string TooComplex = "That equation is too complicated — try a simpler one.";
    private const string WholePower = "Powers need a whole number, like z^2 or z^3.";

    /// <summary>Returns a diagnostic in the original character coordinates on failure.</summary>
    public static EquationParseResult Parse(string? text)
    {
        if (text is { Length: > MaxInputLength })
            return new(false, null, "That equation is too long — try a shorter one.", MaxInputLength, null);
        if (string.IsNullOrWhiteSpace(text))
            return new(false, null, "Type an equation first — try one of the examples.", 0, null);

        string input = text.Replace('−', '-').Replace('–', '-').Replace('—', '-')
            .Replace('×', '*').Replace('·', '*').Replace('÷', '/');
        try
        {
            var reader = new Reader(input);
            var root = reader.Expression(0);
            if (reader.Current == ')')
                throw reader.Error("There's a ')' with no '(' to match it.");
            if (Depth(root) > MaxDepth)
                throw reader.Error(TooComplex);
            return new(true, root, null, -1, Format(root));
        }
        catch (ParseError error)
        {
            return new(false, null, error.Message, error.Position, null);
        }
    }

    private sealed class ParseError(string message, int position) : Exception(message)
    {
        public int Position => position;
    }

    private sealed class Reader(string input)
    {
        private int position;
        private int nodes;

        private char At(int index) => index < input.Length ? input[index] : '\0';

        public char Current
        {
            get
            {
                while (char.IsWhiteSpace(At(position))) position++;
                return At(position);
            }
        }

        public ParseError Error(string message) => new(message, position);

        private ParseError Unexpected(char ch) => Error(ch == '='
            ? "Use just the right-hand side — like z^2 + c (no '=' needed)."
            : $"I can't use '{ch}' here.");

        private ParseError Missing(char op) => Error(position == input.Length
            ? $"Something is missing after the '{op}' — the equation ends too soon."
            : $"Something is missing after the '{op}'.");

        private EquationNode Count(EquationNode node)
        {
            if (++nodes > MaxNodes) throw Error(TooComplex);
            return node;
        }

        public EquationNode Expression(int depth, char after = '\0', int minimum = 1)
        {
            var left = Unary(depth, after);
            while (true)
            {
                char ch = Current;
                if (position == input.Length || ch == ')') return left;
                if (char.IsLetter(ch) || char.IsAsciiDigit(ch) || ch == '(' ||
                    (ch == '.' && char.IsAsciiDigit(At(position + 1))))
                    throw Error("Put a + - * or / between those — I can't guess.");

                var op = ch switch
                {
                    '+' => EquationOp.Add,
                    '-' => EquationOp.Sub,
                    '*' => EquationOp.Mul,
                    '/' => EquationOp.Div,
                    _ => throw Unexpected(ch)
                };
                int precedence = Precedence(op);
                if (precedence < minimum) return left;
                position++;
                var right = Expression(depth, ch, precedence + 1);
                left = Count(new BinaryNode(op, left, right));
            }
        }

        private EquationNode Unary(int depth, char after)
        {
            if (depth > 64) throw Error(TooComplex);
            char ch = Current;
            if (ch is '+' or '-')
            {
                position++;
                var inner = Unary(depth + 1, ch);
                return ch == '-' ? Count(new NegNode(inner)) : inner;
            }

            EquationNode node;
            if (ch == '(')
                node = Group(depth);
            else if (char.IsLetter(ch))
                node = Identifier(depth);
            else if (char.IsAsciiDigit(ch) || (ch == '.' && char.IsAsciiDigit(At(position + 1))))
                node = Number();
            else if (ch == ')' && after == '\0')
                throw Error("There's a ')' with no '(' to match it.");
            else if (after == '\0')
                throw Unexpected(ch);
            else if (position == input.Length || ch is ')' or '*' or '/' or '^')
                throw Missing(after);
            else
                throw Unexpected(ch);

            if (Current != '^') return node;
            position++;
            return Count(new PowNode(node, Exponent()));
        }

        private EquationNode Group(int depth)
        {
            int start = position++;
            var inner = Expression(depth + 1, '(');
            Close(start);
            return inner;
        }

        private void Close(int start)
        {
            if (Current != ')') throw new ParseError("A '(' is missing its ')'.", start);
            position++;
        }

        private EquationNode Identifier(int depth)
        {
            int start = position;
            while (char.IsLetter(At(position))) position++;
            string name = input[start..position];
            string key = name.ToLowerInvariant();
            bool call = Current == '(';
            return key switch
            {
                "z" => Count(new VarNode(false)),
                "c" => Count(new VarNode(true)),
                "i" => Count(new ConstNode(0, 1)),
                "pi" => Count(new ConstNode(Math.PI, 0)),
                "e" => Count(new ConstNode(Math.E, 0)),
                "conj" or "fold" when call => Count(new FuncNode(
                    key == "conj" ? EquationFunc.Conj : EquationFunc.Fold, Group(depth))),
                _ when call => throw new ParseError($"'{name}' isn't in the Lab yet. You can use conj(...) and fold(...).", start),
                _ => throw new ParseError($"I don't know '{name}'. You can use z, c, i, pi and e.", start)
            };
        }

        private void Digits()
        {
            while (char.IsAsciiDigit(At(position))) position++;
        }

        private bool Scientific()
        {
            if (At(position) is not ('e' or 'E')) return false;
            int next = position + 1;
            if (At(next) is '+' or '-') next++;
            return char.IsAsciiDigit(At(next));
        }

        private EquationNode Number()
        {
            int start = position;
            Digits();
            if (At(position) == '.')
            {
                position++;
                Digits();
            }
            if (Scientific())
            {
                position++;
                if (At(position) is '+' or '-') position++;
                Digits();
            }
            if (!double.TryParse(input.AsSpan(start, position - start), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                throw new ParseError("That number is too big.", start);
            return Count(new ConstNode(value, 0));
        }

        private int Exponent()
        {
            int opening = -1;
            char after = '^';
            if (Current == '(')
            {
                opening = position++;
                after = '(';
            }
            char sign = Current;
            int start = position;
            if (sign is '+' or '-')
            {
                after = sign;
                position++;
            }
            char first = Current;
            if (position == input.Length || first is ')' or '*' or '/' or '^')
                throw Missing(after);
            if (!char.IsAsciiDigit(first)) throw InvalidExponent(first);
            int digits = position;
            Digits();
            if (At(position) == '.' || Scientific()) throw new ParseError(WholePower, digits);
            if (!int.TryParse(input.AsSpan(digits, position - digits), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int value) || value > MaxPower)
                throw new ParseError("That power is too big — powers can be from -16 to 16.", start);
            if (opening >= 0)
            {
                if (Current != ')' && position < input.Length) throw InvalidExponent(Current);
                Close(opening);
            }
            return sign == '-' ? -value : value;
        }

        private ParseError InvalidExponent(char ch) =>
            char.IsLetterOrDigit(ch) || ch is '(' or '+' or '-' or '*' or '/' or '^' or '.'
                ? Error(WholePower)
                : Unexpected(ch);
    }

    private static int Depth(EquationNode node) => node switch
    {
        BinaryNode b => 1 + Math.Max(Depth(b.Left), Depth(b.Right)),
        NegNode n => 1 + Depth(n.Inner),
        FuncNode f => 1 + Depth(f.Inner),
        PowNode p => 1 + Depth(p.Base),
        _ => 1
    };

    private static int Precedence(EquationOp op) => op is EquationOp.Add or EquationOp.Sub ? 1 : 2;

    private static string Format(EquationNode node, int minimum = 0)
    {
        int precedence = node switch
        {
            BinaryNode b => Precedence(b.Op),
            NegNode => 3,
            PowNode => 4,
            _ => 5
        };
        // Equal-precedence right operands need parentheses to preserve evaluation order.
        string text = node switch
        {
            ConstNode c => Constant(c),
            VarNode v => v.IsC ? "c" : "z",
            NegNode n => "-" + Format(n.Inner, 3),
            BinaryNode b => $"{Format(b.Left, precedence)} {"+-*/"[(int)b.Op]} {Format(b.Right, precedence + 1)}",
            PowNode p => $"{Format(p.Base, 5)}^{p.Exponent.ToString(CultureInfo.InvariantCulture)}",
            FuncNode f => (f.Func == EquationFunc.Conj ? "conj" : "fold") + $"({Format(f.Inner)})",
            _ => throw new InvalidOperationException()
        };
        return precedence < minimum ? $"({text})" : text;
    }

    private static string Constant(ConstNode c)
    {
        static string Real(double value) => value switch
        {
            Math.PI => "pi",
            Math.E => "e",
            _ => value.ToString(CultureInfo.InvariantCulture)
        };

        if (c.Im == 0) return Real(c.Re);
        if (c.Re == 0) return c.Im switch { 1 => "i", -1 => "-i", _ => Real(c.Im) + "i" };
        return $"({Real(c.Re)} {(c.Im < 0 ? "-" : "+")} {Real(Math.Abs(c.Im))}i)";
    }
}
