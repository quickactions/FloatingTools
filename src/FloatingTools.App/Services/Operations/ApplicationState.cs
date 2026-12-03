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
/// Every application operation in one object: what the GUI calls, and what the
/// Controller (docs/controller.md) calls, with the same validation and results.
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

    /// <summary>Opening tools (verified: a tool counts as open once its panel shows), moving between them, their order.</summary>
    public NavigationOperations? Navigation { get; init; }

    /// <summary>Showing, hiding, docking and sizing the windows.</summary>
    public WindowOperations? Window { get; init; }

    /// <summary>The appearance (System, Dark, Light).</summary>
    public AppearanceOperations? Appearance { get; init; }

    /// <summary>Approved item deletion and the item history (undo, redo).</summary>
    public ItemOperations? Items { get; init; }
}
