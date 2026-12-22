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
| Colours (Light and Dark) | `SharedUi/Tokens/Colors.Light.xaml`, `Colors.Dark.xaml` (the Graphite Tint look) and `SharedUi/Tokens/Appearances/<Style>.<Theme>.xaml` (Slate, Paper, Ink, Mono), always through `DynamicResource` so the theme and the style switch. See [Appearances](#appearances) |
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

## Identity: accent, tool hues and focus

- **One accent.** `FloatingToolsBrushAccent` is indigo and marks app-wide actions: Send, the focus ring, selection. `FloatingToolsBrushForegroundOnAccent` is the glyph or text on an accent fill. For an icon button filled with the accent use `FloatingToolsSharedAccentIconButtonStyle` (Send in Translation, Quick Chat and Controller).
- **Tool hues belong to tools.** `FloatingToolsBrushTool<Tool>` (Controller teal, Translation blue, Notes amber, Quick Chat violet, Calendar coral) and `...Tint` are used in only four places: the tool's toolbar glyph, the selected tile's edge (`InteractionState.AccentBrush`/`AccentEdge`) and background tint (`AccentTintBrush`), the 2 px rule under the panel header, and the 7 px mark before the title (`ToolHeaderControl.MarkBrush`). Do not use a tool hue for buttons, links, text or other chrome. A new tool needs its own hue in both colour files, at least 3:1 on every surface it is drawn on and clearly distinct from the others and from the accent; `IdentityTokenTests` checks this.
- **Calendar and Notes keep their semantic colours** (`AccentToday`, `AccentHoliday`, `AccentFavorite`, `AccentWarning`): they carry meaning, so they are not the app accent and not a tool hue.
- **Tool glyphs** are 24 × 24 line drawings (stroke about 1.7) in `Resources/SharedWindowStyles.xaml`, each with its own silhouette so they stay apart at 22 px and in greyscale. They are stroked with the tool brush and never filled with a background colour.
- **Focus.** Every shared button shows the 2 px `FloatingToolsBrushBorderFocus` ring (`FloatingToolsStrokeFocus`) for keyboard focus. A control filled with the accent draws the same ring just outside its fill (`FloatingToolsSharedAccentFillFocusVisualStyle`). Only text inputs, which show focus on their own border, use `FocusVisualStyle="{x:Null}"`.
- **Muted text** meets 4.5:1 on the base, elevated and control surfaces in both themes.

## Appearances

Settings → General has two independent choices: the **theme** (System, Dark, Light) and the **style**. The style is a complete colour dictionary per theme; `ThemeService` merges `ThemeService.DictionaryFor(style, theme)` last, so every `DynamicResource` follows both choices at once.

| Style | Character | Accent | Selected tool |
|---|---|---|---|
| **Slate** (default, also for settings files with no style) | cool grays | muted steel blue | slim steel-blue edge and tint, neutral glyphs, no title dot |
| **Paper** | warm neutrals | terracotta | terracotta edge and tint, neutral glyphs, no title dot |
| **Ink** | near-black / stone | muted green | green outline, no edge colour, no title dot |
| **Mono** | gray and white (Light), charcoal and gray (Dark) | none: no chromatic colour at all | white or black edge and outline: shape, border and tone, not colour, show selection and focus |
| **Graphite Tint** | the original coloured look | indigo, with a hue per tool | per-tool edge and tint, coloured glyphs, title dot |

Rules:

- Every appearance file has **exactly the keys of the base `Colors.<Theme>.xaml`** and differs only in values. `AppearanceStyleTokenTests` checks the key sets, the text, accent, focus and glyph contrast in every style and theme, that Mono has no chromatic colour, and that the semantic colours keep their meaning.
- **Semantic colours do not change with the style**: `StatusError`, `StatusSuccess`, `StatusWarning`, `AccentToday`, `AccentHoliday`, `AccentFavorite` (Calendar states, warnings).
- Style traits that are not colours live in the same files: `FloatingToolsToolMarkVisibility` (the decorative dot before a title; only Graphite Tint shows it) and `FloatingToolsStrokeToolRule` (the header rule thickness).
- Per tool, the tokens are `Tool<T>` (selection edge and mark), `Tool<T>Tint` (selected tile background), `ToolGlyph<T>` (the glyph stroke) and `ToolRule<T>` (the header rule); `ToolSelectedOutline` is the selected tile's outline.
- **Adding a style:** add `AppAppearanceStyle` and `ThemeService.DictionaryFor` entries, create the two dictionaries from a base file, give the style a name in `SettingsStrings` (both languages), and add it to `AppearanceStyleTokenTests.Looks`. Leave a custom accent picker to a later batch: nothing reads a user colour yet.

## Checking a new surface

- Check it in Light and Dark, and in every style (Slate, Paper, Ink, Mono, Graphite Tint); in Mono nothing may depend on colour alone.
- Check it in English and Hebrew: right-to-left layout mirrors, and keys and numbers keep their order.
- Check it at the Standard and Large panel sizes.
- Check it with the keyboard: focus is visible and Esc closes overlays.
