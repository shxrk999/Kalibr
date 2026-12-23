using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kalibr.App.Dialogs;
using Kalibr.Core.Model;
using Kalibr.Core.Operations;

namespace Kalibr.App.ViewModels;

public sealed partial class SampleRow : ObservableObject
{
    [ObservableProperty]
    private bool isChecked;

    public required string Title { get; init; }

    public required string Description { get; init; }

    public TweakStatus Status { get; init; }
}

/// <summary>
/// Образцы общих элементов для проверки внешнего вида. Видна только при запуске с ключом --gallery.
/// В системе ничего не меняет.
/// </summary>
public sealed partial class GalleryViewModel : PageViewModel
{
    private readonly IDialogService dialogs;
    private readonly OperationRunner operations;

    [ObservableProperty]
    private SampleRow? selectedRow;

    public GalleryViewModel(IDialogService dialogs, OperationRunner operations)
        : base("Образцы элементов")
    {
        this.dialogs = dialogs;
        this.operations = operations;
        Rows.Add(new SampleRow { Title = "Первый пункт", Description = "Описание видно при выборе строки и в подсказке.", Status = TweakStatus.Applied });
        Rows.Add(new SampleRow { Title = "Второй пункт", Description = "Галочка стоит у рекомендованного и ещё не применённого.", Status = TweakStatus.NotApplied, IsChecked = true });
        Rows.Add(new SampleRow { Title = "Третий пункт", Description = "Windows не даёт применить этот пункт на этом ПК.", Status = TweakStatus.Unsupported });
        SelectedRow = Rows[1];
    }

    public ObservableCollection<SampleRow> Rows { get; } = new();

    public IReadOnlyList<Severity> Severities { get; } = new[] { Severity.Important, Severity.Desirable, Severity.Info, Severity.Ok };

    [RelayCommand]
    private void ShowConfirm()
    {
        dialogs.Confirm(
            "Удалить выбранное?",
            "Будет выполнено:",
            new[]
            {
                new ConfirmItem("Очистить временные файлы"),
                new ConfirmItem("Очистить кэш шейдеров"),
                new ConfirmItem("Удалить всё содержимое папки «Загрузки»", IsDanger: true),
            },
            "Удалить",
            danger: true,
            warning: "Удалённые файлы нельзя вернуть.");
    }

    [RelayCommand]
    private Task RunProgressAsync() => operations.RunAsync("Проверка хода операции", async ctx =>
    {
        for (int i = 0; i <= 40; i++)
        {
            ctx.Token.ThrowIfCancellationRequested();
            ctx.Report($"Проверка хода операции: шаг {i} из 40", i * 2.5);
            await Task.Delay(75, ctx.Token).ConfigureAwait(false);
        }
    });

    [RelayCommand]
    private Task RunErrorAsync() => operations.RunAsync(
        "Проверка ошибки",
        new Action<OperationContext>(_ => throw new InvalidOperationException("Это проверочная ошибка: программа не упала, ошибка записана в журнал.")));
}
