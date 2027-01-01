namespace FractalDive.Core.Lab;

/// <summary>Binary complex arithmetic operations.</summary>
public enum EquationOp { Add, Sub, Mul, Div }

/// <summary>Functions supported by the Equation Lab.</summary>
public enum EquationFunc { Conj, Fold }

/// <summary>A node in an iteration expression.</summary>
public abstract record EquationNode;

/// <summary>A complex literal or named constant.</summary>
public sealed record ConstNode(double Re, double Im) : EquationNode;

/// <summary>The pixel parameter c if IsC is true, otherwise the current iterate z.</summary>
public sealed record VarNode(bool IsC) : EquationNode;

/// <summary>Unary negation.</summary>
public sealed record NegNode(EquationNode Inner) : EquationNode;

/// <summary>An ordered pair of operands and their operator.</summary>
public sealed record BinaryNode(EquationOp Op, EquationNode Left, EquationNode Right) : EquationNode;

/// <summary>A base raised to a signed integer power.</summary>
public sealed record PowNode(EquationNode Base, int Exponent) : EquationNode;

/// <summary>A single-argument function call.</summary>
public sealed record FuncNode(EquationFunc Func, EquationNode Inner) : EquationNode;

/// <summary>The original tree and canonical text, or a diagnostic with a zero-based offset.</summary>
public sealed record EquationParseResult(
    bool Success, EquationNode? Root, string? Error, int ErrorPosition, string? CanonicalText);
