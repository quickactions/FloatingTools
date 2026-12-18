using FloatingTools.App.Notes.Ai;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Notes AI's way to Settings: the same links (<see cref="SettingsLinks.For(Exception?)"/>) and the
/// same route (<c>WindowCoordinator.OpenSettings</c>) as Translation, Quick Chat and the Controller.
/// Opening only shows the place; it never presses or changes anything there.
/// </summary>
public sealed class NoteAiSettingsRoute(Action<SettingsLocation> open) : INoteAiSettingsRoute
{
    private readonly Action<SettingsLocation> _open = open ?? throw new ArgumentNullException(nameof(open));

    public string? Describe(Exception cause, bool hebrew) =>
        SettingsLinks.For(cause)?.LabelIn(hebrew ? SettingsStrings.Hebrew : SettingsStrings.English);

    public bool Open(Exception cause)
    {
        if (SettingsLinks.For(cause) is not { } link) return false;
        _open(link.Location);
        return true;
    }
}
