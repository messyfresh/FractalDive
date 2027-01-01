using static FractalDive.Core.Lab.LabOpcodes;
using Value = (double Re, double Im);

namespace FractalDive.Core.Lab;

/// <summary>Instruction numbers shared with the GPU interpreter.</summary>
public static class LabOpcodes
{
    public const int PushConst = 0, PushZ = 1, PushC = 2, Add = 3, Sub = 4, Mul = 5,
                     Div = 6, Neg = 7, Pow = 8, Conj = 9, Fold = 10;
}

/// <summary>Opcode/operand pairs, interleaved complex constants and peak stack usage.</summary>
public sealed record LabProgram(int[] Code, double[] Consts, int StackDepth, string CanonicalText);

/// <summary>Compiles iteration trees and provides the CPU reference interpreter.</summary>
public static class LabCompiler
{
    public const int MaxStackDepth = 16;

    /// <summary>Folds constants and emits bounded postfix code in left-to-right order.</summary>
    public static bool TryCompile(EquationNode root, string canonicalText,
        out LabProgram? program, out string? error)
    {
        program = null;
        var folded = Simplify(root);
        if (folded is null)
        {
            error = "That equation divides by zero — it would break everywhere.";
            return false;
        }

        var code = new List<int>();
        var constants = new List<double>();
        int depth = 0, peak = 0;
        Emit(folded);
        if (peak > MaxStackDepth)
        {
            error = EquationParser.TooComplex;
            return false;
        }

        program = new(code.ToArray(), constants.ToArray(), peak, canonicalText);
        error = null;
        return true;

        void Write(int opcode, int operand = 0)
        {
            code.Add(opcode);
            code.Add(operand);
            depth += opcode switch
            {
                PushConst or PushZ or PushC => 1,
                Add or Sub or Mul or Div => -1,
                _ => 0
            };
            peak = Math.Max(peak, depth);
        }

        void Emit(EquationNode node)
        {
            switch (node)
            {
                case ConstNode c:
                    Write(PushConst, constants.Count / 2);
                    constants.Add(c.Re);
                    constants.Add(c.Im);
                    break;
                case VarNode v:
                    Write(v.IsC ? PushC : PushZ);
                    break;
                case BinaryNode b:
                    Emit(b.Left);
                    Emit(b.Right);
                    Write(Opcode(b.Op));
                    break;
                case NegNode n:
                    Emit(n.Inner);
                    Write(Neg);
                    break;
                case PowNode p:
                    Emit(p.Base);
                    Write(Pow, p.Exponent);
                    break;
                case FuncNode f:
                    Emit(f.Inner);
                    Write(Opcode(f.Func));
                    break;
            }
        }
    }

    private static int Opcode(EquationOp op) => op switch
    {
        EquationOp.Add => Add,
        EquationOp.Sub => Sub,
        EquationOp.Mul => Mul,
        EquationOp.Div => Div,
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private static int Opcode(EquationFunc func) => func == EquationFunc.Conj ? Conj : Fold;

    // Null propagates an exact constant zero divisor through the enclosing expression.
    private static EquationNode? Simplify(EquationNode node)
    {
        if (node is ConstNode or VarNode) return node;
        if (node is BinaryNode b)
        {
            var left = Simplify(b.Left);
            var right = Simplify(b.Right);
            if (left is null || right is null || (b.Op == EquationOp.Div && right is ConstNode(0, 0)))
                return null;
            if (left is ConstNode a && right is ConstNode d)
            {
                var result = Binary(Opcode(b.Op), (a.Re, a.Im), (d.Re, d.Im));
                return new ConstNode(result.Re, result.Im);
            }
            return new BinaryNode(b.Op, left, right);
        }

        var (child, opcode, exponent) = node switch
        {
            NegNode n => (n.Inner, Neg, 0),
            PowNode p => (p.Base, Pow, p.Exponent),
            FuncNode f => (f.Inner, Opcode(f.Func), 0),
            _ => throw new ArgumentException(nameof(node))
        };
        var inner = Simplify(child);
        if (inner is null || (exponent < 0 && inner is ConstNode(0, 0))) return null;
        if (inner is ConstNode c)
        {
            var result = Unary(opcode, (c.Re, c.Im), exponent);
            return new ConstNode(result.Re, result.Im);
        }
        return node switch
        {
            NegNode => new NegNode(inner),
            PowNode => new PowNode(inner, exponent),
            FuncNode f => new FuncNode(f.Func, inner),
            _ => throw new ArgumentException(nameof(node))
        };
    }

    /// <summary>Recognizes only the built-in power-plus-parameter trees, in either order.</summary>
    public static string? MatchBuiltInFamily(EquationNode root)
    {
        if (Simplify(root) is not BinaryNode(EquationOp.Add, var left, var right)) return null;
        if (left is VarNode(true)) (left, right) = (right, left);
        if (right is not VarNode(true) || left is not PowNode(VarNode(false), var power)) return null;
        return power switch
        {
            2 => "mandelbrot",
            3 => "multibrot3",
            4 => "multibrot4",
            _ => null
        };
    }

    /// <summary>Runs one iteration using the same complex arithmetic as the kernel.</summary>
    public static (double Re, double Im) Evaluate(LabProgram program, double zr, double zi, double cr, double ci)
    {
        Span<Value> stack = stackalloc Value[MaxStackDepth];
        int count = 0;
        for (int pc = 0; pc < program.Code.Length; pc += 2)
        {
            int op = program.Code[pc], arg = program.Code[pc + 1];
            switch (op)
            {
                case PushConst:
                    stack[count++] = (program.Consts[2 * arg], program.Consts[2 * arg + 1]);
                    break;
                case PushZ:
                    stack[count++] = (zr, zi);
                    break;
                case PushC:
                    stack[count++] = (cr, ci);
                    break;
                case Add or Sub or Mul or Div:
                    count--;
                    stack[count - 1] = Binary(op, stack[count - 1], stack[count]);
                    break;
                default:
                    stack[count - 1] = Unary(op, stack[count - 1], arg);
                    break;
            }
        }
        return stack[0];
    }

    private static Value Binary(int op, Value a, Value b) => op switch
    {
        Add => (a.Re + b.Re, a.Im + b.Im),
        Sub => (a.Re - b.Re, a.Im - b.Im),
        Mul => Multiply(a, b),
        Div => Divide(a, b),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private static Value Unary(int op, Value a, int exponent) => op switch
    {
        Neg => (-a.Re, -a.Im),
        Conj => (a.Re, -a.Im),
        Fold => (Math.Abs(a.Re), Math.Abs(a.Im)),
        Pow => Power(a, exponent),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private static Value Multiply(Value a, Value b) =>
        (a.Re * b.Re - a.Im * b.Im, a.Re * b.Im + a.Im * b.Re);

    private static Value Divide(Value a, Value b)
    {
        double norm = b.Re * b.Re + b.Im * b.Im;
        return ((a.Re * b.Re + a.Im * b.Im) / norm, (a.Im * b.Re - a.Re * b.Im) / norm);
    }

    private static Value Power(Value value, int exponent)
    {
        Value result = (1, 0);
        if (exponent < 0)
        {
            value = Divide(result, value);
            exponent = -exponent;
        }
        while (exponent > 0)
        {
            if ((exponent & 1) != 0) result = Multiply(result, value);
            exponent >>= 1;
            if (exponent > 0) value = Multiply(value, value);
        }
        return result;
    }

    /// <summary>Returns the first escaping iteration, or the cap if none escapes.</summary>
    public static int EscapeCount(LabProgram program, double cr, double ci, int cap)
    {
        Value z = (0, 0);
        for (int n = 0; n < cap; n++)
        {
            z = Evaluate(program, z.Re, z.Im, cr, ci);
            double norm = z.Re * z.Re + z.Im * z.Im;
            if (norm > 4 || double.IsNaN(norm)) return n + 1;
        }
        return cap;
    }
}
