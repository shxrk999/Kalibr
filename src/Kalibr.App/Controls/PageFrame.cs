using System.Windows;
using System.Windows.Controls;

namespace Kalibr.App.Controls;

/// <summary>
/// Общая раскладка страницы: заголовок слева, главные действия справа, под ними — полоса хода операции
/// и содержимое на всю ширину.
/// </summary>
public class PageFrame : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageFrame), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ActionsProperty =
        DependencyProperty.Register(nameof(Actions), typeof(object), typeof(PageFrame), new PropertyMetadata(null));

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(PageFrame), new PropertyMetadata(null));

    static PageFrame()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PageFrame), new FrameworkPropertyMetadata(typeof(PageFrame)));
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Кнопки справа от заголовка.</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    /// <summary>Короткая подпись под заголовком (необязательно).</summary>
    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }
}
