namespace FloatingTools.App.Notes.MathInput;

/// <summary>How a formula's source was written.</summary>
public enum MathInputKind
{
    /// <summary>LaTeX typed by the user; the source is the LaTeX itself.</summary>
    Latex,

    /// <summary>Hebrew or English shorthand interpreted into canonical LaTeX.</summary>
    Shorthand
}

/// <summary>
/// Deterministic categories, never a score. Only <see cref="High"/> is safe for automatic
/// conversion while typing; <see cref="Medium"/> and <see cref="Low"/> convert only when
/// the user explicitly asks for a formula.
/// </summary>
public enum MathConfidence
{
    /// <summary>Trivial math (a lone value, plain arithmetic): explicit requests only.</summary>
    Low,

    /// <summary>Valid math in a form ordinary text also uses (1/2, 4C2, 5!, 7x).</summary>
    Medium,

    /// <summary>Unmistakably math: safe to convert as the user types.</summary>
    High
}

/// <summary>One understood input: canonical LaTeX plus exactly what the user typed.</summary>
public sealed record MathInterpretation(
    string Latex,
    string OriginalInput,
    MathInputKind Kind,
    MathConfidence Confidence)
{
    public bool IsSafeForTyping => Confidence == MathConfidence.High;
}

/// <summary>
/// The synchronous, offline, deterministic boundary between typed input and canonical
/// LaTeX. A future AI interpreter will be a separate, asynchronous and explicit path.
/// </summary>
public interface IMathInputInterpreter
{
    /// <summary>Null when the input is not understood (prose, code, ambiguity).</summary>
    MathInterpretation? Interpret(string input);
}
