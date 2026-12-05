using System.Globalization;
using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Controller;

/// <summary>
/// What the Controller can do inside FloatingTools' tools, beyond windows and navigation. Every
/// member is the tool's own operation (the same command, handoff or history the owner's clicks
/// use); nothing here is a second implementation. Called on the UI thread.
/// </summary>
public interface IControllerWorkspace
{
    Task<OperationResult<bool>> OpenPageAsync(ControllerPage page);

    ControllerLanguagesData Languages();
    IReadOnlyList<ControllerShortcutData> Shortcuts();
    ControllerAiData AiModels();

    /// <summary>The keys a shortcut shows now; null when there is no such shortcut.</summary>
    string? ShortcutKeys(string id);

    /// <summary>Sets a shortcut's keys ("" turns it off, null restores its default keys).</summary>
    OperationResult<bool> SetShortcut(string id, string? keys);

    /// <summary>The note a target names: the note opened last, or exactly one note whose title matches.</summary>
    OperationResult<NoteHandoffTarget> FindNote(ControllerNoteTarget target, string? title);

    Task<OperationResult<bool>> OpenNoteAsync(Guid id);
    Task<OperationResult<Guid>> CreateNoteAsync(string? text, CancellationToken cancellationToken);
    Task<OperationResult<Guid>> AppendToNoteAsync(Guid id, string text, CancellationToken cancellationToken);
    ControllerNoteData ReadNote(Guid id, int maximumCharacters);

    Task<OperationResult<bool>> ShowCalendarDateAsync(DateOnly date);

    /// <summary>The page the panel shows now (null: the panel is closed or shows the tool menu).</summary>
    ControllerPage? CurrentPage();
    Task<OperationResult<Guid>> AddCalendarEventAsync(DateOnly date, string text, CancellationToken cancellationToken);
    ControllerCalendarData ReadCalendar(DateOnly from, DateOnly to, int maximumEvents);

    Task<OperationResult<Guid>> NewChatAsync(CancellationToken cancellationToken);
    Task<OperationResult<bool>> DraftChatAsync(string text, CancellationToken cancellationToken);

    Task<OperationResult<bool>> PrepareTranslationAsync(string text, CancellationToken cancellationToken);

    /// <summary>
    /// Translates with the Translation tool (its own route, or into <paramref name="language"/> when
    /// given); the result joins its feed. Returns the translation.
    /// </summary>
    Task<OperationResult<string>> TranslateAsync(string text, string? language, CancellationToken cancellationToken);

    /// <summary>Starts the capture the owner draws (nothing is captured until they select an area).</summary>
    OperationResult<bool> StartTextCapture();

    /// <summary>The Controller conversation's messages for a scope, as FloatingTools shows them; null when there are none.</summary>
    ControllerTranscript? Transcript(ControllerConversationScope scope);

    /// <summary>Puts the transcript's plain text on the clipboard.</summary>
    OperationResult<bool> CopyTranscript(ControllerTranscript transcript);

    /// <summary>The transcript as a new note (<paramref name="noteId"/> null) or at the end of that note; one Undo in Notes takes it back.</summary>
    Task<OperationResult<Guid>> TranscriptToNoteAsync(ControllerTranscript transcript, Guid? noteId, CancellationToken cancellationToken);
}

/// <summary>Finds notes by title in FloatingTools itself (titles never leave it).</summary>
public static class ControllerNoteMatch
{
    /// <summary>An exact title (ignoring case) wins; otherwise exactly one title containing the words.</summary>
    public static OperationResult<NoteHandoffTarget> Find(IEnumerable<(Guid Id, string Title)> notes, string title)
    {
        var wanted = Normalize(title);
        if (wanted.Length == 0) return OperationResult<NoteHandoffTarget>.Failure(OperationStatus.InvalidInput, "Give a title.", "invalid_title");
        var all = notes.Where(note => !string.IsNullOrWhiteSpace(note.Title)).ToArray();
        var exact = all.Where(note => Normalize(note.Title) == wanted).ToArray();
        var matches = exact.Length > 0 ? exact
            : all.Where(note => wanted.Split(' ').All(word => Normalize(note.Title).Contains(word, StringComparison.Ordinal))).ToArray();
        return matches.Length switch
        {
            0 => OperationResult<NoteHandoffTarget>.Failure(OperationStatus.NothingFound, "No note has that title.", "note_not_found"),
            1 => OperationResult<NoteHandoffTarget>.Success(new NoteHandoffTarget(matches[0].Id, matches[0].Title)),
            _ => OperationResult<NoteHandoffTarget>.Failure(OperationStatus.InvalidInput, "Several notes match that title.", "ambiguous_note"),
        };
    }

    private static string Normalize(string text) =>
        string.Join(' ', text.Normalize(NormalizationForm.FormKC).ToLower(CultureInfo.InvariantCulture)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>The application's workspace, built from the tools' own view models and services.</summary>
public sealed class ApplicationControllerWorkspace(
    FloatingToolbarViewModel toolbar,
    NavigationOperations navigation,
    WindowOperations window,
    NotesToolViewModel notes,
    CalendarToolViewModel calendar,
    QuickChatViewModel quickChat,
    QuickChatOperations quickChatOperations,
    TranslationToolViewModel translation,
    IToolHandoff handoff,
    ShortcutRegistry shortcuts,
    AiOperations ai,
    LanguagePreferencesService languages,
    Func<ControllerLanguage> applicationLanguage,
    Action<ControllerPage> showSettingsSection,
    Action showShortcutGuide,
    Func<bool> isShortcutGuideOpen,
    Func<ControllerConversationScope, ControllerTranscript?> transcript,
    IClipboardService clipboard) : IControllerWorkspace
{
    public async Task<OperationResult<bool>> OpenPageAsync(ControllerPage page)
    {
        switch (page)
        {
            case ControllerPage.Settings or ControllerPage.SettingsGeneral or ControllerPage.SettingsAi or ControllerPage.SettingsToolOrder
                or ControllerPage.SettingsShortcuts or ControllerPage.SettingsController:
            {
                if (window.Blocker() is { } code)
                    return OperationResult<bool>.Failure(OperationStatus.Unavailable, WindowOperations.BlockerMessage(code), code);
                toolbar.OpenApplicationSettingsCommand.Execute(null);
                if (!await window.WaitUntilAsync(() => toolbar.PanelState == PanelState.ApplicationSettings && window.IsPanelShown))
                    return OperationResult<bool>.Failure(OperationStatus.Failed, "FloatingTools did not show Settings in time.", WindowBlockers.NotShown);
                showSettingsSection(page);
                return OperationResult<bool>.Success(true);
            }
            case ControllerPage.ShortcutGuide:
            {
                if (window.Blocker() is { } code)
                    return OperationResult<bool>.Failure(OperationStatus.Unavailable, WindowOperations.BlockerMessage(code), code);
                showShortcutGuide();
                return await window.WaitUntilAsync(() => window.IsPanelShown)
                    ? OperationResult<bool>.Success(true)
                    : OperationResult<bool>.Failure(OperationStatus.Failed, "FloatingTools did not show the guide in time.", WindowBlockers.NotShown);
            }
        }

        var tool = page switch
        {
            ControllerPage.Notes or ControllerPage.NotesSettings or ControllerPage.FormulaGuide => ToolId.Notes,
            ControllerPage.QuickChat or ControllerPage.QuickChatSettings => ToolId.QuickChat,
            ControllerPage.Calendar or ControllerPage.CalendarEvents or ControllerPage.CalendarSettings => ToolId.Calendar,
            _ => ToolId.Translation,
        };
        var opened = await navigation.ActivateAsync(tool);
        if (!opened.Succeeded) return OperationResult<bool>.Failure(opened.Status, opened.Message ?? "The tool could not be opened.", opened.FailureCode);
        switch (page)
        {
            case ControllerPage.Notes: notes.BackToNoteCommand.Execute(null); break;
            case ControllerPage.NotesSettings: notes.OpenSettingsCommand.Execute(null); break;
            case ControllerPage.FormulaGuide: notes.ShowFormulaGuide(); break;
            case ControllerPage.TranslationFeed: translation.OpenFeedCommand.Execute(null); break;
            case ControllerPage.TranslationSavedWords: translation.OpenSavedWordsCommand.Execute(null); break;
            case ControllerPage.TranslationFrequentWords: translation.OpenFrequentWordsCommand.Execute(null); break;
            case ControllerPage.TranslationSettings: translation.OpenSettingsCommand.Execute(null); break;
            case ControllerPage.QuickChat: quickChat.BackToChatCommand.Execute(null); break;
            case ControllerPage.QuickChatSettings: quickChat.OpenSettingsCommand.Execute(null); break;
            case ControllerPage.Calendar: calendar.BackToCalendarCommand.Execute(null); break;
            case ControllerPage.CalendarEvents: calendar.OpenEventsCommand.Execute(null); break;
            case ControllerPage.CalendarSettings: calendar.OpenSettingsCommand.Execute(null); break;
        }

        return OperationResult<bool>.Success(true);
    }

    public ControllerLanguagesData Languages()
    {
        var current = languages.Current;
        return new(applicationLanguage(), current.Primary, current.Secondary, current.TranslationTarget,
            current.TranslateCapturedText, current.TranslateWordsOnHover);
    }

    public IReadOnlyList<ControllerShortcutData> Shortcuts() =>
        shortcuts.Definitions.Select(definition => new ControllerShortcutData(
            definition.Id,
            Wire(definition.Group.ToString()),
            Wire(definition.Scope.ToString()),
            definition.NameEn,
            shortcuts.DisplayText(definition.Id),
            shortcuts.IsCustomized(definition.Id),
            shortcuts.IsDisabled(definition.Id),
            definition.IsCustomizable)).ToArray();

    public ControllerAiData AiModels() => new(
        ai.Routes().Select(route => new ControllerAiRouteData(Wire(route.Purpose.ToString()), Wire(route.Provider.ToString()), route.Model, route.IsReady)).ToArray(),
        ai.Providers().Select(provider => new ControllerAiProviderData(Wire(provider.Provider.ToString()), provider.DisplayName, provider.HasKey)).ToArray());

    public string? ShortcutKeys(string id) => ShortcutCatalog.Find(id) is null ? null : shortcuts.DisplayText(id);

    public OperationResult<bool> SetShortcut(string id, string? keys)
    {
        if (ShortcutCatalog.Find(id) is null)
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such shortcut.", "unknown_shortcut");
        ShortcutChangeResult result;
        if (keys is null) result = shortcuts.Reset(id);
        else if (keys.Length == 0) result = shortcuts.TrySet(id, null);
        else if (!ShortcutGesture.TryParse(keys, out var gesture))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "Those keys are not a shortcut.", "invalid_keys");
        else result = shortcuts.TrySet(id, gesture);
        return result.Status switch
        {
            ShortcutChangeStatus.Changed or ShortcutChangeStatus.Unchanged => OperationResult<bool>.Success(true),
            ShortcutChangeStatus.Conflict => OperationResult<bool>.Failure(OperationStatus.InvalidInput, result.Message, "shortcut_conflict"),
            ShortcutChangeStatus.NotCustomizable => OperationResult<bool>.Failure(OperationStatus.InvalidInput, result.Message, "not_customizable"),
            _ => OperationResult<bool>.Failure(OperationStatus.InvalidInput, result.Message, "invalid_keys"),
        };
    }

    public OperationResult<NoteHandoffTarget> FindNote(ControllerNoteTarget target, string? title)
    {
        if (target == ControllerNoteTarget.LastOpened)
            return notes.LastOpenedNoteTarget is { } last
                ? OperationResult<NoteHandoffTarget>.Success(last)
                : OperationResult<NoteHandoffTarget>.Failure(OperationStatus.NothingFound, "No note was opened yet.", "no_last_note");
        return ControllerNoteMatch.Find(notes.Notes.Where(note => !note.IsTemporary).Select(note => (note.Id, note.Title)), title ?? string.Empty);
    }

    public async Task<OperationResult<bool>> OpenNoteAsync(Guid id)
    {
        if (notes.Notes.FirstOrDefault(note => note.Id == id) is not { } note)
            return OperationResult<bool>.Failure(OperationStatus.NothingFound, "That note is no longer available.", "note_not_found");
        var opened = await navigation.ActivateAsync(ToolId.Notes);
        if (!opened.Succeeded) return OperationResult<bool>.Failure(opened.Status, opened.Message ?? "Notes could not be opened.", opened.FailureCode);
        notes.BackToNoteCommand.Execute(null);
        await notes.SelectNoteCommand.ExecuteAsync(note);
        return ReferenceEquals(notes.ActiveNote, note)
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Failed, "The note could not be opened.", "not_opened");
    }

    public async Task<OperationResult<Guid>> CreateNoteAsync(string? text, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(text)) return await handoff.AddToNotesAsync(text, cancellationToken);
        var opened = await navigation.ActivateAsync(ToolId.Notes);
        if (!opened.Succeeded) return OperationResult<Guid>.Failure(opened.Status, opened.Message ?? "Notes could not be opened.", opened.FailureCode);
        notes.BackToNoteCommand.Execute(null);
        var before = notes.ActiveNote;
        await notes.NewNoteCommand.ExecuteAsync(null);
        return notes.ActiveNote is { } created && !ReferenceEquals(created, before)
            ? OperationResult<Guid>.Success(created.Id)
            : OperationResult<Guid>.Failure(OperationStatus.Failed, "A new note could not be started.", "not_created");
    }

    public Task<OperationResult<Guid>> AppendToNoteAsync(Guid id, string text, CancellationToken cancellationToken) =>
        handoff.AddToNotesAsync(text, NotesContentKind.PlainText, id, cancellationToken);

    public ControllerNoteData ReadNote(Guid id, int maximumCharacters)
    {
        var note = notes.Notes.First(candidate => candidate.Id == id);
        var text = new StringBuilder();
        foreach (var block in note.Blocks)
        {
            if (text.Length > 0) text.Append('\n');
            text.Append(block switch
            {
                TableNoteBlock table => NoteTables.TabSeparatedText(table),
                TextNoteBlock prose => NoteTables.CellPlainText(prose),
                _ => "[attachment]",
            });
            if (text.Length > maximumCharacters) break;
        }

        var truncated = text.Length > maximumCharacters;
        return new(note.Title, truncated ? text.ToString(0, maximumCharacters) : text.ToString(), truncated);
    }

    public async Task<OperationResult<bool>> ShowCalendarDateAsync(DateOnly date)
    {
        if (!CalendarSupportedDateRange.Contains(date))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "That date is outside the calendar.", "date_out_of_range");
        var opened = await navigation.ActivateAsync(ToolId.Calendar);
        if (!opened.Succeeded) return OperationResult<bool>.Failure(opened.Status, opened.Message ?? "Calendar could not be opened.", opened.FailureCode);
        return calendar.ShowDate(date);
    }

    public ControllerPage? CurrentPage()
    {
        if (isShortcutGuideOpen() && window.IsPanelShown) return ControllerPage.ShortcutGuide;
        if (!window.IsPanelShown) return null;
        return toolbar.PanelState switch
        {
            PanelState.ApplicationSettings => ControllerPage.Settings,
            PanelState.ActiveTool => toolbar.ActiveTool switch
            {
                ToolId.Notes => notes.IsSettingsPage ? ControllerPage.NotesSettings : ControllerPage.Notes,
                ToolId.QuickChat => quickChat.CurrentPage == QuickChatPage.Settings ? ControllerPage.QuickChatSettings : ControllerPage.QuickChat,
                ToolId.Calendar => calendar.CurrentPage switch
                {
                    CalendarPage.Events => ControllerPage.CalendarEvents,
                    CalendarPage.Settings => ControllerPage.CalendarSettings,
                    _ => ControllerPage.Calendar,
                },
                ToolId.Translation => translation.CurrentPage switch
                {
                    TranslationAssistantPage.SavedWords => ControllerPage.TranslationSavedWords,
                    TranslationAssistantPage.FrequentWords => ControllerPage.TranslationFrequentWords,
                    TranslationAssistantPage.Settings => ControllerPage.TranslationSettings,
                    _ => ControllerPage.TranslationFeed,
                },
                _ => null,
            },
            _ => null,
        };
    }

    public async Task<OperationResult<Guid>> AddCalendarEventAsync(DateOnly date, string text, CancellationToken cancellationToken)
    {
        // Added (and saved) by the Calendar's own command, with its Undo; then Calendar is shown at
        // that day, as after adding by hand. Not showing it does not undo the event.
        var added = await calendar.AddEventAsync(date, text, cancellationToken);
        if (added.Succeeded) await navigation.ActivateAsync(ToolId.Calendar);
        return added;
    }

    public ControllerCalendarData ReadCalendar(DateOnly from, DateOnly to, int maximumEvents)
    {
        var events = calendar.EventEntries.Where(entry => entry.Date >= from && entry.Date <= to).OrderBy(entry => entry.Date).ToArray();
        return new(events.Take(maximumEvents).Select(entry => new ControllerEventData(entry.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), entry.Text)).ToArray(),
            events.Length > maximumEvents);
    }

    public async Task<OperationResult<Guid>> NewChatAsync(CancellationToken cancellationToken)
    {
        var created = await quickChatOperations.CreateConversationAsync(cancellationToken);
        if (created.Succeeded) quickChatOperations.Open();
        return created;
    }

    public Task<OperationResult<bool>> DraftChatAsync(string text, CancellationToken cancellationToken) =>
        quickChatOperations.PrepareDraftAsync(text, cancellationToken);

    public Task<OperationResult<bool>> PrepareTranslationAsync(string text, CancellationToken cancellationToken) =>
        handoff.OpenInTranslationAsync(text, cancellationToken);

    public async Task<OperationResult<string>> TranslateAsync(string text, string? language, CancellationToken cancellationToken)
    {
        if (translation.IsTranslating)
            return OperationResult<string>.Failure(OperationStatus.Unavailable, "Translation is busy.", "translation_busy");
        string? target = null;
        if (language is not null && (target = SupportedLanguages.Normalize(language)) is null)
            return OperationResult<string>.Failure(OperationStatus.InvalidInput, "That language is not supported.", "unsupported_language");
        var received = await handoff.OpenInTranslationAsync(text, cancellationToken);
        if (!received.Succeeded) return OperationResult<string>.Failure(received.Status, received.Message ?? "Translation is not available.", received.FailureCode);
        var latest = translation.Items.Count > 0 ? translation.Items[^1] : null;
        // One provider request, sent by the Translation tool itself (its route, or the language asked for).
        if (await translation.TranslateComposerAsync(target) is { } refusal)
            return OperationResult<string>.Failure(OperationStatus.InvalidInput, refusal, "not_translatable");
        var added = translation.Items.Count > 0 ? translation.Items[^1] : null;
        if (added is null || ReferenceEquals(added, latest) || !added.HasTranslation
            || !string.Equals(added.SourceText.Trim(), text.Trim(), StringComparison.Ordinal))
            return OperationResult<string>.Failure(OperationStatus.Failed, translation.ErrorMessage ?? "The text was not translated.", "not_translated");
        return OperationResult<string>.Success(added.MainTranslation);
    }

    public OperationResult<bool> StartTextCapture()
    {
        if (translation.IsCapturingText || window.Blocker(allowHidden: true) is WindowBlockers.CaptureActive)
            return OperationResult<bool>.Failure(OperationStatus.Unavailable, "A capture is already running.", WindowBlockers.CaptureActive);
        // The owner draws the area; this request does not wait for it.
        _ = translation.CaptureTextCommand.ExecuteAsync(null);
        return OperationResult<bool>.Success(true);
    }

    public ControllerTranscript? Transcript(ControllerConversationScope scope) => transcript(scope);

    public OperationResult<bool> CopyTranscript(ControllerTranscript transcript)
    {
        clipboard.SetText(transcript.PlainText);
        return OperationResult<bool>.Success(true);
    }

    public Task<OperationResult<Guid>> TranscriptToNoteAsync(ControllerTranscript transcript, Guid? noteId, CancellationToken cancellationToken) =>
        noteId is { } id
            ? handoff.AddToNotesAsync(transcript.Markdown, NotesContentKind.Markdown, id, cancellationToken)
            : handoff.AddMarkdownToNotesAsync(transcript.Markdown, cancellationToken);

    private static string Wire(string name) => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
}
