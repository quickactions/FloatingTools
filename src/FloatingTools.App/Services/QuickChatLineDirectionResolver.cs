using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.Services;

/// <summary>Sent Quick Chat lines use the shared mixed-text rule, which the composer previews.</summary>
public static class QuickChatLineDirectionResolver
{
    public static TextDirectionResolution Resolve(string? line) =>
        MixedTextDirectionResolver.ResolveLine(line);
}
