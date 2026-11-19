using Microsoft.UI.Xaml;
using Azunyan.Core;
using Microsoft.UI.Xaml.Controls;

namespace Azunote;

public sealed partial class MainWindow
{
    private MonacoEditorBridge? _monaco;

    private void InitializeMonaco()
    {
        _monaco = new MonacoEditorBridge(MonacoWebView, Editor, MonacoCommand,
            () => _runtime.ObserveTextChanged(),
            () => { _runtime.RefreshStatus(); _runtime.ObserveSelectionChanged(); },
            message => { MonacoError.Message = message; MonacoError.IsOpen = true; });
        _monaco.SetTheme(RootGrid.ActualTheme);
        _monaco.SetLanguage(_runtime.CurrentLanguageModeId);
    }

    private void MonacoCommand(string command, string? text)
    {
        switch (command)
        {
            case "save": ViewModel.SaveCommand.Execute(null); break;
            case "saveAs": ViewModel.SaveAsCommand.Execute(null); break;
            case "open": ViewModel.OpenCommand.Execute(null); break;
            case "new": ViewModel.NewCommand.Execute(null); break;
            case "close": _ = TryCloseAsync(); break;
            case "undo": Undo(); break;
            case "redo": Redo(); break;
            case "find": _runtime.ShowFindPanel(replace: false); break;
            case "replace": _runtime.ShowFindPanel(replace: true); break;
            case "goToLine": _runtime.ShowGoToLine(); break;
            case "palette": ShowCommandPalette(CommandPalettePrefix); break;
            case "findNext": _runtime.FindNext(); break;
            case "findPrevious": _runtime.FindPrevious(); break;
            case "wrap": _runtime.ToggleWordWrap(); break;
            case "duplicateWindow": _application.DuplicateWindow(this); break;
            case "nextWindow": _application.CycleWindow(this, direction: 1); break;
            case "previousWindow": _application.CycleWindow(this, direction: -1); break;
            case "recover" when text is not null:
                _ = _application.OpenTextInNewWindowAsync(text, "Recovered Monaco input"); break;
        }
    }

    private void FocusMonaco()
    {
        MonacoWebView.Focus(FocusState.Programmatic);
        _monaco?.Action("focus");
    }

    private Task<ExternalToolPromptInput?> PromptMonacoToolInputAsync()
    {
        MonacoError.Title = "Monaco prototype";
        MonacoError.Message = "Inline chat is not connected to Monaco yet. Tools without an inline prompt can still edit the document.";
        MonacoError.Severity = InfoBarSeverity.Warning;
        MonacoError.IsClosable = true;
        MonacoError.IsOpen = true;
        return Task.FromResult<ExternalToolPromptInput?>(null);
    }
}
