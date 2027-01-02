using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using TypeWhisper.Linux.Services;
using TypeWhisper.Linux.Services.Localization;
using TypeWhisper.Linux.ViewModels.Sections;

namespace TypeWhisper.Linux.Views.Sections;

public partial class DictationSection : UserControl
{
    public DictationSection()
    {
        InitializeComponent();
        // Activate the live mic-level preview only while this section is
        // actually on screen; deactivate when navigated away from to avoid
        // holding the audio device open unnecessarily.
        AttachedToVisualTree += (_, _) =>
        {
            var viewModel = DataContext as DictationSectionViewModel;
            viewModel?.RefreshDroppedModel();
            viewModel?.ActivatePreview();
        };
        DetachedFromVisualTree += (_, _) =>
            (DataContext as DictationSectionViewModel)?.DeactivatePreview();
    }

    // Re-poll providers for current models whenever the model dropdown opens,
    // so newly added models appear without a manual "Validate".
    private void OnModelDropDownOpened(object? sender, EventArgs e)
    {
        if (DataContext is DictationSectionViewModel viewModel)
        {
            _ = viewModel.RefreshProviderModelsAsync();
        }
    }

    // ReSharper disable once AsyncVoidEventHandlerMethod -- Avalonia UI event handler; void return is mandated by the RoutedEventHandler/EventHandler delegate signature.
    private async void OnDeleteSelectedModel(
        object? sender,
        RoutedEventArgs e
    )
    {
        if (
            DataContext is not DictationSectionViewModel { SelectedModel: { } selected } viewModel
        )
        {
            return;
        }

        await ConfirmAndDeleteModelAsync(selected.DisplayLabel, () => viewModel.DeleteModelAsync(selected),
            viewModel.IsLocalModelLinked(selected.ModelId));
    }

    // ReSharper disable once AsyncVoidEventHandlerMethod -- Avalonia UI event handler; void return is mandated by the RoutedEventHandler/EventHandler delegate signature.
    private async void OnRemoveLocalModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DictationSectionViewModel viewModel
            || (sender as Control)?.DataContext is not LocalModelCard card)
        {
            return;
        }

        await ConfirmAndDeleteModelAsync(card.DisplayName, () => viewModel.DeleteLocalModelAsync(card), card.HasLink);
    }

    // Only the dialogs are uncontained here; the view model catches its own
    // file-system failures, so Window alone is correct.
    private static Task<bool> ConfirmAndDeleteModelAsync(string label, Func<Task<string?>> delete, bool linked) =>
        UiOperations.RunAsync(
            "confirm and delete model",
            Loc.Instance["Common.Delete"],
            UiFailureKind.Window,
            async () =>
            {
                var dialog = new MessageDialogWindow();
                var confirmed = await dialog.ShowConfirmationAsync(
                    Loc.Instance[linked ? "Dictation.ModelUnlinkTitle" : "Dictation.DeleteModelTitle"],
                    Loc.Instance.GetString(linked ? "Dictation.ModelUnlinkMessage" : "Dictation.DeleteModelMessage", label),
                    Loc.Instance[linked ? "Dictation.ModelUnlink" : "Common.Delete"]
                );

                if (confirmed && await delete() is { } error)
                {
                    await new MessageDialogWindow().ShowMessageAsync(Loc.Instance["Common.Delete"], error);
                }
            }
        );

    // ReSharper disable once AsyncVoidEventHandlerMethod -- Avalonia UI event handler; void return is mandated by the RoutedEventHandler/EventHandler delegate signature.
    private async void OnChangeModelStorage(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DictationSectionViewModel viewModel)
        {
            return;
        }

        await UiOperations.RunAsync(
            "select model storage folder",
            Loc.Instance["Dictation.ModelStorage"],
            UiFailureKind.StorageProvider | UiFailureKind.FileSystem,
            async () =>
            {
                var topLevel = TopLevel.GetTopLevel(this);
                if (topLevel?.StorageProvider is null)
                {
                    return;
                }

                var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions
                    {
                        Title = Loc.Instance["Dialog.ChooseModelStorageFolder"],
                        AllowMultiple = false,
                    }
                );

                var path = (folders.Count > 0 ? folders[0] : null)?.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(path))
                {
                    await viewModel.ChangeModelStorageAsync(path);
                }
            },
            presenter: message =>
            {
                viewModel.ModelStorageStatusText = message;
                return Task.CompletedTask;
            }
        );
    }

    // ReSharper disable once AsyncVoidEventHandlerMethod -- Avalonia requires a void event handler.
    private async void OnLinkLocalModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DictationSectionViewModel viewModel
            || (sender as Control)?.DataContext is not LocalModelCard { CanLink: true } card) return;
        await UiOperations.RunAsync("link verified model", Loc.Instance["Dictation.ModelLink"],
            UiFailureKind.StorageProvider | UiFailureKind.FileSystem, async () =>
            {
                if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
                var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = Loc.Instance["Dictation.ModelLinkPicker"],
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("GGUF") { Patterns = ["*.gguf"] }],
                });
                var path = (files.Count > 0 ? files[0] : null)?.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(path)) await viewModel.LinkLocalModelAsync(card, path);
            }, presenter: message =>
            {
                viewModel.StatusText = message;
                return Task.CompletedTask;
            });
    }

    private static UiOperationGuard UiOperations =>
        Program.Services.GetRequiredService<UiOperationGuard>();
}
