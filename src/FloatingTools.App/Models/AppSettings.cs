using System.Text.Json.Serialization;
using FloatingTools.App.Services;

namespace FloatingTools.App.Models;

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public WindowPlacement? WindowPlacement { get; set; }

    public ToolId LastUsedTool { get; set; } = ToolId.Translation;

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

    public CalendarSettings Calendar { get; set; } = new();

    /// <summary>N7: the Notes formatting defaults (font, size, alignment of unformatted text).</summary>
    public NotesSettings Notes { get; set; } = new();

    /// <summary>Kept in step with <see cref="Languages"/> so an older build keeps the he/en direction.</summary>
    public TranslationLanguageMode LanguageMode { get; set; } =
        TranslationLanguageMode.Automatic;

    /// <summary>The user's languages (null in files written before they existed: migrated from <see cref="LanguageMode"/>).</summary>
    public LanguageSettings? Languages { get; set; }

    public int HistoryLimit { get; set; } = HistoryLimitOptions.Default;
}
