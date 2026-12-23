using System.Text.Json;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The exact JSON of each read FloatingTools answers (protocol v4 data). Adaptive AI Menu passes a
/// read to its model only as its own typed copy of these shapes (FloatingToolsExecutor.Project), and
/// its tests hold the same strings (FloatingToolsReadProjectionTests): a field added here without
/// the same change there makes the read unreadable in AI Menu instead of silently forwarded.
/// Synthetic values only.
/// </summary>
public sealed class ControllerReadContractTests
{
    public const string Languages =
        "{\"application_language\":\"hebrew\",\"my_language\":\"he\",\"second_language\":\"en\",\"translation_target\":null,\"translate_captured_text\":false,\"translate_words_on_hover\":true}";

    public const string Shortcuts =
        "[{\"id\":\"tool.notes\",\"group\":\"Tools\",\"scope\":\"global\",\"name\":\"Notes\",\"keys\":\"F8\",\"customized\":false,\"disabled\":false,\"customizable\":true}]";

    public const string AiModels =
        "{\"routes\":[{\"purpose\":\"translation\",\"provider\":\"openai\",\"model\":\"gpt-6-luna\",\"ready\":true}],\"providers\":[{\"provider\":\"openai\",\"name\":\"OpenAI\",\"has_key\":true}]}";

    public const string Note = "{\"title\":\"Synthetic\",\"text\":\"Synthetic text\",\"truncated\":false}";

    public const string Calendar = "{\"events\":[{\"date\":\"2026-12-20\",\"text\":\"Synthetic\"}],\"truncated\":true}";

    public const string Capabilities =
        "{\"categories\":[{\"category\":\"item_create\",\"policy\":\"ask\",\"needs_instruction\":true}],\"operations\":[{\"operation\":\"notes.create\",\"category\":\"item_create\",\"policy\":\"ask\"}],\"appearance_styles\":[\"slate\",\"graphite_tint\"]}";

    [Fact]
    public void EachRead_IsSerializedExactlyAsAiMenuExpectsIt()
    {
        Assert.Equal(Languages, Serialize(new ControllerLanguagesData(ControllerLanguage.Hebrew, "he", "en", null, false, true)));
        Assert.Equal(Shortcuts, Serialize<IReadOnlyList<ControllerShortcutData>>([new ControllerShortcutData("tool.notes", "Tools", "global", "Notes", "F8", false, false, true)]));
        Assert.Equal(AiModels, Serialize(new ControllerAiData(
            [new ControllerAiRouteData("translation", "openai", "gpt-6-luna", true)],
            [new ControllerAiProviderData("openai", "OpenAI", true)])));
        Assert.Equal(Note, Serialize(new ControllerNoteData("Synthetic", "Synthetic text", false)));
        Assert.Equal(Calendar, Serialize(new ControllerCalendarData([new ControllerEventData("2026-12-20", "Synthetic")], true)));
        Assert.Equal(Capabilities, Serialize(new ControllerCapabilitiesData(
            [new ControllerCategoryState(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Ask, true)],
            [new ControllerCapability("notes.create", ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Ask)],
            [ControllerAppearanceStyle.Slate, ControllerAppearanceStyle.GraphiteTint])));
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, ControllerProtocol.Json);
}
