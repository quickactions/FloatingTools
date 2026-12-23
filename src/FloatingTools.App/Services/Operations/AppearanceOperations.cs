using FloatingTools.App.Models;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Operations;

/// <summary>
/// The appearance (System, Dark, Light) and, apart from it, the colour style, as operations: the same
/// settings Settings changes. Each is saved first and applied after (a setting that cannot be saved
/// changes nothing), and the result is checked against what the theme really shows.
/// </summary>
public sealed class AppearanceOperations
{
    private readonly SettingsViewModel _settings;
    private readonly Func<AppAppearanceMode> _appliedMode;
    private readonly Func<AppTheme?> _appliedTheme;
    private readonly Func<AppAppearanceStyle> _appliedStyle;

    public AppearanceOperations(SettingsViewModel settings, Func<AppAppearanceMode> appliedMode, Func<AppTheme?> appliedTheme,
        Func<AppAppearanceStyle> appliedStyle)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _appliedMode = appliedMode ?? throw new ArgumentNullException(nameof(appliedMode));
        _appliedTheme = appliedTheme ?? throw new ArgumentNullException(nameof(appliedTheme));
        _appliedStyle = appliedStyle ?? throw new ArgumentNullException(nameof(appliedStyle));
    }

    /// <summary>The chosen appearance.</summary>
    public AppAppearanceMode Mode => _settings.SelectedAppearance;

    /// <summary>The chosen colour style.</summary>
    public AppAppearanceStyle Style => _settings.SelectedAppearanceStyle;

    /// <summary>The theme the windows show now (System follows Windows).</summary>
    public AppTheme? AppliedTheme => _appliedTheme();

    /// <summary>Chooses an appearance. The value of a success says whether anything changed.</summary>
    public OperationResult<bool> Set(AppAppearanceMode mode)
    {
        if (!Enum.IsDefined(mode))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such appearance.");
        if (_settings.SelectedAppearance == mode) return OperationResult<bool>.Success(false);
        _settings.SelectedAppearance = mode;
        if (_settings.SelectedAppearance != mode)
            return OperationResult<bool>.Failure(OperationStatus.Failed, "The setting could not be saved; nothing changed.", "not-saved");
        return _appliedMode() == mode
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Failed, "The setting was saved but the theme did not change.", "not-applied");
    }

    /// <summary>Chooses a colour style; the appearance stays as it is. The value of a success says whether anything changed.</summary>
    public OperationResult<bool> SetStyle(AppAppearanceStyle style)
    {
        if (!Enum.IsDefined(style))
            return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no such style.");
        if (_settings.SelectedAppearanceStyle == style) return OperationResult<bool>.Success(false);
        _settings.SelectedAppearanceStyle = style;
        if (_settings.SelectedAppearanceStyle != style)
            return OperationResult<bool>.Failure(OperationStatus.Failed, "The setting could not be saved; nothing changed.", "not-saved");
        return _appliedStyle() == style
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure(OperationStatus.Failed, "The setting was saved but the colours did not change.", "not-applied");
    }
}
