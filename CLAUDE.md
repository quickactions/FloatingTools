# FloatingTools development notes

- **Reuse the design system.** Before adding any control or surface (scroll bars, buttons, check boxes, text inputs, menus and popups, focus and hover states, typography, spacing, theme colours), use the shared styles and tokens in `src/FloatingTools.App/SharedUi`. Never let a control fall back to the default WPF look, and don't create a second design for something that exists. See [docs/design-system.md](docs/design-system.md). `tests/FloatingTools.Tests/Views/DesignSystemRatchetTests.cs` enforces the known limits.
- **Check new UI in both themes and both languages:** Light and Dark, English and Hebrew (right to left).
