using CommunityToolkit.Mvvm.ComponentModel;

namespace Kalibr.App.ViewModels;

/// <summary>Основа страницы раздела.</summary>
public abstract class PageViewModel : ObservableObject
{
    protected PageViewModel(string title)
    {
        Title = title;
    }

    public string Title { get; }

    /// <summary>Страница стала видимой.</summary>
    public virtual void OnShown()
    {
    }

    /// <summary>Пользователь ушёл со страницы.</summary>
    public virtual void OnHidden()
    {
    }
}

/// <summary>Пустая страница для недоступного раздела.</summary>
public sealed class PlaceholderViewModel : PageViewModel
{
    public PlaceholderViewModel(string title)
        : base(title)
    {
    }
}

/// <summary>Пункт бокового меню.</summary>
public sealed class NavItem
{
    public NavItem(string key, string title, string glyph, PageViewModel page)
    {
        Key = key;
        Title = title;
        Glyph = glyph;
        Page = page;
    }

    public string Key { get; }

    public string Title { get; }

    /// <summary>Символ Segoe Fluent Icons.</summary>
    public string Glyph { get; }

    public PageViewModel Page { get; }
}
