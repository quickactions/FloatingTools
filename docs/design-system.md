# Design system

FloatingTools has one look, defined once in `src/FloatingTools.App/SharedUi`. Every new control or surface reuses it.

## The rule

Before adding a control, a surface or a style, look for the shared one and use it.

- **Never** let a control fall back to the default Windows/WPF look. In particular, a `ScrollViewer`, `CheckBox`, `ComboBox`, `TextBox` or `ContextMenu` without a style will look like Windows, not like FloatingTools.
- **No new designs** for something that already exists. If a shared style is close but not right, extend it in `SharedUi` so every tool benefits, rather than copying it into one view.
- **No literal colours, radii or sizes** in views. Use the tokens.
- **Controls built in code** take the same styles, with `SetResourceReference(StyleProperty, "…")`.

The ratchet tests in `tests/FloatingTools.Tests/Views/DesignSystemRatchetTests.cs` count the known exceptions. A change that adds a hard-coded colour, radius, state trigger, unstyled `ScrollViewer` or unstyled `CheckBox` fails there.

## Where things are

| Need | Use |
|---|---|
| Colours (Light and Dark) | `SharedUi/Tokens/Colors.Light.xaml`, `Colors.Dark.xaml`, always through `DynamicResource` so the theme switches |
| Spacing, radii, typography | `SharedUi/Tokens/Spacing.xaml`, `Radii.xaml`, `Typography.xaml` |
| Scrolling | `FloatingToolsSharedScrollViewerStyle` (overlay `FloatingToolsSharedMinimalScrollBarStyle`). Add `Padding="{StaticResource FloatingToolsSpacingScrollContentGutter}"` so the bar never covers content, and `controls:SmoothWheelScrollBehavior.IsEnabled="True"` for the panel's wheel feel |
| Buttons | `Buttons.xaml`: icon, chrome (window header), action, row, navigation and tool-tile buttons; the shared remove X (`FloatingToolsSharedRemoveItemButtonStyle`, or the hover-revealed variant) and the hover-revealed icon action (`FloatingToolsSharedRevealIconButtonStyle`, e.g. copying one Controller message) |
| Selection check in a list | `FloatingToolsSharedSelectionCheckStyle`, with `ItemSelectionBehavior.Check` so a click on it toggles the item |
| Text inputs | `TextBoxes.xaml` (`FloatingToolsSharedTextBoxStyle`, `FloatingToolsSharedBorderedTextBoxStyle`), `Inputs.xaml` (search box, composer surface). The bordered box is single-line, 30 high, with the line centred. Its Padding's left and right are the text inset, and its top and bottom only need to leave room for the line. Don't override them to make text fit. |
| Drop-downs | `SettingsComboBoxes.xaml` (`SettingsComboBoxStyle`, `CompactFormComboBoxStyle`) |
| Menus and popups | `ContextMenus.xaml`, `SharedUi/Controls/AnchoredMenu.cs`, `SharedUi/Popups/AnchoredPopupHost` |
| Tool headers and settings pages | `ToolHeader.xaml` / `ToolHeaderControl`, `SettingsPageShell` (`ContentFlowDirection` sets the direction of the page content, which is the shell's logical child: set it, not `FlowDirection` on an inner element; `HeaderFlowDirection` and `TitleFlowDirection` set the header) |
| Settings text, rows and sections | `Settings.xaml`: section heading, label, note, status and error text; the category row and link row buttons; `FloatingToolsSettingsRowComboBoxStyle` (a fixed-width choice beside its label, so the label keeps the row); `FloatingToolsSharedDisclosureStyle` (an `Expander` for details that may be collapsed); `FloatingToolsSharedCompactActionButtonStyle`; `FloatingToolsSharedPasswordBoxStyle`. See [settings.md](settings.md) |
| Tooltips | `Tooltips.xaml` |
| Hover, pressed, focus and selected states | the shared styles above together with `SharedUi/Controls/InteractionState.cs`, not local triggers |

## Checking a new surface

- Check it in Light and Dark.
- Check it in English and Hebrew: right-to-left layout mirrors, and keys and numbers keep their order.
- Check it at the Standard and Large panel sizes.
- Check it with the keyboard: focus is visible and Esc closes overlays.
