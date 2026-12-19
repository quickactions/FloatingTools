using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Services;

public sealed class WindowCoordinatorGlobalShortcutContractTests
{
    [Fact]
    public void ExitWorkflow_IncludesGlobalHotkeyCleanupStep()
    {
        var code = ReadWindowCoordinatorSource();

        Assert.Contains("\"Global hotkey cleanup\"", code);
        Assert.Contains("_globalHotkeyService.Dispose()", code);
    }

    [Fact]
    public void ShowToolbar_RegistersGlobalHotkeysWithCorrectIdsKeysAndCallbacks()
    {
        var code = ReadWindowCoordinatorSource();
        var showToolbarBody = ExtractMethodBody(code, "public void ShowToolbar()");
        Assert.Contains("EnsureGlobalHotkeysRegistered();", showToolbarBody);

        var ensureBody = ExtractMethodBody(
            code, "private void EnsureGlobalHotkeysRegistered()");
        Assert.Contains("if (_globalHotkeysRegistered)", ensureBody);
        Assert.Contains("RegisterGlobalHotkeys(handle);", ensureBody);

        // Each Windows hotkey id is tied to its registry entry and callback; the keys come from
        // the shortcut registry, so a key changed in Settings is the key that is registered.
        var table = code[code.IndexOf("GlobalHotkeys =>", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("];", StringComparison.Ordinal)];
        Assert.Contains("(ShowHideHotkeyId, ShortcutIds.ToggleVisibility, ToggleApplicationVisibility)", table);
        Assert.Contains("(ExtractTextHotkeyId, ShortcutIds.CaptureAndTranslate, TriggerCaptureAndTranslateFromScreen)", table);
        Assert.Contains("(CaptureOnlyHotkeyId, ShortcutIds.CaptureText, TriggerExtractTextFromScreen)", table);
        Assert.Contains("(OpenControllerHotkeyId, ShortcutIds.OpenController, () => OpenTool(ToolId.Controller))", table);
        Assert.Contains("(OpenCurrentToolHotkeyId, ShortcutIds.OpenCurrentTool, () => OpenTool(null))", table);
        var registerBody = ExtractMethodBody(code, "private void RegisterGlobalHotkeys(IntPtr handle)");
        Assert.Contains("registry.GesturesFor(shortcutId)", registerBody);
        Assert.Contains("_globalHotkeyService.TryRegister(handle, id, gesture.Modifiers, gesture.Key, callback)", registerBody);

        // The established default keys are unchanged.
        var defaults = new FloatingTools.App.Services.Shortcuts.ShortcutRegistry();
        Assert.Equal("Ctrl+Alt+H", defaults.DisplayText(FloatingTools.App.Services.Shortcuts.ShortcutIds.ToggleVisibility));
        Assert.Equal("Ctrl+Alt+T", defaults.DisplayText(FloatingTools.App.Services.Shortcuts.ShortcutIds.CaptureAndTranslate));
        Assert.Equal("Ctrl+Alt+C", defaults.DisplayText(FloatingTools.App.Services.Shortcuts.ShortcutIds.CaptureText));
    }

    [Fact]
    public void HotkeyIds_AreDistinct()
    {
        var code = ReadWindowCoordinatorSource();

        Assert.Contains("internal const int ShowHideHotkeyId = 1;", code);
        Assert.Contains("internal const int ExtractTextHotkeyId = 2;", code);
        Assert.Contains("internal const int CaptureOnlyHotkeyId = 3;", code);
        Assert.Contains("internal const int OpenControllerHotkeyId = 4;", code);
        Assert.Contains("internal const int OpenCurrentToolHotkeyId = 5;", code);
    }

    [Theory]
    [InlineData("private void ToggleApplicationVisibility()")]
    [InlineData("private void HideApplicationVisibility()")]
    [InlineData("private void RestoreApplicationVisibility()")]
    [InlineData("private void ShowAndFocusTool(ToolId? tool)")]
    [InlineData("private async void TriggerExtractTextFromScreen()")]
    [InlineData("private async void TriggerCaptureAndTranslateFromScreen()")]
    [InlineData("private async Task CaptureFromHotkeyAsync(bool translate)")]
    public void VisibilityAndCaptureMethods_NeverMutatePanelStateOrReachTheExitPath(
        string methodSignature)
    {
        var code = ReadWindowCoordinatorSource();
        var body = ExtractMethodBody(code, methodSignature);

        Assert.DoesNotContain("PanelState =", body);
        Assert.DoesNotContain("CloseAll(", body);
        Assert.DoesNotContain("RequestExitAsync(", body);
        Assert.DoesNotContain("Shutdown(", body);
        Assert.DoesNotContain("ExitRequested", body);
    }

    [Fact]
    public void ExtractTextHotkey_RoutesToTheExistingCaptureTextCommandWithoutDuplicatingCaptureOrOcr()
    {
        var code = ReadWindowCoordinatorSource();
        var captureOnly = ExtractMethodBody(
            code, "private async void TriggerExtractTextFromScreen()");
        var captureAndTranslate = ExtractMethodBody(
            code, "private async void TriggerCaptureAndTranslateFromScreen()");
        var shared = ExtractMethodBody(
            code, "private async Task CaptureFromHotkeyAsync(bool translate)");

        Assert.Contains("CaptureFromHotkeyAsync(translate: false)", captureOnly);
        Assert.Contains("CaptureFromHotkeyAsync(translate: true)", captureAndTranslate);
        Assert.Contains("_translationToolViewModel.CaptureTextForShortcutAsync()", shared);
        Assert.Contains("_viewModel.SelectToolCommand.Execute(ToolId.Translation)", shared);
        Assert.Contains("_translationToolViewModel.TranslateCapturedTextAsync(outcome.AppliedText)", shared);
        Assert.DoesNotContain("IScreenTextCaptureService", shared);
        Assert.DoesNotContain("ScreenCaptureOverlayWindow", shared);
        Assert.DoesNotContain("ILocalOcrService", shared);
    }

    [Fact]
    public void ExtractTextHotkey_OnlyShowsTranslationWhenCaptureAppliedUsefulText()
    {
        var code = ReadWindowCoordinatorSource();
        var body = ExtractMethodBody(
            code, "private async Task CaptureFromHotkeyAsync(bool translate)");

        var guardIndex = body.IndexOf("outcome.AppliedText is null", StringComparison.Ordinal);
        var selectIndex = body.IndexOf(
            "_viewModel.SelectToolCommand.Execute(ToolId.Translation)",
            StringComparison.Ordinal);

        Assert.True(guardIndex >= 0, "Captures without applied text must be guarded.");
        Assert.True(selectIndex > guardIndex, "A useful capture still opens Translation.");
        Assert.Contains("outcome.SelectionCompleted", body);
        Assert.Contains("ShowCaptureStatus(\"No text detected.\", wasHidden)", body);
        Assert.Contains("_capturePanelWasVisible = true;", body);
        Assert.Contains("if (!_restoreCapturePanelOnNormal)", body);
        Assert.Contains("ShowPanel();", body);
        // Ctrl+Alt+T always translates; Ctrl+Alt+C only with automatic translation turned on.
        Assert.Contains(
            "if (!(translate || _translationToolViewModel.TranslateCapturedText) || IsStopping)", body);
        Assert.Contains("_translationToolViewModel.TranslateCapturedTextAsync(outcome.AppliedText)", body);
    }

    [Fact]
    public void CompletedSelectionRestoresAnExplicitlyHiddenApplication()
    {
        var code = ReadWindowCoordinatorSource();
        var body = ExtractMethodBody(
            code, "private void OnCaptureFinished(object? sender, CaptureFinishedEventArgs e)");

        Assert.Contains("if (e.SelectionCompleted) RestoreApplicationVisibility();", body);
    }

    [Fact]
    public void RegistrationFailuresReportBothNewShortcuts()
    {
        var code = ReadWindowCoordinatorSource();
        var register = ExtractMethodBody(code, "private void RegisterGlobalHotkeys(IntPtr handle)");
        var status = ExtractMethodBody(code, "private void UpdateGlobalShortcutsStatus(");

        // Every shortcut that fails is named with its current key; the others keep working.
        Assert.Contains("unavailable.Add((shortcutId, gesture.ToString()!));", register);
        Assert.Contains("UpdateGlobalShortcutsStatus(unavailable);", register);
        // Settings words it (in the app's language, again when that changes); the log keeps English.
        Assert.Contains("_translationToolViewModel.Settings.ShowUnavailableGlobalShortcuts(unavailable);", status);
        Assert.Contains("SettingsStrings.English.GlobalShortcutsUnavailable(unavailable)", status);

        var both = SettingsStrings.English.GlobalShortcutsUnavailable(
            [(ShortcutIds.CaptureText, "Ctrl+Shift+T"), (ShortcutIds.ToggleVisibility, "Ctrl+Shift+Space")]);
        Assert.Equal(
            $"{ShortcutCatalog.Find(ShortcutIds.CaptureText)!.NameEn} (Ctrl+Shift+T) and {ShortcutCatalog.Find(ShortcutIds.ToggleVisibility)!.NameEn} (Ctrl+Shift+Space) unavailable — already in use by another app.",
            both);
        Assert.Contains(ShortcutCatalog.Find(ShortcutIds.CaptureText)!.NameHe,
            SettingsStrings.Hebrew.GlobalShortcutsUnavailable([(ShortcutIds.CaptureText, "Ctrl+Shift+T")]), StringComparison.Ordinal);
    }

    [Fact]
    public void HideApplicationVisibility_HidesBothWindowsAndRemembersPanelVisibility()
    {
        var code = ReadWindowCoordinatorSource();
        var body = ExtractMethodBody(code, "private void HideApplicationVisibility()");

        Assert.Contains("_visibilitySession.Hide(PanelWindow.IsVisible)", body);
        Assert.Contains("ToolbarWindow.MinimizeUi()", body);
        Assert.DoesNotContain("ToolbarWindow.Hide()", body);
    }

    [Fact]
    public void RestoreApplicationVisibility_RestoresPanelOnlyWhenItWasVisibleBeforeHide()
    {
        var code = ReadWindowCoordinatorSource();
        var body = ExtractMethodBody(code, "private void RestoreApplicationVisibility()");

        Assert.Contains("_visibilitySession.Show()", body);
        Assert.Contains("_visibilitySession.PanelWasVisibleBeforeHide", body);
        Assert.Contains("ShowPanel();", body);
        Assert.Contains("ShowToolbar();", body);
    }

    private static string ExtractMethodBody(string code, string methodSignature)
    {
        var signatureIndex = code.IndexOf(methodSignature, StringComparison.Ordinal);
        Assert.True(signatureIndex >= 0, $"Method signature not found: {methodSignature}");

        var openBraceIndex = code.IndexOf('{', signatureIndex + methodSignature.Length);
        Assert.True(openBraceIndex >= 0, $"Opening brace not found for: {methodSignature}");

        var depth = 0;
        for (var index = openBraceIndex; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                depth++;
            }
            else if (code[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[openBraceIndex..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"Unbalanced braces for method: {methodSignature}");
    }

    private static string ReadWindowCoordinatorSource() =>
        File.ReadAllText(FindSourcePath("Services", "WindowCoordinator.cs"));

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
}
