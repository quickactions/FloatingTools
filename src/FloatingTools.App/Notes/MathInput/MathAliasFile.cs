using System.IO;
using System.Text;
using System.Text.Json;

namespace FloatingTools.App.Notes.MathInput;

/// <summary>What reading the alias file gave: the vocabulary to use, and every entry that was skipped and why.</summary>
public sealed record MathAliasLoad(MathVocabulary Vocabulary, IReadOnlyList<string> Problems);

/// <summary>
/// The user's own names for math words: <c>math-aliases.json</c> beside notes.json, edited in
/// any text editor. <c>{"aliases": {"binomial": ["בחר"], "sum": ["סיכום"]}}</c>: each key is a
/// concept id (the file, created on first use, lists every one with its built-in names), each
/// value the extra names. An alias only adds a name, so it can never change what a formula
/// means. Read tolerantly: a damaged file, an unknown id or a taken name is skipped, never
/// fatal. A saved change applies to the next formula typed (checked at most once a second).
/// </summary>
public static class MathAliasFile
{
    public const string FileName = "math-aliases.json";

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static readonly Lock Gate = new();
    private static string? _path;
    private static DateTime _lastWrite;
    private static long _nextCheck;
    private static ShorthandMathInterpreter _interpreter = ShorthandMathInterpreter.Default;

    /// <summary>Where the file lives (null: built-in names only, as in tests).</summary>
    public static void Configure(string? path)
    {
        lock (Gate)
        {
            _path = path;
            _lastWrite = default;
            _nextCheck = 0;
            _interpreter = ShorthandMathInterpreter.Default;
        }
    }

    /// <summary>The interpreter typing uses: the built-in vocabulary plus the file's aliases.</summary>
    public static ShorthandMathInterpreter Interpreter
    {
        get
        {
            lock (Gate)
            {
                if (_path is null) return ShorthandMathInterpreter.Default;
                if (Environment.TickCount64 >= _nextCheck)
                {
                    _nextCheck = Environment.TickCount64 + (long)CheckInterval.TotalMilliseconds;
                    Refresh(_path);
                }

                return _interpreter;
            }
        }
    }

    private static void Refresh(string path)
    {
        try
        {
            if (!File.Exists(path)) WriteTemplate(path);
            var write = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
            if (write == _lastWrite) return;
            _lastWrite = write;
            var load = write == default ? null : Load(File.ReadAllText(path), MathVocabulary.Default);
            _interpreter = load is null ? ShorthandMathInterpreter.Default : new ShorthandMathInterpreter(load.Vocabulary);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Unreadable right now (being saved, locked): keep the last good vocabulary.
        }
    }

    private static void WriteTemplate(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(Template(MathVocabulary.Default));
    }

    /// <summary>Applies the aliases in <paramref name="json"/> to <paramref name="vocabulary"/>, skipping bad entries.</summary>
    public static MathAliasLoad Load(string json, MathVocabulary vocabulary)
    {
        ArgumentNullException.ThrowIfNull(json);
        var problems = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException exception)
        {
            return new MathAliasLoad(vocabulary, [$"The file is not valid JSON ({exception.Message}); only the built-in names are used."]);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("aliases", out var aliases) || aliases.ValueKind != JsonValueKind.Object)
                return new MathAliasLoad(vocabulary, ["The file has no \"aliases\" object."]);

            foreach (var concept in aliases.EnumerateObject())
            {
                if (concept.Value.ValueKind != JsonValueKind.Array)
                {
                    problems.Add($"\"{concept.Name}\": the names must be a list, like [\"name\"].");
                    continue;
                }

                foreach (var name in concept.Value.EnumerateArray())
                {
                    if (name.ValueKind != JsonValueKind.String || name.GetString()!.Trim() is not { Length: > 0 } alias) continue;
                    try
                    {
                        vocabulary = vocabulary.WithAliases([(concept.Name, alias)]);
                    }
                    catch (ArgumentException exception)
                    {
                        problems.Add($"\"{concept.Name}\": {exception.Message.Split(" (Parameter", 2)[0]}");
                    }
                }
            }
        }

        return new MathAliasLoad(vocabulary, problems);
    }

    /// <summary>The file written on first use: how to add a name, and every concept with its built-in names.</summary>
    public static string Template(MathVocabulary vocabulary)
    {
        var builder = new StringBuilder();
        builder.AppendLine("// FloatingTools Notes — שמות משלך למילים מתמטיות / your own names for math words.");
        builder.AppendLine("//");
        builder.AppendLine("// איך מוסיפים שם: כותבים אותו בתוך הסוגריים המרובעים של המילה שהוא מחליף, ושומרים.");
        builder.AppendLine("// הוא עובד מהנוסחה הבאה שמקלידים, בלי להפעיל מחדש. למשל:");
        builder.AppendLine("//     \"binomial\": [\"בחר\"],          ← 4בחר2 יהיה 4 מעל 2");
        builder.AppendLine("//     \"sum\": [\"סיכום\", \"total\"],     ← שני שמות נוספים לסכום");
        builder.AppendLine("// שם הוא מילה אחת, שתי אותיות לפחות, רק עברית או רק אנגלית, ושעוד לא משמש למילה אחרת.");
        builder.AppendLine("// שם שלא מתאים פשוט לא נלקח; שאר הקובץ ממשיך לעבוד.");
        builder.AppendLine("//");
        builder.AppendLine("// To add a name: put it in the list of the word it means and save. It works from the next formula you type.");
        builder.AppendLine("// A name is one word of two or more letters, Hebrew only or English only, not already used.");
        builder.AppendLine("{");
        builder.AppendLine("  \"formatVersion\": 1,");
        builder.AppendLine("  \"aliases\": {");
        var concepts = vocabulary.Concepts;
        var width = concepts.Max(concept => concept.Id.Length) + 6;
        for (var index = 0; index < concepts.Count; index++)
        {
            var concept = concepts[index];
            var entry = $"\"{concept.Id}\": []" + (index < concepts.Count - 1 ? "," : "");
            var names = string.Join(", ", concept.Hebrew.Concat(concept.English));
            builder.Append("    ").Append(entry.PadRight(width)).Append(" // ").AppendLine(names.Length > 0 ? names : "(" + concept.Latex + ")");
        }

        builder.AppendLine("  }");
        builder.AppendLine("}");
        return builder.ToString();
    }
}
