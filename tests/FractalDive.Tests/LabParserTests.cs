using FractalDive.Core.Lab;
using Xunit;

namespace FractalDive.Tests;

/// <summary>Equation Lab language, bytecode and CPU reference behavior.</summary>
public class LabParserTests
{
    private const string ComplexError = "That equation is too complicated — try a simpler one.";
    private const string PowerError = "Powers need a whole number, like z^2 or z^3.";
    private const string GapError = "Put a + - * or / between those — I can't guess.";

    private static EquationParseResult Parse(string text)
    {
        var result = EquationParser.Parse(text);
        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Root);
        Assert.NotNull(result.CanonicalText);
        return result;
    }

    private static LabProgram Compile(string text)
    {
        var result = Parse(text);
        Assert.True(LabCompiler.TryCompile(result.Root!, result.CanonicalText!, out var program, out var error), error);
        Assert.NotNull(program);
        Assert.Null(error);
        Assert.Equal(result.CanonicalText, program.CanonicalText);
        return program;
    }

    [Theory]
    [InlineData(" Z ^ (+2) + C ", "z^2 + c")]
    [InlineData("z^3−z+c", "z^3 - z + c")]
    [InlineData("z^2+z+c", "z^2 + z + c")]
    [InlineData("CONJ( z )^2+c", "conj(z)^2 + c")]
    [InlineData("–(z+c)", "-(z + c)")]
    [InlineData("z÷(z—1)", "z / (z - 1)")]
    [InlineData("Fold(z)^2+C", "fold(z)^2 + c")]
    [InlineData("PI×i·E", "pi * i * e")]
    [InlineData("+.5+1e3+2.5E-2", "0.5 + 1000 + 0.025")]
    [InlineData("(-z)^(-3)", "(-z)^-3")]
    [InlineData("-z^2", "-z^2")]
    [InlineData("(z^2)^3", "(z^2)^3")]
    [InlineData("z-(c-z)", "z - (c - z)")]
    [InlineData("z/(c*z)", "z / (c * z)")]
    public void CanonicalTextPreservesTree(string input, string expected)
    {
        var result = Parse(input);
        Assert.Equal(expected, result.CanonicalText);
        Assert.Equal(result.Root, Parse(expected).Root);
    }

    [Theory]
    [InlineData(null, 0, "Type an equation first — try one of the examples.")]
    [InlineData("", 0, "Type an equation first — try one of the examples.")]
    [InlineData(" \t", 0, "Type an equation first — try one of the examples.")]
    [InlineData("  foo", 2, "I don't know 'foo'. You can use z, c, i, pi and e.")]
    [InlineData("abs(z)", 0, "'abs' isn't in the Lab yet. You can use conj(...) and fold(...).")]
    [InlineData("z + sin (c)", 4, "'sin' isn't in the Lab yet. You can use conj(...) and fold(...).")]
    [InlineData("z=$", 1, "Use just the right-hand side — like z^2 + c (no '=' needed).")]
    [InlineData("z^=", 2, "Use just the right-hand side — like z^2 + c (no '=' needed).")]
    [InlineData("z^(2,3)", 4, "I can't use ',' here.")]
    [InlineData(" z× $", 4, "I can't use '$' here.")]
    [InlineData("z,c", 1, "I can't use ',' here.")]
    [InlineData("z\0", 1, "I can't use '\0' here.")]
    [InlineData("z + ", 4, "Something is missing after the '+' — the equation ends too soon.")]
    [InlineData("(", 1, "Something is missing after the '(' — the equation ends too soon.")]
    [InlineData("z^", 2, "Something is missing after the '^' — the equation ends too soon.")]
    [InlineData("z*/c", 2, "Something is missing after the '*'.")]
    [InlineData("(z+)", 3, "Something is missing after the '+'.")]
    [InlineData("z+(c", 2, "A '(' is missing its ')'.")]
    [InlineData("z)", 1, "There's a ')' with no '(' to match it.")]
    [InlineData(" )", 1, "There's a ')' with no '(' to match it.")]
    [InlineData("z^2.5", 2, PowerError)]
    [InlineData("z^z", 2, PowerError)]
    [InlineData("z^(1+1)", 4, PowerError)]
    [InlineData("z^2e1", 2, PowerError)]
    [InlineData("z^-17", 2, "That power is too big — powers can be from -16 to 16.")]
    [InlineData("z^999999999999999", 2, "That power is too big — powers can be from -16 to 16.")]
    [InlineData("2i", 1, GapError)]
    [InlineData("2e", 1, GapError)]
    [InlineData("2E+", 1, GapError)]
    [InlineData("z(c)", 1, GapError)]
    [InlineData("z fold(c)", 2, GapError)]
    [InlineData("(z)2", 3, GapError)]
    [InlineData("z+1e999", 2, "That number is too big.")]
    public void Diagnostic(string? input, int position, string message)
    {
        var result = EquationParser.Parse(input);
        Assert.False(result.Success);
        Assert.Null(result.Root);
        Assert.Null(result.CanonicalText);
        Assert.Equal(message, result.Error);
        Assert.Equal(position, result.ErrorPosition);
    }

    [Fact]
    public void LimitsApplyBeforeFolding()
    {
        Parse("z".PadLeft(200));
        Diagnostic("z".PadLeft(201), 200, "That equation is too long — try a shorter one.");
        Parse(new string('-', 31) + "z");
        Assert.Equal(ComplexError, EquationParser.Parse(new string('-', 32) + "z").Error);
        Assert.Equal(ComplexError, EquationParser.Parse(new string('(', 90) + "z" + new string(')', 90)).Error);
        string group = "(" + string.Join("+", Enumerable.Repeat("1", 16)) + ")";
        string sum = $"{group}+{group}+{group}";
        Parse("-" + sum);
        Assert.Equal(ComplexError, EquationParser.Parse(sum + "+1").Error);
        Parse("z^-16+c^16");
    }

    [Fact]
    public void OnlyVariableFreeSubtreesFold()
    {
        var program = Compile("(2+3)*z");
        Assert.Equal(new double[] { 5, 0 }, program.Consts);
        Assert.Equal(new[] { LabOpcodes.PushConst, 0, LabOpcodes.PushZ, 0, LabOpcodes.Mul, 0 }, program.Code);
        Assert.Equal(new double[] { 2, 0, 3, 0 }, Compile("2+3*c").Consts);
        Assert.Equal(new double[] { 2, 3 }, Compile("fold(conj(-2+3*i))").Consts);
        Assert.Equal(new double[] { 1, 0 }, Compile("0^0").Consts);
        Assert.Equal(new double[] { 0, -0.5 }, Compile("(2*i)^-1").Consts);
    }

    [Theory]
    [InlineData("1/0")]
    [InlineData("z/(2-2)")]
    [InlineData("c+(i^2+1)^-1")]
    public void ConstantZeroDivisorFailsCompilation(string text)
    {
        var result = Parse(text);
        Assert.False(LabCompiler.TryCompile(result.Root!, result.CanonicalText!, out var program, out var error));
        Assert.Null(program);
        Assert.Equal("That equation divides by zero — it would break everywhere.", error);
    }

    [Theory]
    [InlineData("z^2+c", "mandelbrot")]
    [InlineData("c+z^2", "mandelbrot")]
    [InlineData("z^3+c", "multibrot3")]
    [InlineData("c+z^3", "multibrot3")]
    [InlineData("z^4+c", "multibrot4")]
    [InlineData("c+z^4", "multibrot4")]
    [InlineData("z^3-z+c", null)]
    [InlineData("z*z+c", null)]
    [InlineData("c^2+z", null)]
    [InlineData("z^5+c", null)]
    public void MatchesOnlyBuiltInTrees(string text, string? family) =>
        Assert.Equal(family, LabCompiler.MatchBuiltInFamily(Parse(text).Root!));

    [Fact]
    public void EscapeUsesStrictRadiusAndStartsAtZero()
    {
        var program = Compile("z^2+c");
        Assert.Equal(100, LabCompiler.EscapeCount(program, 0, 0, 100));
        Assert.Equal(2, LabCompiler.EscapeCount(program, 2, 0, 100));
        Assert.Equal(100, LabCompiler.EscapeCount(program, -2, 0, 100));
        Assert.Equal(1, LabCompiler.EscapeCount(Compile("z^-1"), 0, 0, 100));
        Assert.Equal(1, LabCompiler.EscapeCount(Compile("c"), 1e200, 0, 100));
    }

    [Fact]
    public void ComplexArithmeticAndRuntimeZeroDivisors()
    {
        Assert.Equal((1.0, 2.0), LabCompiler.Evaluate(Compile("z/c"), -1, 3, 1, 1));
        Assert.Equal((-2.0, 2.0), LabCompiler.Evaluate(Compile("z^3"), 1, 1, 0, 0));
        Assert.Equal((0.0, -0.5), LabCompiler.Evaluate(Compile("z^-2"), 1, 1, 0, 0));
        Assert.Equal((1.0, 0.0), LabCompiler.Evaluate(Compile("z^0"), 0, 0, 0, 0));
        Assert.Equal((-3.0, -2.0), LabCompiler.Evaluate(Compile("-fold(z)-conj(c)"), -2, -3, 1, 1));
        foreach (string text in new[] { "1/z", "z^-1" })
        {
            var result = LabCompiler.Evaluate(Compile(text), 0, 0, 0, 0);
            Assert.True(double.IsNaN(result.Re) && double.IsNaN(result.Im));
        }
    }

    [Fact]
    public void StackLimitUsesEmittedInstructions()
    {
        static string Nested(int count) => string.Concat(Enumerable.Repeat("z+(", count - 1))
            + "c" + new string(')', count - 1);

        foreach (string text in new[] { Nested(16), "z^2+c", "fold(-z)/(conj(c)-(z*5))", "(2+3)*i" })
        {
            var program = Compile(text);
            int depth = 0, peak = 0;
            for (int i = 0; i < program.Code.Length; i += 2)
            {
                int op = program.Code[i];
                if (op <= LabOpcodes.PushC) depth++;
                else if (op <= LabOpcodes.Div) depth--;
                Assert.True(depth > 0);
                peak = Math.Max(peak, depth);
            }
            Assert.Equal(1, depth);
            Assert.Equal(peak, program.StackDepth);
        }
        var result = Parse(Nested(17));
        Assert.False(LabCompiler.TryCompile(result.Root!, result.CanonicalText!, out var failed, out var error));
        Assert.Null(failed);
        Assert.Equal(ComplexError, error);
    }
}
