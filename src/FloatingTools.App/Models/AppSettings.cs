using System.Text.Json.Serialization;
using FloatingTools.App.Services;

namespace FloatingTools.App.Models;

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public WindowPlacement? WindowPlacement { get; set; }

    public ToolId LastUsedTool { get; set; } = ToolId.Translation;

    /// <summary>
    /// The user's tool order, as tool names (null: the default order). Names a build does not
    /// know are kept so a newer build's tools stay where the user put them.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ToolOrder { get; set; }

    /// <summary>
    /// Customized shortcuts: shortcut id → gesture text ("Alt+PageDown"), or "" when the user
    /// turned the shortcut off. Shortcuts at their default are not stored.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Shortcuts { get; set; }

    /// <summary>
    /// The owner hid the Settings sidebar in wide panels (null: never chosen, shown). Only the
    /// sidebar button changes it; resizing the panel never does.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SettingsSidebarHidden { get; set; }

    public PanelSizePreset ActiveToolPanelSize { get; set; } = PanelSizePreset.Standard;

    public double? StandardPanelZoomPercentage { get; set; }

    public double? LargePanelZoomPercentage { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? PanelZoomPercentage { get; set; }

    public string TranslationModel { get; set; } = OpenAiModelOptions.DefaultModel;

    public AiSettings Ai { get; set; } = new();

    public ApplicationLanguageMode ApplicationLanguage { get; set; } =
        ApplicationLanguageMode.System;

    public AppAppearanceMode Appearance { get; set; } = AppAppearanceMode.System;

    /// <summary>The colour style (Slate, Paper, Ink, Mono, Graphite Tint), independent of Light and Dark.</summary>
    public AppAppearanceStyle AppearanceStyle { get; set; } = AppAppearanceStyle.Slate;

    public CalendarSettings Calendar { get; set; } = new();

    /// <summary>N7: the Notes formatting defaults (font, size, alignment of unformatted text).</summary>
    public NotesSettings Notes { get; set; } = new();

    /// <summary>Kept in step with <see cref="Languages"/> so an older build keeps the he/en direction.</summary>
    public TranslationLanguageMode LanguageMode { get; set; } =
        TranslationLanguageMode.Automatic;

    /// <summary>The user's languages (null in files written before they existed: migrated from <see cref="LanguageMode"/>).</summary>
    public LanguageSettings? Languages { get; set; }

    public int HistoryLimit { get; set; } = HistoryLimitOptions.Default;

    /// <summary>Whether AI Menu may control FloatingTools (off until the user turns it on; see docs/controller.md).</summary>
    public ControllerSettings Controller { get; set; } = new();
}

/// <summary>Settings → AI Menu control.</summary>
public sealed class ControllerSettings
{
    /// <summary>Off by default: while off, no Controller endpoint exists.</summary>
    public bool Enabled { get; set; }

    /// <summary>The owner's policy per Controller permission category (null or missing: the default; see ControllerPermissions).</summary>
    public Dictionary<string, string>? Permissions { get; set; }

    /// <summary>The AI Menu program "Always allow" was granted to. Another program is asked again.</summary>
    public string? AlwaysAllowClientPath { get; set; }

    /// <summary>
    /// The AI Menu program the Controller tool talks to (the first one that answered, shown in
    /// Settings with Forget). A different program answering on AI Menu's pipe is refused before
    /// anything is sent to it.
    /// </summary>
    public string? PairedAiMenuPath { get; set; }
}
