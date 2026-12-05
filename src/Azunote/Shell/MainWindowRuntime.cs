using Azunyan.Core;
using Azunyan.WinUI;

namespace Azunote;

internal sealed class MainWindowRuntime : IDisposable
{
    private readonly MainWindow _window;
    private readonly MainWindow.ViewBoundary _view;
    private readonly MainWindowViewModel _viewModel;
    private readonly DocumentSession _session;
    private readonly WinUiUserPrompt _prompt;
    private readonly DispatcherQueueUiDispatcher _dispatcher;
    private readonly LanguageModeController _languageModes;
    private readonly DocumentWorkflow _documents;
    private readonly SettingsWorkflow _settings;
    private IReadOnlyList<TextEncoding> _encodings = TextEncoding.GetOffered([]);
    private readonly LatestUiWork<ExternalToolEvaluationInput, Dictionary<ExternalToolSettings, ExternalToolMenuState>> _toolUpdates;
    private readonly ExternalToolAvailabilityCache _toolCache;
    private readonly PowerShellWarmPool _powerShellWarmPool = new();
    private IReadOnlyDictionary<ExternalToolSettings, PreparedExternalTool>? _warmPoolTools;
    private bool _hasPowerShellTool;
    private readonly EditorCommandController _editorCommands;
    private readonly FindReplaceController _findReplace;
    private readonly DocumentStatusPresenter _status;
    private readonly IFilePathActions _filePathActions;
    private readonly Func<string, Task> _openFileInNewWindow;
    private readonly WinUiAboutDialog _aboutDialog;
    private readonly WinUiExternalToolDialog _externalToolDialog;
    private readonly Action _refreshWindowMenus;
    private readonly Action<string> _recordRecentFile;
    private readonly Action<bool> _recordWordWrap;
    private readonly Action<bool> _recordStatusBarVisible;
    private readonly DocumentBackupTracker _backups;
    private readonly DocumentDiagnostics _diagnostics = new();
    private readonly LanguageServerController? _languageServer;
    private readonly Func<LanguageServerLog, Task>? _openLanguageServerLog;
    private readonly Func<string, LineColumn, Task>? _openFileAt;
    private (IReadOnlyList<string> Completion, IReadOnlyList<string> SignatureHelp) _languageServerTriggers = ([], []);
    private DocumentSessionState _previousState;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _backupTimer;
    private int _runningExternalToolCount;
    private bool _disposed;

    public MainWindowRuntime(
        MainWindow window,
        MainWindowViewModel viewModel,
        Func<Task> createNewWindow,
        Func<string, Task> openFileInNewWindow,
        Func<string, string?, Task> openTextInNewWindow,
        Action refreshWindowMenus,
        IFilePathActions filePathActions,
        Action<string> recordRecentFile,
        Action<bool> recordWordWrap,
        Action<bool> recordStatusBarVisible,
        DocumentBackupStore backups,
        DocumentSession? session = null,
        Document? document = null,
        Func<string, Task>? openFileRequest = null,
        Func<string?, Task<IExternalToolDocument>>? openStreamedTextInNewWindow = null,
        Func<ExternalToolProposal, Task>? openProposal = null,
        LanguageServerRegistry? languageServers = null,
        Func<LanguageServerLog, Task>? openLanguageServerLog = null,
        Func<string, LineColumn, Task>? openFileAt = null)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _view = new MainWindow.ViewBoundary(window);
        _window.SetDiagnosticsProvider(new DocumentDiagnosticsProvider(_diagnostics));
        _window.SetEncodingMenus(_encodings);
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _refreshWindowMenus = refreshWindowMenus ?? throw new ArgumentNullException(nameof(refreshWindowMenus));
        _filePathActions = filePathActions ?? throw new ArgumentNullException(nameof(filePathActions));
        _openFileInNewWindow = openFileInNewWindow ?? throw new ArgumentNullException(nameof(openFileInNewWindow));
        _recordRecentFile = recordRecentFile ?? throw new ArgumentNullException(nameof(recordRecentFile));
        _recordWordWrap = recordWordWrap ?? throw new ArgumentNullException(nameof(recordWordWrap));
        _recordStatusBarVisible = recordStatusBarVisible ?? throw new ArgumentNullException(nameof(recordStatusBarVisible));
        _session = session ?? new DocumentSession();
        _openLanguageServerLog = openLanguageServerLog;
        _openFileAt = openFileAt;
        if (document is not null)
        {
            _view.SetDocument(document);
        }
        _prompt = new WinUiUserPrompt(
            () => _view.XamlRoot,
            _view.PromptInlineChatAsync);
        _dispatcher = new DispatcherQueueUiDispatcher(_view.DispatcherQueue);
        var files = new TextFileStore();
        var documents = new DocumentController(_view, _session, files, _prompt);
        _languageModes = new LanguageModeController(
            _view,
            _view,
            () => _session.State.FilePath,
            OpenDefinitionAsync,
            ShowFileInExplorerAsync);
        _languageModes.Initialize();
        if (_session.State.FilePath is { } existingPath)
        {
            _languageModes.DocumentOpened(existingPath);
        }

        var externalTools = new ExternalToolController(
            _view,
            documents,
            files,
            _prompt,
            openTextInNewWindow,
            () => _languageModes.CurrentModeId,
            _powerShellWarmPool,
            () => _languageModes.CurrentModeFileExtensions,
            _dispatcher,
            openStreamedTextInNewWindow,
            _diagnostics,
            openProposal,
            () => _languageModes.CurrentModeWorkspacePatterns);

        _documents = new DocumentWorkflow(
            _view,
            documents,
            externalTools,
            new NativeFileDialogService(_view.WindowHandle),
            new DefaultFileChangeMonitorFactory(),
            _dispatcher,
            _prompt,
            _languageModes.GetFileDialogFilters,
            () => _languageModes.CurrentModeId,
            createNewWindow,
            openFileInNewWindow,
            openFileRequest: openFileRequest);
        _settings = new SettingsWorkflow(
            SettingsService.Shared,
            _languageModes,
            _view,
            _dispatcher,
            _prompt,
            new WinUiSettingsFolderOpener(),
            () => _session.State.FilePath,
            RunConfiguredExternalToolAsync,
            GetExternalToolMenuState,
            OpenDefinitionAsync,
            ShowFileInExplorerAsync,
            ApplySettings,
            RefreshExternalToolsMenu);
        _toolCache = new(watches: SharedFileWatchRegistry.Shared, invalidated: RefreshExternalToolsMenu);
        _toolUpdates = new(_dispatcher,
            CaptureExternalToolInput,
            (input, isCurrent) => input.Evaluate(isCurrent, _toolCache),
            states => _settings.ApplyExternalToolStates(states),
            exception => ErrorReporter.LogException("External tool availability", exception));
        _editorCommands = new EditorCommandController(_view, _viewModel);
        _viewModel.TabDisplaySize = _view.TabDisplaySize;
        _viewModel.IndentSize = _view.IndentSize;
        _viewModel.IndentationInputMode = _view.IndentationInputMode;
        _status = new DocumentStatusPresenter(
            _view,
            _session,
            _viewModel,
            _viewModel,
            () => _languageModes.CurrentModeDisplayName,
            () => _languageModes.CurrentModeWorkspacePatterns);
        _findReplace = new FindReplaceController(
            _view,
            _viewModel,
            _view,
            RefreshDocumentView,
            ObserveTextChanged);
        _aboutDialog = new WinUiAboutDialog(() => _view.XamlRoot);
        _externalToolDialog = new WinUiExternalToolDialog(() => _view.XamlRoot);

        _backups = new DocumentBackupTracker(backups, _session, () => _view.Text);
        _backupTimer = _view.DispatcherQueue.CreateTimer();
        _backupTimer.Interval = BackupDelay;
        _backupTimer.IsRepeating = false;
        _backupTimer.OnTick((_, _) => _backups.Flush());

        if (languageServers is not null)
        {
            _languageServer = new LanguageServerController(
                _view,
                () => _session.State,
                () => _languageModes.CurrentModeId,
                () => _languageModes.CurrentModeLanguageServer,
                () => _languageModes.CurrentModeWorkspacePatterns,
                languageServers,
                _diagnostics,
                _dispatcher);
            _window.SetLanguageServerProviders(_languageServer);
            _languageServer.Changed += LanguageServer_Changed;
        }

        _documents.Changed += Documents_Changed;
        _view.Edited += (_, change) => _diagnostics.Apply(change);
        _diagnostics.Changed += Diagnostics_Changed;
        _languageModes.Changed += LanguageModes_Changed;
        _session.StateChanged += Session_StateChanged;
        _previousState = _session.State;
        RefreshDocumentView();
        _languageServer?.Update();
    }

    public bool IsFindPanelVisible => _viewModel.IsFindPanelVisible;

    public bool IsFindBoxFocused => _view.IsFindBoxFocused;

    public bool IsDirty => _documents.IsDirty;

    internal DocumentSession Session => _session;

    internal bool IsEmptyDocument => _view.Snapshot.Length == 0;

    internal void AllowCommandLineClose()
    {
        _documents.AllowUntitledCloseWithoutPrompt();
        _backupTimer.Stop();
        _backups.Disable();
    }

    /// <summary>How long editing pauses before unsaved changes are backed up.</summary>
    private static readonly TimeSpan BackupDelay = TimeSpan.FromSeconds(1);

    /// <summary>Whether closing can keep this document's unsaved changes as a backup.</summary>
    internal bool CanKeepBackup => _backups.IsEnabled;

    internal void KeepBackup()
    {
        _backupTimer.Stop();
        _backups.Flush();
    }

    internal void DiscardBackup()
    {
        _backupTimer.Stop();
        _backups.Discard();
    }

    /// <summary>
    /// Opens a backed-up document. A document with a file reopens that file
    /// and applies the unsaved text as an edit, so it is dirty against what is
    /// on disk now and undo returns to the file. A missing file restores the
    /// text as an untitled document.
    /// </summary>
    internal async Task RestoreBackupAsync(DocumentBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        _session.BackupId = backup.Id;
        if (backup.FilePath is { } path && File.Exists(path))
        {
            await _documents.OpenStartupDocumentAsync(path);
            _view.Replace(new TextRange(0, _view.Snapshot.Length), backup.Text);
        }
        else
        {
            await _documents.OpenStartupTextAsync(backup.Text);
        }

        ObserveTextChanged();
        _backups.Flush();
    }

    /// <summary>
    /// Captures the document as it stands for a command line that asked for
    /// output when its window closes.
    /// </summary>
    internal CommandLineDocumentOutput CaptureCommandLineOutput()
    {
        var snapshot = EditorBufferSnapshot.Capture(_view);
        return new CommandLineDocumentOutput(
            snapshot.Text,
            snapshot.SelectedText,
            _session.State.FilePath,
            IsDirty);
    }

    internal Document CreateDocumentView() => _view.Document.CreateView();

    internal void EnsureFileWatcher() => _documents.EnsureFileWatcher();

    internal bool IsFileWatcherActive => _documents.IsFileWatcherActive;

    internal string DocumentName => _documents.CurrentDocumentName;

    public Task InitializeSettingsAsync() => _settings.InitializeAsync();

    private void ApplySettings(AzunoteSettings settings)
    {
        _powerShellWarmPool.Configure(
            settings.Tools.PowerShellWarmProcesses,
            settings.Tools.PowerShellWarmIdleProcesses);
        _view.SetDiagnosticLogging(settings.Debug.Logging);
        _view.SetFontFamily(settings.FontFamily);
        _view.SetFontSize(settings.FontSize);
        _window.SetWindowSnappingEnabled(settings.WindowSnapping);
        // The menus are rebuilt only when the list changes, so an open menu
        // keeps its items when the settings are read again.
        var encodings = TextEncoding.GetOffered(settings.Encodings);
        if (!encodings.SequenceEqual(_encodings))
        {
            _encodings = encodings;
            _window.SetEncodingMenus(encodings);
        }
    }

    public Task OpenStartupDocumentAsync(
        string path,
        int? line = null,
        int? column = null) =>
        _documents.OpenStartupDocumentAsync(path, line, column);

    /// <summary>
    /// The document streamed external-tool output is appended to when this
    /// window was opened to receive it.
    /// </summary>
    internal IExternalToolDocument CreateStreamedDocument() =>
        new EditorStreamedDocument(_view, _session);

    public Task OpenStartupTextAsync(
        string text,
        int? line = null,
        int? column = null) =>
        _documents.OpenStartupTextAsync(text, line, column);

    public async Task<ExternalToolResult> RunExternalToolAsync(
        ExternalToolDefinition definition,
        string? promptTitle = null,
        CancellationToken cancellationToken = default)
    {
        UpdateRunningExternalToolCount(1);
        try
        {
            return await _documents.RunExternalToolAsync(
                definition,
                promptTitle,
                cancellationToken);
        }
        finally
        {
            UpdateRunningExternalToolCount(-1);
        }
    }

    private void UpdateRunningExternalToolCount(int delta) =>
        _viewModel.RunningExternalToolCount =
            Interlocked.Add(ref _runningExternalToolCount, delta);

    public Task OpenFileAsync() => _documents.OpenFileAsync();

    public Task OpenRecentFileAsync(string path) => _documents.OpenRecentFileAsync(path);

    public Task OpenDefinitionAsync(string path) => OpenRecentFileAsync(path);

    public Task NewDocumentAsync() => _documents.NewDocumentAsync();

    public Task<bool> SaveAsync() => _documents.SaveAsync();

    public Task<bool> SaveAsAsync() => _documents.SaveAsAsync();

    public Task<bool> TryConfirmCloseAsync() => _documents.TryConfirmCloseAsync();

    public Task OpenPreferencesAsync() => _settings.OpenPreferencesAsync();

    public Task ShowExternalToolDialogAsync() => RunExternalToolDialogAsync();

    public Task ShowAboutAsync() => ShowAboutDialogAsync();

    public Task ViewLicenseAsync() =>
        OpenRecentFileAsync(
            Path.Combine(ApplicationLocation.DistributionDirectory, "LICENSE"));

    public Task ShowThirdPartyNoticesAsync() =>
        OpenRecentFileAsync(
            Path.Combine(ApplicationLocation.DistributionDirectory, "THIRD-PARTY-NOTICES.md"));

    public Task ShowCommandLineHelpAsync() => _prompt.ShowErrorAsync(
        "Azunote command line",
        AzunoteCommandLine.Usage);

    public Task ShowStartupErrorAsync(string title, string message) =>
        _prompt.ShowErrorAsync(title, message);

    public void Undo() => _editorCommands.Undo();

    public void Redo() => _editorCommands.Redo();

    public void Cut() => _editorCommands.Cut();

    public void Copy() => _editorCommands.Copy();

    public void Paste() => _editorCommands.Paste();

    public void SelectAll() => _editorCommands.SelectAll();

    public void MoveToMatchingBracket() => _editorCommands.MoveToMatchingBracket();

    public void MoveLines(bool down) => _editorCommands.MoveLines(down);

    public void DuplicateLines(bool down) => _editorCommands.DuplicateLines(down);

    public void DeleteLines() => _editorCommands.DeleteLines();

    public void AddNextOccurrence() => _editorCommands.AddNextOccurrence();

    public void ToggleComment()
    {
        var (line, block) = _languageModes.CurrentModeComments;
        _editorCommands.ToggleComment(line, block);
    }

    public void ToggleWordWrap()
    {
        _recordWordWrap(_editorCommands.ToggleWordWrap());
    }

    public void ApplyViewState(AzunoteState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _editorCommands.SetWordWrap(state.WordWrap);
        _editorCommands.SetStatusBarVisible(state.StatusBarVisible);
    }

    public void SetTabDisplaySize(int size)
    {
        _editorCommands.SetTabDisplaySize(size);
        _status.Refresh();
    }

    public void SetIndentSize(int? size)
    {
        _editorCommands.SetIndentSize(size);
        _status.Refresh();
    }

    public void SetIndentationInputMode(IndentationInputMode mode)
    {
        _editorCommands.SetIndentationInputMode(mode);
        _status.Refresh();
    }

    public void ShowIndentationSizeMenu() => _window.ShowIndentationSizeMenu();

    public void ShowEncodingMenu() =>
        _window.ShowEncodingMenu(
            _encodings,
            _session.State.Encoding,
            canReopen: _session.State.FilePath is not null,
            canSave: !_session.State.IsReadOnly,
            ReopenWithEncoding,
            SaveWithEncoding);

    public void ShowLineEndingMenu() => _window.ShowLineEndingMenu();

    public void ReopenWithEncoding(TextEncoding encoding) =>
        _ = _documents.ReopenWithEncodingAsync(encoding);

    public void SaveWithEncoding(TextEncoding encoding) =>
        _ = _documents.SaveWithEncodingAsync(encoding);

    public void ShowEncodingPicker(bool reopen) =>
        _window.ShowEncodingPicker(
            _session.State.Encoding,
            reopen ? "Reopen with encoding" : "Save with encoding",
            reopen ? ReopenWithEncoding : SaveWithEncoding);

    public void ChangeLineEnding(LineEndingKind lineEnding) =>
        _documents.ChangeLineEnding(lineEnding);

    public void ShowFilePathMenu() => _window.ShowFilePathMenu();

    public void CopyFilePath() =>
        _filePathActions.CopyFilePath(_session.State.FilePath ?? "Untitled");

    public async Task ShowFileInExplorerAsync()
    {
        if (_session.State.FilePath is not { } path)
        {
            return;
        }

        await ShowFileInExplorerAsync(path);
    }

    public async Task ShowFileInExplorerAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (Path.GetDirectoryName(fullPath) is not { } directory)
            {
                return;
            }

            var explorer = _settings.Current.Explorer ?? new ShellCommandSettings();
            var context = CreateExternalToolContext(filePathOverride: fullPath);
            var invocation = ResolveShellCommand(
                explorer,
                "explorer",
                context,
                directory);
            await _filePathActions.OpenExplorerAsync(
                invocation.Command,
                invocation.Arguments,
                invocation.WorkingDirectory);
        }
        catch (Exception exception)
        {
            await _prompt.ShowErrorAsync("Could not show file in Explorer", exception.Message);
        }
    }

    /// <summary>
    /// Opens a link the editor reported. A URL goes to the Windows default
    /// handler; a relative Markdown destination is resolved against the folder
    /// of the current document and, when the file exists, opened in Azunote if
    /// it is one of its language modes and by Windows otherwise. A link that
    /// resolves to nothing is left alone: the text stays selectable.
    /// </summary>
    public async Task OpenLinkAsync(string text)
    {
        var target = DocumentLinks.Resolve(
            text,
            _session.State.FilePath,
            _languageModes.IsEditableDocument);
        try
        {
            switch (target.Action)
            {
                case DocumentLinkAction.OpenUri:
                    await _filePathActions.OpenWithDefaultApplicationAsync(
                        target.Uri!.AbsoluteUri);
                    break;
                case DocumentLinkAction.OpenInEditor:
                    await _openFileInNewWindow(target.Path!);
                    break;
                case DocumentLinkAction.OpenWithShell:
                    await _filePathActions.OpenWithDefaultApplicationAsync(target.Path!);
                    break;
            }
        }
        catch (Exception exception)
        {
            await _prompt.ShowErrorAsync("Could not open link", exception.Message);
        }
    }

    public async Task OpenFolderInTerminalAsync()
    {
        if (_session.State.FilePath is not { } path
            || Path.GetDirectoryName(path) is not { } directory)
        {
            return;
        }

        try
        {
            var terminal = _settings.Current.Terminal ?? new ShellCommandSettings();
            var context = CreateExternalToolContext();
            var invocation = ResolveShellCommand(terminal, "terminal", context, directory);
            await _filePathActions.OpenTerminalAsync(
                invocation.Command,
                invocation.Arguments,
                invocation.WorkingDirectory);
        }
        catch (Exception exception)
        {
            await _prompt.ShowErrorAsync("Could not open folder in Terminal", exception.Message);
        }
    }

    /// <summary>Turns the document's language server on or off for its workspace folder.</summary>
    public void ToggleLanguageServer() => _languageServer?.Toggle();

    public void RestartLanguageServer() => _languageServer?.Restart();

    public async Task FormatDocumentAsync()
    {
        if (_languageServer is null || _session.State.IsReadOnly)
        {
            return;
        }

        try
        {
            await _languageServer.FormatAsync();
        }
        catch (Exception exception) when (exception is IOException or JsonRpcException or ObjectDisposedException)
        {
            await _prompt.ShowErrorAsync("Could not format document", exception.Message);
        }
    }

    /// <summary>
    /// Goes to where the language server says the name at
    /// <paramref name="position"/>, or else at the caret, is defined: in the
    /// window that has its file, or in a new one. When the server lists more
    /// than one place, they are listed in the command palette to choose from.
    /// </summary>
    public Task GoToDefinitionAsync(int? position = null) => GoToLocationsAsync(
        _languageServer is { CanGoToDefinition: true } server ? server.FindDefinitionAsync : null,
        position,
        "Could not go to definition",
        "definitions");

    /// <summary>Goes to where the type of the name is defined, as <see cref="GoToDefinitionAsync"/> does.</summary>
    public Task GoToTypeDefinitionAsync(int? position = null) => GoToLocationsAsync(
        _languageServer is { CanGoToTypeDefinition: true } server ? server.FindTypeDefinitionAsync : null,
        position,
        "Could not go to type definition",
        "type definitions");

    /// <summary>Goes to where the name is implemented, as <see cref="GoToDefinitionAsync"/> does.</summary>
    public Task GoToImplementationAsync(int? position = null) => GoToLocationsAsync(
        _languageServer is { CanGoToImplementation: true } server ? server.FindImplementationAsync : null,
        position,
        "Could not go to implementation",
        "implementations");

    private async Task GoToLocationsAsync(
        Func<int, Task<IReadOnlyList<(string Path, LineColumn Position)>>>? find,
        int? position,
        string failureTitle,
        string pluralNoun)
    {
        if (find is null || _openFileAt is null)
        {
            return;
        }

        IReadOnlyList<(string Path, LineColumn Position)> locations;
        try
        {
            locations = await find(position ?? _view.Selection.Active);
        }
        catch (Exception exception) when (exception is IOException or JsonRpcException or ObjectDisposedException)
        {
            await _prompt.ShowErrorAsync(failureTitle, exception.Message);
            return;
        }

        if (locations.Count == 1)
        {
            await _openFileAt(locations[0].Path, locations[0].Position);
        }
        else if (locations.Count > 1)
        {
            ShowLocations(locations, $"{locations.Count} {pluralNoun}");
        }
    }

    /// <summary>
    /// Lists in the command palette where the language server says the name
    /// at <paramref name="position"/>, or else at the caret, is used, to go
    /// to one.
    /// </summary>
    public async Task FindReferencesAsync(int? position = null)
    {
        if (_languageServer is null || _openFileAt is null || !_languageServer.CanFindReferences)
        {
            return;
        }

        IReadOnlyList<(string Path, LineColumn Position)> references;
        try
        {
            references = await _languageServer.FindReferencesAsync(position ?? _view.Selection.Active);
        }
        catch (Exception exception) when (exception is IOException or JsonRpcException or ObjectDisposedException)
        {
            await _prompt.ShowErrorAsync("Could not find references", exception.Message);
            return;
        }

        ShowLocations(
            references,
            references.Count switch
            {
                0 => "No references",
                1 => "1 reference",
                var count => $"{count} references"
            });
    }

    /// <summary>
    /// Lists <paramref name="locations"/> in the command palette to go to
    /// one. Each shows its line as it is in this document, or else as the
    /// file on disk has it.
    /// </summary>
    private void ShowLocations(IReadOnlyList<(string Path, LineColumn Position)> locations, string placeholder)
    {
        var snapshot = _view.Snapshot;
        var filePath = _session.State.FilePath;
        var fileLines = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        string GetLineText(string path, int line)
        {
            if (string.Equals(path, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return line < snapshot.Lines.LineCount ? snapshot.GetText(snapshot.Lines.GetLineRange(line)) : string.Empty;
            }

            if (!fileLines.TryGetValue(path, out var lines))
            {
                try
                {
                    lines = File.ReadAllLines(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    lines = [];
                }

                fileLines[path] = lines;
            }

            return line < lines.Length ? lines[line] : string.Empty;
        }

        _window.ShowPalettePicker(
            placeholder,
            [
                .. locations.Select(location => new CommandPaletteItem(
                    GetLineText(location.Path, location.Position.Line).Trim(),
                    $"{GetWorkspacePath(location.Path)} · Ln {location.Position.Line + 1}, Col {location.Position.Column + 1}",
                    Shortcut: null,
                    IsEnabled: true,
                    IsChecked: false,
                    () => _ = OpenFileAtAsync(location.Path, location.Position)))
            ]);
    }

    /// <summary><paramref name="path"/> from the language server's workspace folder, or whole outside one.</summary>
    internal string GetWorkspacePath(string path) =>
        _languageServer?.WorkspaceFolder is { Length: > 0 } workspaceFolder
            ? Path.GetRelativePath(workspaceFolder, path)
            : path;

    /// <summary>Goes to <paramref name="position"/> of <paramref name="path"/> in the window that has it, or in a new one.</summary>
    internal Task OpenFileAtAsync(string path, LineColumn position) =>
        _openFileAt?.Invoke(path, position) ?? Task.CompletedTask;

    /// <summary>The symbols the language server finds in its workspace, none when it cannot answer.</summary>
    public async Task<IReadOnlyList<LanguageServerWorkspaceSymbol>> ListWorkspaceSymbolsAsync(
        string query,
        CancellationToken cancellationToken)
    {
        if (_languageServer is null)
        {
            return [];
        }

        try
        {
            return await _languageServer.ListWorkspaceSymbolsAsync(query, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or JsonRpcException or ObjectDisposedException or OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>The symbols the language server lists in the document, none when it cannot answer.</summary>
    public async Task<IReadOnlyList<LanguageServerSymbol>> ListSymbolsAsync()
    {
        if (_languageServer is null)
        {
            return [];
        }

        try
        {
            return await _languageServer.ListSymbolsAsync();
        }
        catch (Exception exception) when (exception is IOException or JsonRpcException or ObjectDisposedException)
        {
            return [];
        }
    }

    /// <summary>Puts the caret at <paramref name="position"/>, and the view around it.</summary>
    public void GoToPosition(LineColumn position)
    {
        _view.SetPosition(position);
        _view.Focus();
    }

    public Task ShowLanguageServerLogAsync() =>
        _languageServer?.Log is { } log && _openLanguageServerLog is not null
            ? _openLanguageServerLog(log)
            : Task.CompletedTask;

    public void ToggleStatusBar()
    {
        _recordStatusBarVisible(_editorCommands.ToggleStatusBar());
    }

    public void ToggleAlwaysOnTop() => _window.ToggleAlwaysOnTop();

    public void ShowCompletion() => _editorCommands.ShowCompletion();

    public void ShowParameterHints() => _editorCommands.ShowParameterHints();

    public void ShowSymbolPalette() => _window.ShowSymbolPalette();

    /// <summary>Lets the language server highlight the uses of the name the caret rests on.</summary>
    public void ObserveSelectionChanged() => _languageServer?.SelectionChanged();

    public void ShowWorkspaceSymbolPalette() => _window.ShowWorkspaceSymbolPalette();

    public void ShowGoToLine() => _window.ShowGoToLinePalette();

    /// <summary>The caret's one-based line and column.</summary>
    public (int Line, int Column) CaretLineColumn
    {
        get
        {
            var snapshot = _view.Snapshot;
            var position = snapshot.Lines.GetLineColumn(Math.Clamp(_view.CaretPosition, 0, snapshot.Length));
            return (position.Line + 1, position.Column + 1);
        }
    }

    /// <summary>Puts the caret at <paramref name="target"/>, or the nearest place the document has.</summary>
    public void GoToLine(GoToLineTarget target) =>
        GoToPosition(GoToLineService.Resolve(_view.Snapshot, target));

    public void ShowFindPanel(bool replace) => _findReplace.Show(replace && !_session.State.IsReadOnly);

    public void ToggleFindReplaceMode()
    {
        if (!_session.State.IsReadOnly) _findReplace.ToggleMode();
    }

    public void CloseFindPanel() => _findReplace.Close();

    public void OnFindTextChanged() => _findReplace.OnFindTextChanged();

    public void OnFindOptionsChanged() => _findReplace.OnFindOptionsChanged();

    public void FindNext() => _findReplace.FindNext();

    public void FindPrevious() => _findReplace.FindPrevious();

    public void ReplaceCurrent()
    {
        if (!_session.State.IsReadOnly) _findReplace.ReplaceCurrent();
    }

    public void ReplaceAll()
    {
        if (!_session.State.IsReadOnly) _findReplace.ReplaceAll();
    }

    public void ObserveTextChanged()
    {
        using var measurement = ShellPerformance.Measure("text.changed");
        var previousState = _session.State;
        _documents.ObserveTextChanged();
        if (_backups.IsEnabled)
        {
            _backupTimer.Stop();
            _backupTimer.Start();
        }

        // StateChanged already refreshed the view when dirty/file state changed.
        if (previousState == _session.State)
        {
            _status.Refresh();
        }
    }

    /// <summary>Makes the document read-only text with nothing to save.</summary>
    internal void MarkReadOnly() => _session.MarkReadOnly(_view.Text);

    /// <summary>
    /// Adds text to the end of a read-only document. A caret at the end stays
    /// there, so the document follows what is added.
    /// </summary>
    internal void AppendReadOnlyText(string text)
    {
        var end = _view.Text.Length;
        var follows = _view.Selection.IsEmpty && _view.Selection.Active == end;
        // The editor ignores edits while it is read-only.
        _view.SetReadOnly(false);
        _view.Replace(new TextRange(end, 0), text);
        _view.SetReadOnly(true);
        _session.MarkReadOnly(_view.Text);
        if (follows)
        {
            _view.SetSelection(TextSelection.Caret(_view.Text.Length));
            _view.ScrollSelectionIntoView();
        }
    }

    /// <summary>Replaces the text of a read-only document, keeping the selection where it can.</summary>
    internal void ReplaceReadOnlyText(string text)
    {
        var selection = _view.Selection;
        _view.SetText(text);
        _session.MarkReadOnly(text);
        _view.SetSelection(new TextSelection(
            Math.Min(selection.Anchor, text.Length),
            Math.Min(selection.Active, text.Length)));
    }

    /// <summary>Shows the document in a language mode, if one has this id.</summary>
    internal void SelectLanguageMode(string id) => _languageModes.SelectManually(id);

    internal string CurrentLanguageModeId => _languageModes.CurrentModeId;

    public void RefreshStatus()
    {
        _status.Refresh();
        RefreshProblems();
    }

    /// <summary>Selects the next or previous problem, wrapping around the document.</summary>
    public void GoToProblem(bool next)
    {
        var position = _view.Selection.Start;
        if ((next ? _diagnostics.Next(position) : _diagnostics.Previous(position)) is { } problem)
        {
            _view.Select(problem.Range);
            _view.ScrollSelectionIntoView();
        }
    }

    /// <summary>Lists the problems in the command palette to go to one.</summary>
    public void ShowProblems()
    {
        var lines = _view.Snapshot.Lines;
        _window.ShowPalettePicker(
            _diagnostics.Items.Count == 0 ? "No problems" : "Go to a problem",
            [
                .. _diagnostics.Items.Select(problem =>
                {
                    var position = lines.GetLineColumn(problem.Range.Start);
                    return new CommandPaletteItem(
                        problem.Message,
                        $"{problem.Severity} · {problem.Source} · Ln {position.Line + 1}, Col {position.Column + 1}",
                        Shortcut: null,
                        IsEnabled: true,
                        IsChecked: false,
                        () =>
                        {
                            _view.Select(problem.Range);
                            _view.ScrollSelectionIntoView();
                        });
                })
            ]);
    }

    private void Diagnostics_Changed(object? sender, EventArgs args)
    {
        _view.RefreshProviders();
        RefreshProblems();
    }

    private void RefreshProblems() =>
        _viewModel.SetProblems(
            _diagnostics.Count(DiagnosticSeverity.Error),
            _diagnostics.Count(DiagnosticSeverity.Warning),
            _diagnostics.Count(DiagnosticSeverity.Information),
            _diagnostics.At(_view.CaretPosition).FirstOrDefault()?.Message);

    public void RefreshExternalToolsMenu()
    {
        UpdatePowerShellWarmPool();
        _toolUpdates?.Request();
    }

    public void RefreshExternalToolsMenuNow()
    {
        if (_disposed)
        {
            return;
        }

        _toolUpdates?.DiscardPending();
        UpdatePowerShellWarmPool();
        try
        {
            var states = CaptureExternalToolInput().Evaluate(() => true, _toolCache);
            _settings.ApplyExternalToolStates(states);
        }
        catch (Exception exception)
        {
            ErrorReporter.LogException("External tool availability", exception);
        }
    }

    private ExternalToolEvaluationInput CaptureExternalToolInput() =>
        new(_view.Snapshot, _view.Selection, _session.State,
            _languageModes.CurrentModeId, _languageModes.CurrentModeFileExtensions,
            _languageModes.CurrentModeWorkspacePatterns, _settings.PreparedTools);

    /// <summary>
    /// Keeps a PowerShell process waiting only while a `pwsh` tool is
    /// configured. This also runs whenever the tool menus are refreshed, so a
    /// process is warmed shortly before the menu is used. The definitions are
    /// only scanned when settings replace the prepared tools.
    /// </summary>
    private void UpdatePowerShellWarmPool()
    {
        if (_disposed || _settings is null)
        {
            return;
        }

        var tools = _settings.PreparedTools;
        if (!ReferenceEquals(tools, _warmPoolTools))
        {
            _warmPoolTools = tools;
            _hasPowerShellTool = tools.Values.Any(
                tool => tool.Definition.CommandMode == ExternalToolCommandMode.Pwsh);
        }

        if (_hasPowerShellTool)
        {
            _powerShellWarmPool.EnsureWarm();
        }
        else
        {
            _powerShellWarmPool.Cool();
        }
    }

    public void OpenDroppedFile(string path) => _documents.OpenDroppedFile(path);

    public void RenderRecentFiles(
        IReadOnlyList<string> paths,
        Action<string> removeRecentFile) =>
        _window.RenderRecentFiles(
            paths,
            OpenRecentFileAsync,
            _filePathActions.CopyFilePath,
            ShowFileInExplorerAsync,
            removeRecentFile);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_languageServer is not null)
        {
            _languageServer.Changed -= LanguageServer_Changed;
            _languageServer.Dispose();
        }

        _backupTimer.Stop();
        _backups.Dispose();
        _powerShellWarmPool.Dispose();
        _toolUpdates.Dispose();
        _ = DisposeToolCacheAsync();
        _session.StateChanged -= Session_StateChanged;
        _languageModes.Changed -= LanguageModes_Changed;
        _documents.Changed -= Documents_Changed;
        _documents.Dispose();
        _settings.Dispose();
    }

    private async Task RunExternalToolDialogAsync()
    {
        var definition = await _externalToolDialog.ShowAsync();
        if (definition is not null)
        {
            await RunExternalToolAsync(definition);
        }
    }

    private async Task RunConfiguredExternalToolAsync(
        ExternalToolSettings tool,
        string promptTitle)
    {
        try
        {
            var state = GetExternalToolMenuState(tool);
            if (!state.IsEnabled)
            {
                await _prompt.ShowErrorAsync(
                    "External tool is unavailable",
                    state.DisabledReason ?? "The external tool cannot run in the current context.");
                RefreshExternalToolsMenu();
                return;
            }

            await RunExternalToolAsync(
                tool.ToDefinition(), promptTitle: promptTitle);
        }
        catch (OperationCanceledException)
        {
            // The configured tool was canceled by the caller.
        }
        catch (Exception exception)
        {
            ErrorReporter.LogException($"External tool failed: {tool.Name}", exception);
        }
    }

    private async Task ShowAboutDialogAsync()
    {
        try
        {
            var readmePath = Path.Combine(ApplicationLocation.DistributionDirectory, "README.md");
            if (await _aboutDialog.ShowAsync(File.Exists(readmePath)))
            {
                await _openFileInNewWindow(readmePath);
            }
        }
        catch (Exception exception)
        {
            ErrorReporter.LogException("About dialog failure", exception);
        }
    }

    private async Task DisposeToolCacheAsync()
    {
        try { await _toolUpdates.Completion.ConfigureAwait(false); }
        finally { _toolCache.Dispose(); }
    }


    private void Documents_Changed(
        object? sender,
        DocumentWorkflowChangedEventArgs args)
    {
        if (args.Opened)
        {
            _diagnostics.Clear();
        }

        if (args.Opened && _documents.CurrentFilePath is { } path)
        {
            _recordRecentFile(path);
            _languageModes.DocumentOpened(path);
        }

        if (args.Opened)
        {
            _languageServer?.Reloaded();
        }

        _viewModel.TabDisplaySize = _view.TabDisplaySize;
        _viewModel.IndentSize = _view.IndentSize;
        _viewModel.IndentationInputMode = _view.IndentationInputMode;
        _status.Refresh(args.LineEnding);
        _status.RefreshTitle();
        _refreshWindowMenus();
    }

    private void LanguageModes_Changed(object? sender, EventArgs args)
    {
        _status.Refresh();
        _languageServer?.Update();
    }

    private void Session_StateChanged(object? sender, EventArgs args)
    {
        _documents.StopFileWatcherIfPathChanged();
        if (_session.State.FilePath is { } path)
        {
            _languageModes.SelectForPath(path);
        }

        RefreshDocumentView();
        var previous = _previousState;
        _previousState = _session.State;
        _languageServer?.Update();
        if (previous.IsDirty && !_session.State.IsDirty && previous.FilePath == _session.State.FilePath)
        {
            _languageServer?.Saved();
        }
    }

    private void LanguageServer_Changed(object? sender, EventArgs args)
    {
        _viewModel.SetLanguageServer(
            _languageServer!.Indicator,
            _languageServer.CanFormat,
            _languageServer.CanGoToDefinition,
            _languageServer.CanShowParameterHints,
            _languageServer.CanListSymbols,
            _languageServer.CanFindReferences,
            _languageServer.CanGoToTypeDefinition,
            _languageServer.CanGoToImplementation,
            _languageServer.CanListWorkspaceSymbols);
        _window.UpdateLanguageServerContextMenuItems();
        var triggers = (
            Completion: _languageServer.CompletionTriggerCharacters,
            SignatureHelp: _languageServer.SignatureHelpTriggerCharacters);
        if (!triggers.Completion.SequenceEqual(_languageServerTriggers.Completion)
            || !triggers.SignatureHelp.SequenceEqual(_languageServerTriggers.SignatureHelp))
        {
            _languageServerTriggers = triggers;
            _languageModes.Reapply();
        }
    }

    internal ExternalToolMenuState GetExternalToolMenuState(ExternalToolSettings tool)
    {
        if (!_settings.PreparedTools.ContainsKey(tool))
        {
            return new(false, false, "The tool definition has changed. Please reopen the menu.");
        }
        var context = CreateExternalToolContext(tool.DefinitionDirectory);
        var state = ExternalToolAvailability.Evaluate(tool, context);
        return _session.State.IsReadOnly
            ? state with { IsEnabled = false, DisabledReason = "The document is read-only." }
            : state;
    }

    private ExternalToolContext CreateExternalToolContext(
        string? toolDirectory = null,
        string? filePathOverride = null)
    {
        var editorSnapshot = EditorBufferSnapshot.Capture(_view);
        var state = _session.State;
        var filePath = filePathOverride ?? state.FilePath;
        return new ExternalToolContext(
            filePath,
            filePath,
            editorSnapshot.Text,
            editorSnapshot.SelectedText,
            editorSnapshot.Caret.Line + 1,
            editorSnapshot.Caret.Column + 1,
            _languageModes.CurrentModeId,
            toolDirectory,
            state.Encoding,
            state.LineEnding,
            state.IsDirty,
            editorSnapshot.SelectionStart,
            editorSnapshot.SelectionEnd,
            languageExtensions: _languageModes.CurrentModeFileExtensions,
            workspacePatterns: _languageModes.CurrentModeWorkspacePatterns);
    }

    private static ShellCommandInvocation ResolveShellCommand(
        ShellCommandSettings settings,
        string sectionName,
        ExternalToolContext context,
        string defaultWorkingDirectory)
    {
        settings.Validate(sectionName);
        var command = context.Expand(settings.Command);
        var arguments = context.Expand(settings.Arguments);
        var workingDirectory = string.IsNullOrWhiteSpace(settings.WorkingDirectory)
            ? defaultWorkingDirectory
            : context.Expand(settings.WorkingDirectory);
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            workingDirectory = defaultWorkingDirectory;
        }

        if (!Path.IsPathRooted(workingDirectory))
        {
            workingDirectory = Path.GetFullPath(workingDirectory, defaultWorkingDirectory);
        }

        return new ShellCommandInvocation(command, arguments, workingDirectory);
    }

    private sealed record ShellCommandInvocation(
        string Command,
        string[] Arguments,
        string WorkingDirectory);

    private void RefreshDocumentView()
    {
        _view.SetReadOnly(_session.State.IsReadOnly);
        _viewModel.IsReadOnly = _session.State.IsReadOnly;
        if (_session.State.IsReadOnly) _viewModel.IsReplaceMode = false;
        _status.Refresh();
        _status.RefreshTitle();
    }
}
