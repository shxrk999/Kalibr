using System.Windows;
using System.Windows.Controls;
using Kalibr.Core.Model;

namespace Kalibr.App.Controls;

/// <summary>Метка важности: ВАЖНО / ЖЕЛАТЕЛЬНО / ИНФО / В НОРМЕ.</summary>
public class SeverityBadge : Control
{
    public static readonly DependencyProperty SeverityProperty =
        DependencyProperty.Register(nameof(Severity), typeof(Severity), typeof(SeverityBadge),
            new PropertyMetadata(Severity.Info, (d, _) => ((SeverityBadge)d).UpdateText()));

    private static readonly DependencyPropertyKey TextPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(Text), typeof(string), typeof(SeverityBadge), new PropertyMetadata(Labels.Of(Severity.Info)));

    public static readonly DependencyProperty TextProperty = TextPropertyKey.DependencyProperty;

    static SeverityBadge()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SeverityBadge), new FrameworkPropertyMetadata(typeof(SeverityBadge)));
    }

    public Severity Severity
    {
        get => (Severity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string Text => (string)GetValue(TextProperty);

    private void UpdateText() => SetValue(TextPropertyKey, Labels.Of(Severity));
}

/// <summary>Состояние пункта: «✓ Применено» зелёным, «Не применено», «Не поддерживается».</summary>
public class StatusLabel : Control
{
    public static readonly DependencyProperty StatusProperty =
        DependencyProperty.Register(nameof(Status), typeof(TweakStatus), typeof(StatusLabel),
            new PropertyMetadata(TweakStatus.NotApplied, (d, _) => ((StatusLabel)d).UpdateText()));

    private static readonly DependencyPropertyKey TextPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(Text), typeof(string), typeof(StatusLabel), new PropertyMetadata(Labels.Of(TweakStatus.NotApplied)));

    public static readonly DependencyProperty TextProperty = TextPropertyKey.DependencyProperty;

    static StatusLabel()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusLabel), new FrameworkPropertyMetadata(typeof(StatusLabel)));
    }

    public TweakStatus Status
    {
        get => (TweakStatus)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public string Text => (string)GetValue(TextProperty);

    private void UpdateText() => SetValue(TextPropertyKey, Labels.Of(Status));
}
