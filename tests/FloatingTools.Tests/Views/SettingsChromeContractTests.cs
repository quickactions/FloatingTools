using System.Net;
using System.Xml.Linq;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Covers the Settings chrome follow-ups: the connection-test verdict belongs to
/// the API key it tested (not the model picker below it), it is themed with
/// semantic status tokens, and the toolbar shows a Settings icon while the
/// settings page is open instead of the last tool's icon.
/// </summary>
public sealed class SettingsChromeContractTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void ConnectionStatus_SitsUnderItsProvidersKeyActionsAndAboveTheDefaultModel()
    {
        var document = XDocument.Load(FindSourcePath("Views", "AiSettingsView.xaml"));
        var ordered = document.Descendants().ToList();

        var status = ordered.Single(element =>
            (string?)element.Attribute(X + "Name") == "ProviderConnectionStatusText");
        // Each provider row has its own Test button; the verdict follows it, inside the row.
        var testButton = ordered.Last(element =>
            (string?)element.Attribute("Content") == "{vm:SettingsText TestKey}"
            && ordered.IndexOf(element) < ordered.IndexOf(status));
        var providerLabel = ordered.Single(element =>
            (string?)element.Attribute("Text") == "{vm:SettingsText DefaultProvider}");
        var modelLabel = ordered.Single(element =>
            (string?)element.Attribute("Text") == "{vm:SettingsText DefaultModel}");

        var statusIndex = ordered.IndexOf(status);
        Assert.True(
            ordered.IndexOf(testButton) < statusIndex,
            "The verdict must follow the API-key action row it belongs to.");
        Assert.True(
            statusIndex < ordered.IndexOf(providerLabel) && statusIndex < ordered.IndexOf(modelLabel),
            "The verdict must not appear under the default provider or model pickers.");
        Assert.Contains(status.Ancestors(Presentation + "DataTemplate"), _ => true);
    }

    [Fact]
    public void ConnectionStatus_UsesSemanticStatusTokensNotHardcodedColors()
    {
        var document = XDocument.Load(FindSourcePath("Views", "AiSettingsView.xaml"));
        var status = document.Descendants().Single(element =>
            (string?)element.Attribute(X + "Name") == "ProviderConnectionStatusText");
        var markup = status.ToString();
        var shared = XDocument.Load(FindSourcePath("SharedUi", "Styles", "Settings.xaml"));
        var baseStyle = shared.Descendants(Presentation + "Style").Single(element =>
            (string?)element.Attribute(X + "Key") == "FloatingToolsSettingsNoteStyle").ToString();

        Assert.Contains("FloatingToolsSettingsStatusStyle", markup);
        Assert.Contains("FloatingToolsBrushForegroundMuted", baseStyle);
        Assert.Contains("TextWrapping\" Value=\"Wrap", baseStyle);
        Assert.Contains("FloatingToolsBrushStatusSuccess", markup);
        Assert.Contains("FloatingToolsBrushStatusError", markup);
        Assert.DoesNotContain("#FF", markup);
    }

    [Theory]
    [InlineData("Colors.Dark.xaml")]
    [InlineData("Colors.Light.xaml")]
    public void BothPalettes_DefineTheSuccessStatusToken(string paletteFile)
    {
        var palette = File.ReadAllText(
            FindSourcePath("SharedUi", "Tokens", paletteFile));

        Assert.Contains("FloatingToolsColorStatusSuccess", palette);
        Assert.Contains("FloatingToolsBrushStatusSuccess", palette);
    }

    [Fact]
    public void Toolbar_ShowsTheSettingsIconWhileTheSettingsPageIsOpen()
    {
        var toolbar = File.ReadAllText(FindSourcePath("Views", "ToolbarWindow.xaml"));
        var sharedStyles = File.ReadAllText(
            FindSourcePath("Resources", "SharedWindowStyles.xaml"));

        Assert.Contains("ApplicationSettingsIconTemplate", sharedStyles);

        // The settings trigger must come after the per-tool icon triggers so it
        // wins while PanelState is ApplicationSettings.
        var calendarTrigger = toolbar.IndexOf(
            "CalendarIconTemplate", StringComparison.Ordinal);
        var settingsTrigger = toolbar.IndexOf(
            "ApplicationSettingsIconTemplate", StringComparison.Ordinal);
        Assert.True(calendarTrigger >= 0 && settingsTrigger > calendarTrigger);
        Assert.Contains("PanelState.ApplicationSettings", toolbar);
    }

    [Fact]
    public async Task ConnectionVerdict_TracksSuccessFailureAndIsClearedWithTheMessage()
    {
        var status = HttpStatusCode.Unauthorized;
        using var ai = TestAi.OpenAi((_, _) => Task.FromResult(TestAi.Json(status, "{}")));
        var settings = new AiSettingsViewModel(ai.Settings, new NoOpAppSettingsStore(), ai.Routing, ai.Client, new ImmediateDispatcher());
        var row = settings.Providers[0];
        Assert.Null(row.StatusSucceeded);

        await row.TestCommand.ExecuteAsync(null);
        Assert.Equal("The OpenAI API key is invalid or is not authorized.", row.StatusMessage);
        Assert.False(row.StatusSucceeded);

        status = HttpStatusCode.OK;
        await row.TestCommand.ExecuteAsync(null);
        Assert.True(row.StatusSucceeded);

        // Clearing the message must drop the verdict so no stale colour remains.
        row.StatusMessage = null;
        Assert.Null(row.StatusSucceeded);
    }

    private static string FindSourcePath(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            {
                return Path.Combine(
                    [directory.FullName, "src", "FloatingTools.App", .. parts]);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the FloatingTools solution.");
    }

    private sealed class NoOpAppSettingsStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;

        public void Invoke(Action action) => action();
    }
}
