using FloatingTools.App.Models;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.Services.Operations;

/// <summary>What the application is doing right now, as data (read-only; nothing here changes state).</summary>
public sealed record ApplicationStateSnapshot(
    ToolId ActiveTool,
    bool IsPanelVisible,
    bool IsCapturingText,
    bool IsTranslating,
    LanguagePreferences Languages,
    bool IsOcrEngineLoaded);

/// <summary>Reads the current <see cref="ApplicationStateSnapshot"/> from the live tools.</summary>
public interface IApplicationStateReader
{
    ApplicationStateSnapshot Read();
}

public sealed class ApplicationStateReader(
    Func<ToolId> activeTool,
    Func<bool> isPanelVisible,
    Func<bool> isCapturingText,
    Func<bool> isTranslating,
    LanguagePreferencesService languages,
    IOcrEngineLifetime? ocr = null) : IApplicationStateReader
{
    public ApplicationStateSnapshot Read() => new(
        activeTool(),
        isPanelVisible(),
        isCapturingText(),
        isTranslating(),
        languages.Current,
        ocr?.IsEngineLoaded ?? false);
}

/// <summary>
/// Every application operation in one object: what the GUI calls, and what a future
/// controller would call, with the same validation and results.
/// </summary>
public sealed record ApplicationOperations(
    TranslationOperations Translation,
    ScreenTextOperations ScreenText,
    IToolHandoff Tools,
    IApplicationStateReader State)
{
    /// <summary>Quick Chat (null where the composition has none, for example in tests).</summary>
    public QuickChatOperations? QuickChat { get; init; }

    /// <summary>AI routes, key presence and model choice (never a credential).</summary>
    public AiOperations? Ai { get; init; }

    /// <summary>Shows a tool's panel.</summary>
    public Func<ToolId, OperationResult<bool>>? OpenTool { get; init; }

    /// <summary>Moving between tools and their order.</summary>
    public NavigationOperations? Navigation { get; init; }

    /// <summary>Approved item deletion and the item history (undo, redo).</summary>
    public ItemOperations? Items { get; init; }
}
