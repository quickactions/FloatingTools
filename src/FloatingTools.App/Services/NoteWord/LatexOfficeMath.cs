using System.Text;
using DocumentFormat.OpenXml;
using M = DocumentFormat.OpenXml.Math;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.App.Services.NoteWord;

/// <summary>
/// LaTeX → Word's native, editable equations (Office Math, OMML), for the LaTeX Notes formulas
/// are written in: what the shorthand converter prints, AI formulas (held to the same command
/// list) and typical imported Markdown math — groups, ^ and _, \frac, \sqrt, \binom, \left…\right,
/// Σ Π ∫ with limits, lim, functions, \mathrm/\text, accents, Greek letters and the usual
/// symbols. Anything else (environments, alignment, unknown commands) returns null: the caller
/// then uses its fallback (a picture of the formula with the LaTeX as alt text), never a
/// half-converted equation. The LaTeX itself is never changed.
/// </summary>
public static class LatexOfficeMath
{
    public const string MathFont = "Cambria Math";
    private const int MaximumLength = 4000;
    private const int MaximumDepth = 48;

    /// <summary>The equation for <paramref name="latex"/>, or null when it uses something this converter does not represent.</summary>
    public static M.OfficeMath? Convert(string latex)
    {
        if (string.IsNullOrWhiteSpace(latex) || latex.Length > MaximumLength) return null;
        try
        {
            var parser = new Parser(latex);
            var items = parser.List(Stop.End);
            return items.Count == 0 ? null : new M.OfficeMath(items);
        }
        catch (NotRepresentable)
        {
            return null;
        }
    }

    /// <summary>A display equation: its own centred math paragraph.</summary>
    public static M.Paragraph? ConvertDisplay(string latex) =>
        Convert(latex) is { } math
            ? new M.Paragraph(new M.ParagraphProperties(new M.Justification { Val = M.JustificationValues.Center }), math)
            : null;

    private sealed class NotRepresentable : Exception;

    private enum Stop { End, Brace, Right, Bracket, Relation }

    private sealed class Parser(string source)
    {
        private int _index;
        private int _depth;

        // ------------------------------------------------------------------ lists and atoms

        public List<OpenXmlElement> List(Stop stop)
        {
            if (++_depth > MaximumDepth) throw new NotRepresentable();
            var items = new List<OpenXmlElement>();
            while (true)
            {
                SkipSpaces();
                if (_index >= source.Length)
                {
                    if (stop is Stop.Brace or Stop.Right or Stop.Bracket) throw new NotRepresentable(); // unclosed
                    break;
                }

                var character = source[_index];
                if (character == '}')
                {
                    // The end of a group (an operand of Σ or lim ends with the group it is in).
                    if (stop is Stop.Brace or Stop.Relation) break;
                    throw new NotRepresentable();
                }

                if (character == ']' && stop == Stop.Bracket) break;
                if (stop == Stop.Relation && IsRelationAhead()) break;
                if (stop is Stop.Right or Stop.Relation && PeekCommand() == "right") break;
                items.AddRange(Item());
            }

            _depth--;
            return items;
        }

        // One atom with its scripts (or a construct that reads what follows it, like Σ and lim).
        private IEnumerable<OpenXmlElement> Item()
        {
            var character = source[_index];
            if (character == '\\')
            {
                var name = ReadCommand();
                if (BigOperators.TryGetValue(name, out var nary)) return [Nary(nary, name)];
                if (name is "lim" or "liminf" or "limsup" or "max" or "min" or "sup" or "inf" or "det" or "gcd" or "Pr")
                    return [LimitFunction(name)];
                if (Functions.Contains(name)) return [Function(name)];
                return [Scripts(CommandAtom(name))];
            }

            return [Scripts(CharacterAtom())];
        }

        private List<OpenXmlElement> CharacterAtom()
        {
            var character = source[_index];
            switch (character)
            {
                case '{':
                    _index++;
                    var group = List(Stop.Brace);
                    Expect('}');
                    return group;
                case '^' or '_':
                    return []; // a script with nothing before it: an empty base
                case '&' or '#' or '%' or '$':
                    throw new NotRepresentable();
                case '~':
                    _index++;
                    return [Run(" ")];
                case '\'':
                    _index++;
                    return [Run("′")];
            }

            if (char.IsAsciiDigit(character))
            {
                var start = _index;
                while (_index < source.Length && (char.IsAsciiDigit(source[_index])
                       || source[_index] == '.' && _index + 1 < source.Length && char.IsAsciiDigit(source[_index + 1]))) _index++;
                return [Run(source[start.._index])];
            }

            _index++;
            if (char.IsSurrogate(character)) throw new NotRepresentable();
            return [Run(character == '-' ? "−" : character == '*' ? "∗" : character.ToString())];
        }

        private List<OpenXmlElement> CommandAtom(string name)
        {
            if (Symbols.TryGetValue(name, out var symbol)) return [Run(symbol)];
            switch (name)
            {
                case ",": return [Run(" ")];
                case ";": return [Run(" ")];
                case ":" or ">": return [Run(" ")];
                case " ": return [Run(" ")];
                case "!": return [];
                case "quad": return [Run(" ")];
                case "qquad": return [Run("  ")];
                case "{" or "}" or "%" or "#" or "&" or "$" or "_": return [Run(name)];
                case "|": return [Run("‖")];
                case "displaystyle" or "textstyle" or "scriptstyle" or "limits" or "nolimits" or "nonumber":
                    return [];
                case "not":
                    return [Run(Negated())];
                case "big" or "Big" or "bigg" or "Bigg" or "bigl" or "bigr" or "Bigl" or "Bigr" or "biggl" or "biggr" or "Biggl" or "Biggr" or "bigm" or "Bigm":
                    return [Run(DelimiterText(ReadDelimiter()))];
                case "frac" or "dfrac" or "tfrac" or "cfrac":
                    return [new M.Fraction(new M.Numerator(Argument()), new M.Denominator(Argument()))];
                case "binom" or "dbinom" or "tbinom":
                    return [Delimiter("(", ")", [new M.Fraction(new M.FractionProperties(new M.FractionType { Val = M.FractionTypeValues.NoBar }),
                        new M.Numerator(Argument()), new M.Denominator(Argument()))])];
                case "sqrt":
                    return [Root()];
                case "left":
                    return [LeftRight()];
                case "mathrm" or "operatorname" or "textrm" or "mathup":
                    return [Run(RawArgument(), plain: true)];
                case "text" or "textnormal" or "mbox":
                    return [TextRun(RawArgument(keepSpaces: true))];
                case "mathit" or "textit":
                    return [Run(RawArgument())];
                case "mathbf" or "textbf" or "boldsymbol" or "bm":
                    return [Run(RawArgument(), bold: true)];
                case "mathbb":
                    return [Run(string.Concat(RawArgument().Select(letter => DoubleStruck.TryGetValue(letter, out var struck) ? struck : throw new NotRepresentable())))];
                case "bar" or "overline":
                    return [new M.Bar(new M.BarProperties(new M.Position { Val = M.VerticalJustificationValues.Top }), new M.Base(Argument()))];
                case "underline":
                    return [new M.Bar(new M.BarProperties(new M.Position { Val = M.VerticalJustificationValues.Bottom }), new M.Base(Argument()))];
                case "hat" or "widehat": return [Accent("̂")];
                case "tilde" or "widetilde": return [Accent("̃")];
                case "vec": return [Accent("⃗")];
                case "dot": return [Accent("̇")];
                case "ddot": return [Accent("̈")];
                default:
                    throw new NotRepresentable(); // \begin, \\, \color, anything unknown
            }
        }

        // \not\in, \not=, \not\subseteq: the negated relation (a combining slash for any other symbol).
        private string Negated()
        {
            SkipSpaces();
            if (_index >= source.Length) throw new NotRepresentable();
            if (source[_index] != '\\')
            {
                var character = source[_index++];
                return character switch { '=' => "≠", '<' => "≮", '>' => "≯", _ => char.IsLetterOrDigit(character) ? character + "̸" : throw new NotRepresentable() };
            }

            var name = ReadCommand();
            return name switch
            {
                "in" => "∉", "ni" => "∌", "subseteq" => "⊈", "subset" => "⊄", "supseteq" => "⊉", "supset" => "⊅", "sim" => "≁",
                "equiv" => "≢", "le" or "leq" => "≰", "ge" or "geq" => "≱", "mid" => "∤", "approx" => "≉", "parallel" => "∦", "exists" => "∄",
                _ => Symbols.TryGetValue(name, out var symbol) ? symbol + "̸" : throw new NotRepresentable(),
            };
        }

        // ------------------------------------------------------------------ constructs

        private OpenXmlElement Scripts(List<OpenXmlElement> content)
        {
            List<OpenXmlElement>? sub = null, sup = null;
            while (true)
            {
                SkipSpaces();
                if (_index >= source.Length) break;
                if (source[_index] == '^' && sup is null) { _index++; sup = Argument(); }
                else if (source[_index] == '_' && sub is null) { _index++; sub = Argument(); }
                else if (source[_index] == '\'' && sup is null) { _index++; sup = [Run("′")]; }
                else break;
            }

            var element = content.Count == 1 ? content[0] : null;
            if (sub is null && sup is null) return element ?? new M.Box(new M.Base(content));
            var @base = new M.Base(content.Count == 0 ? [Run(string.Empty)] : content);
            return (sub, sup) switch
            {
                (not null, not null) => new M.SubSuperscript(@base, new M.SubArgument(sub), new M.SuperArgument(sup)),
                (not null, null) => new M.Subscript(@base, new M.SubArgument(sub)),
                _ => new M.Superscript(@base, new M.SuperArgument(sup!)),
            };
        }

        // Σ, Π, ∫…: the limits, then everything up to the next relation (=, <, ≤ …) is the operand.
        private OpenXmlElement Nary(string character, string name)
        {
            var integral = name.Contains("int", StringComparison.Ordinal);
            List<OpenXmlElement>? sub = null, sup = null;
            while (true)
            {
                SkipSpaces();
                if (PeekCommand() is "limits" or "nolimits" or "displaystyle") { ReadCommand(); continue; }
                if (_index < source.Length && source[_index] == '_' && sub is null) { _index++; sub = Argument(); continue; }
                if (_index < source.Length && source[_index] == '^' && sup is null) { _index++; sup = Argument(); continue; }
                break;
            }

            var properties = new M.NaryProperties(
                new M.AccentChar { Val = character },
                new M.LimitLocation { Val = integral ? M.LimitLocationValues.SubscriptSuperscript : M.LimitLocationValues.UnderOver });
            if (sub is null) properties.Append(new M.HideSubArgument { Val = M.BooleanValues.On });
            if (sup is null) properties.Append(new M.HideSuperArgument { Val = M.BooleanValues.On });
            return new M.Nary(properties, new M.SubArgument(sub ?? []), new M.SuperArgument(sup ?? []), new M.Base(List(Stop.Relation)));
        }

        // lim_{x→0} f: the name with its limit underneath, applied to what follows (up to a relation).
        private OpenXmlElement LimitFunction(string name)
        {
            SkipSpaces();
            OpenXmlElement head = Run(name, plain: true);
            if (_index < source.Length && source[_index] == '_')
            {
                _index++;
                head = new M.LimitLower(new M.Base(Run(name, plain: true)), new M.Limit(Argument()));
            }

            var body = List(Stop.Relation);
            return body.Count == 0 ? head : new M.MathFunction(new M.FunctionName(head), new M.Base(body));
        }

        // sin x, \log_2 n, \sin^2\left(x\right): the name (with its own scripts) applied to the next atom.
        private OpenXmlElement Function(string name)
        {
            var head = Scripts([Run(name, plain: true)]);
            SkipSpaces();
            if (_index >= source.Length || source[_index] is '}' or ']' or '^' or '_' || IsRelationAhead() || PeekCommand() == "right") return head;
            var argument = Item().ToList();
            return new M.MathFunction(new M.FunctionName(head), new M.Base(argument));
        }

        private OpenXmlElement Root()
        {
            SkipSpaces();
            List<OpenXmlElement>? degree = null;
            if (_index < source.Length && source[_index] == '[')
            {
                _index++;
                degree = List(Stop.Bracket);
                Expect(']');
            }

            var radicand = Argument();
            return degree is null
                ? new M.Radical(new M.RadicalProperties(new M.HideDegree { Val = M.BooleanValues.On }), new M.Degree(), new M.Base(radicand))
                : new M.Radical(new M.Degree(degree), new M.Base(radicand));
        }

        private OpenXmlElement LeftRight()
        {
            var open = ReadDelimiter();
            var content = List(Stop.Right);
            if (ReadCommand() != "right") throw new NotRepresentable();
            var close = ReadDelimiter();
            return Delimiter(DelimiterText(open), DelimiterText(close), content);
        }

        private OpenXmlElement Accent(string mark) =>
            new M.Accent(new M.AccentProperties(new M.AccentChar { Val = mark }), new M.Base(Argument()));

        private static OpenXmlElement Delimiter(string open, string close, List<OpenXmlElement> content) =>
            new M.Delimiter(new M.DelimiterProperties(new M.BeginChar { Val = open }, new M.EndChar { Val = close }), new M.Base(content));

        // ------------------------------------------------------------------ arguments

        // {…} or a single character or command: what ^, _ and \frac take.
        private List<OpenXmlElement> Argument()
        {
            SkipSpaces();
            if (_index >= source.Length) throw new NotRepresentable();
            if (source[_index] == '{')
            {
                _index++;
                var group = List(Stop.Brace);
                Expect('}');
                return group;
            }

            if (source[_index] == '\\')
            {
                var name = ReadCommand();
                return CommandAtom(name);
            }

            if (source[_index] is '}' or '^' or '_' or '&') throw new NotRepresentable();
            var character = source[_index++];
            return [Run(character == '-' ? "−" : character.ToString())];
        }

        // The literal text of {…} (\mathrm, \text): no commands inside.
        private string RawArgument(bool keepSpaces = false)
        {
            SkipSpaces();
            if (_index >= source.Length || source[_index] != '{') throw new NotRepresentable();
            var depth = 0;
            var text = new StringBuilder();
            for (_index++; _index < source.Length; _index++)
            {
                var character = source[_index];
                if (character == '{') { depth++; continue; }
                if (character == '}' && depth-- == 0) { _index++; return keepSpaces ? text.ToString() : text.ToString().Replace(" ", string.Empty); }
                if (character == '}') continue;
                if (character == '\\')
                {
                    // \text{a\ b}, \text{\%}: an escaped character is itself; any other command is not literal text.
                    if (_index + 1 < source.Length && " %#&$_{}".Contains(source[_index + 1])) { text.Append(source[++_index]); continue; }
                    throw new NotRepresentable();
                }

                text.Append(character);
            }

            throw new NotRepresentable();
        }

        private string ReadDelimiter()
        {
            SkipSpaces();
            if (_index >= source.Length) throw new NotRepresentable();
            if (source[_index] == '\\')
            {
                var name = ReadCommand();
                return name is "{" or "}" or "|" or "langle" or "rangle" or "lfloor" or "rfloor" or "lceil" or "rceil" or "lvert" or "rvert" or "lVert" or "rVert" or "vert" or "Vert"
                    ? "\\" + name
                    : throw new NotRepresentable();
            }

            return source[_index] is '(' or ')' or '[' or ']' or '|' or '.' or '/' or '<' or '>'
                ? source[_index++].ToString()
                : throw new NotRepresentable();
        }

        private static string DelimiterText(string delimiter) => delimiter switch
        {
            "." => string.Empty,
            "\\{" => "{",
            "\\}" => "}",
            "\\|" or "\\Vert" or "\\lVert" or "\\rVert" => "‖",
            "\\vert" or "\\lvert" or "\\rvert" => "|",
            "\\langle" or "<" => "⟨",
            "\\rangle" or ">" => "⟩",
            "\\lfloor" => "⌊",
            "\\rfloor" => "⌋",
            "\\lceil" => "⌈",
            "\\rceil" => "⌉",
            _ => delimiter,
        };

        // ------------------------------------------------------------------ scanning

        private string ReadCommand()
        {
            if (_index >= source.Length || source[_index] != '\\') throw new NotRepresentable();
            _index++;
            if (_index >= source.Length) throw new NotRepresentable();
            if (!char.IsAsciiLetter(source[_index])) return source[_index++].ToString();
            var start = _index;
            while (_index < source.Length && char.IsAsciiLetter(source[_index])) _index++;
            return source[start.._index];
        }

        private string? PeekCommand()
        {
            var save = _index;
            SkipSpaces();
            if (_index >= source.Length || source[_index] != '\\') { _index = save; return null; }
            var name = ReadCommand();
            _index = save;
            return name;
        }

        private bool IsRelationAhead()
        {
            SkipSpaces();
            if (_index >= source.Length) return false;
            if (source[_index] is '=' or '<' or '>') return true;
            return PeekCommand() is { } name && Relations.Contains(name);
        }

        private void SkipSpaces()
        {
            while (_index < source.Length && char.IsWhiteSpace(source[_index])) _index++;
        }

        private void Expect(char character)
        {
            SkipSpaces();
            if (_index >= source.Length || source[_index] != character) throw new NotRepresentable();
            _index++;
        }
    }

    // ------------------------------------------------------------------ runs

    private static M.Run Run(string text, bool plain = false, bool bold = false)
    {
        var run = new M.Run();
        if (plain || bold) run.Append(new M.RunProperties(new M.Style { Val = bold ? M.StyleValues.Bold : M.StyleValues.Plain }));
        run.Append(new W.RunProperties(new W.RunFonts { Ascii = MathFont, HighAnsi = MathFont }));
        run.Append(new M.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    // \text{…}: ordinary text inside the equation (Hebrew stays in its reading order).
    private static M.Run TextRun(string text) =>
        new(new M.RunProperties(new M.NormalText()), new W.RunProperties(), new M.Text(text) { Space = SpaceProcessingModeValues.Preserve });

    private static readonly Dictionary<string, string> BigOperators = new()
    {
        ["sum"] = "∑", ["prod"] = "∏", ["coprod"] = "∐", ["int"] = "∫", ["iint"] = "∬", ["iiint"] = "∭", ["oint"] = "∮",
        ["bigcup"] = "⋃", ["bigcap"] = "⋂", ["bigoplus"] = "⨁", ["bigotimes"] = "⨂", ["bigvee"] = "⋁", ["bigwedge"] = "⋀",
    };

    private static readonly HashSet<string> Functions =
    [
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp", "deg", "arg", "dim", "ker", "hom",
    ];

    private static readonly HashSet<string> Relations =
        ["le", "leq", "ge", "geq", "ne", "neq", "approx", "equiv", "sim", "simeq", "cong", "propto", "ll", "gg", "leqslant", "geqslant"];

    private static readonly Dictionary<char, string> DoubleStruck = new()
    {
        ['R'] = "ℝ", ['N'] = "ℕ", ['Z'] = "ℤ", ['Q'] = "ℚ", ['C'] = "ℂ", ['P'] = "ℙ", ['E'] = "𝔼",
    };

    private static readonly Dictionary<string, string> Symbols = new()
    {
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ϵ", ["varepsilon"] = "ε", ["zeta"] = "ζ",
        ["eta"] = "η", ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ", ["lambda"] = "λ", ["mu"] = "μ",
        ["nu"] = "ν", ["xi"] = "ξ", ["omicron"] = "ο", ["pi"] = "π", ["varpi"] = "ϖ", ["rho"] = "ρ", ["varrho"] = "ϱ",
        ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "ϕ", ["varphi"] = "φ", ["chi"] = "χ",
        ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ", ["Pi"] = "Π", ["Sigma"] = "Σ",
        ["Upsilon"] = "Υ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",
        ["cdot"] = "·", ["times"] = "×", ["div"] = "÷", ["pm"] = "±", ["mp"] = "∓", ["ast"] = "∗", ["star"] = "⋆", ["circ"] = "∘", ["bullet"] = "•",
        ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠", ["approx"] = "≈", ["equiv"] = "≡",
        ["sim"] = "∼", ["simeq"] = "≃", ["cong"] = "≅", ["propto"] = "∝", ["ll"] = "≪", ["gg"] = "≫", ["leqslant"] = "⩽", ["geqslant"] = "⩾",
        ["in"] = "∈", ["notin"] = "∉", ["ni"] = "∋", ["subset"] = "⊂", ["subseteq"] = "⊆", ["supset"] = "⊃", ["supseteq"] = "⊇",
        ["cup"] = "∪", ["cap"] = "∩", ["setminus"] = "∖", ["emptyset"] = "∅", ["varnothing"] = "∅",
        ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["forall"] = "∀", ["exists"] = "∃", ["nexists"] = "∄", ["neg"] = "¬", ["lnot"] = "¬",
        ["land"] = "∧", ["wedge"] = "∧", ["lor"] = "∨", ["vee"] = "∨", ["oplus"] = "⊕", ["otimes"] = "⊗",
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["gets"] = "←", ["leftrightarrow"] = "↔", ["Rightarrow"] = "⇒",
        ["Leftarrow"] = "⇐", ["Leftrightarrow"] = "⇔", ["iff"] = "⇔", ["implies"] = "⇒", ["impliedby"] = "⇐", ["mapsto"] = "↦",
        ["uparrow"] = "↑", ["downarrow"] = "↓", ["longrightarrow"] = "⟶", ["longleftarrow"] = "⟵",
        ["mid"] = "∣", ["parallel"] = "∥", ["perp"] = "⊥", ["angle"] = "∠", ["triangle"] = "△", ["square"] = "□",
        ["cdots"] = "⋯", ["ldots"] = "…", ["dots"] = "…", ["vdots"] = "⋮", ["ddots"] = "⋱", ["prime"] = "′", ["degree"] = "°",
        ["langle"] = "⟨", ["rangle"] = "⟩", ["lfloor"] = "⌊", ["rfloor"] = "⌋", ["lceil"] = "⌈", ["rceil"] = "⌉",
        ["hbar"] = "ℏ", ["ell"] = "ℓ", ["Re"] = "ℜ", ["Im"] = "ℑ", ["aleph"] = "ℵ", ["backslash"] = "\\", ["vert"] = "|", ["Vert"] = "‖",
        ["lvert"] = "|", ["rvert"] = "|", ["colon"] = ":",
    };
}
