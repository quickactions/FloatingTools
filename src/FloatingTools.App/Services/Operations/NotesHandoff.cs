namespace FloatingTools.App.Services.Operations;

/// <summary>What text handed to Notes is: plain text kept literally, or a Markdown answer.</summary>
public enum NotesContentKind
{
    /// <summary>Recognized or translated text: kept as written, a "$" is never a formula.</summary>
    PlainText,

    /// <summary>A Quick Chat answer: headings, lists, emphasis and $formulas$ become Notes content.</summary>
    Markdown
}

/// <summary>The saved note "Add to Notes" can extend, by its identity and its current title.</summary>
public sealed record NoteHandoffTarget(Guid Id, string Title);

/// <summary>
/// Something that can be added to Notes from a menu: the note it would extend, and the add
/// itself (to that note, or a new one when the id is null). Nothing is added until chosen.
/// </summary>
public interface INotesDestinationSource
{
    /// <summary>The note opened last (null: none can be extended now).</summary>
    NoteHandoffTarget? LastOpenedNote { get; }

    Task AddToNotesAsync(Guid? appendTo);
}

/// <summary>Destinations for any text: a view asks for the source of the text it holds (an answer, a selection).</summary>
public interface INotesDestinationProvider
{
    INotesDestinationSource For(string text);
}

/// <summary>
/// The shared "Add to Notes" path every tool uses: the text (read when chosen), what kind it
/// is, the handoff that adds it, and where the outcome is reported.
/// </summary>
public sealed class NotesDestinationSource(
    IToolHandoff handoff,
    Func<string> text,
    NotesContentKind kind,
    Action<OperationResult<Guid>> report) : INotesDestinationSource
{
    public NoteHandoffTarget? LastOpenedNote => handoff.LastOpenedNote;

    public async Task AddToNotesAsync(Guid? appendTo)
    {
        var content = text();
        if (string.IsNullOrWhiteSpace(content)) return;
        report(await handoff.AddToNotesAsync(content, kind, appendTo));
    }
}
