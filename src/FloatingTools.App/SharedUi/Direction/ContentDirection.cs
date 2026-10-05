using System.Windows;
using System.Windows.Controls;

namespace FloatingTools.App.SharedUi.Direction;

/// <summary>
/// Opt-in content direction for editable text: an enabled TextBox takes its flow
/// direction from what it contains instead of from its container.
/// </summary>
/// <remarks>
/// The direction is written as a local value. FlowDirection is inherited, and a value
/// written with SetCurrentValue keeps its inherited source, so a container whose
/// direction changes later silently replaces it; a local value cannot be replaced that
/// way. Alignment stays at the flow-relative start (TextAlignment.Left), which WPF places
/// on the physical right under RTL, so the text always sits on the side its direction
/// implies. Text that has no Hebrew or English letter (digits, punctuation) reads LTR.
/// </remarks>
public enum ContentDirectionRule
{
    /// <summary>The first Hebrew or English letter decides.</summary>
    FirstStrongLetter,

    /// <summary>The first paragraph of a sent chat message: <see cref="MixedTextDirectionResolver"/>.</summary>
    MixedFirstParagraph
}

public static class ContentDirection
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(ContentDirection),
            new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>
    /// The direction of the field while it holds no text, so a translated placeholder
    /// sits on the side of the language it is written in.
    /// </summary>
    public static readonly DependencyProperty EmptyFlowDirectionProperty =
        DependencyProperty.RegisterAttached(
            "EmptyFlowDirection",
            typeof(FlowDirection),
            typeof(ContentDirection),
            new PropertyMetadata(FlowDirection.LeftToRight, OnEmptyFlowDirectionChanged));

    /// <summary>How text is judged. Opt-in per field; most fields keep the first-letter rule.</summary>
    public static readonly DependencyProperty RuleProperty =
        DependencyProperty.RegisterAttached(
            "Rule",
            typeof(ContentDirectionRule),
            typeof(ContentDirection),
            new PropertyMetadata(ContentDirectionRule.FirstStrongLetter, OnEmptyFlowDirectionChanged));

    public static ContentDirectionRule GetRule(DependencyObject element) =>
        (ContentDirectionRule)element.GetValue(RuleProperty);

    public static void SetRule(DependencyObject element, ContentDirectionRule value) =>
        element.SetValue(RuleProperty, value);

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    public static FlowDirection GetEmptyFlowDirection(DependencyObject element) =>
        (FlowDirection)element.GetValue(EmptyFlowDirectionProperty);

    public static void SetEmptyFlowDirection(DependencyObject element, FlowDirection value) =>
        element.SetValue(EmptyFlowDirectionProperty, value);

    /// <summary>The direction an enabled field shows for <paramref name="text"/>.</summary>
    public static FlowDirection Resolve(
        string? text,
        FlowDirection emptyFlowDirection,
        ContentDirectionRule rule = ContentDirectionRule.FirstStrongLetter) =>
        string.IsNullOrWhiteSpace(text)
            ? emptyFlowDirection
            : (rule == ContentDirectionRule.MixedFirstParagraph
                ? MixedTextDirectionResolver.ResolveFirstParagraph(text)
                : TextDirectionResolver.Resolve(text)).ToFlowDirection();

    private static void OnIsEnabledChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox textBox)
        {
            return;
        }

        textBox.TextChanged -= OnTextChanged;
        if (e.NewValue is true)
        {
            textBox.TextChanged += OnTextChanged;
            Apply(textBox);
        }
    }

    private static void OnEmptyFlowDirectionChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs e)
    {
        if (element is TextBox textBox && GetIsEnabled(textBox))
        {
            Apply(textBox);
        }
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e) =>
        Apply((TextBox)sender);

    // Writes only on change, so typing within one direction does not touch layout.
    private static void Apply(TextBox textBox)
    {
        var flowDirection = Resolve(textBox.Text, GetEmptyFlowDirection(textBox), GetRule(textBox));
        if (textBox.ReadLocalValue(FrameworkElement.FlowDirectionProperty)
                is not FlowDirection current
            || current != flowDirection)
        {
            textBox.SetValue(FrameworkElement.FlowDirectionProperty, flowDirection);
        }

        if (textBox.ReadLocalValue(TextBox.TextAlignmentProperty)
                is not TextAlignment alignment
            || alignment != TextAlignment.Left)
        {
            textBox.SetValue(TextBox.TextAlignmentProperty, TextAlignment.Left);
        }
    }
}
