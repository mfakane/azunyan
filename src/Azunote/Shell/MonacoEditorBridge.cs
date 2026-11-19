using System.Text.Json;
using System.Text.Json.Nodes;
using Azunyan.Core;
using Azunyan.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Azunote;

/// <summary>
/// Experimental Monaco surface over the existing document and shared undo history.
/// The collapsed Azunyan control retains the shell's command/provider adapters.
/// </summary>
internal sealed class MonacoEditorBridge : IDisposable
{
    private const string EditorUrl = "https://azunote-monaco.invalid/index.html";
    private readonly WebView2 _web;
    private readonly AzunyanEditorView _native;
    private readonly Action<string, string?> _command;
    private readonly Action _edited;
    private readonly Action _selectionChanged;
    private readonly Action<string> _failed;
    private Document? _document;
    private int _revision;
    private bool _receiving;
    private bool _ready;
    private bool _disposed;
    private string _language = "plain-text";
    private ElementTheme _theme;

    public MonacoEditorBridge(WebView2 web, AzunyanEditorView native,
        Action<string, string?> command, Action edited, Action selectionChanged, Action<string> failed)
    {
        _web = web;
        _native = native;
        _command = command;
        _edited = edited;
        _selectionChanged = selectionChanged;
        _failed = failed;
        _web.Loaded += Loaded;
        AttachDocument();
    }

    private async void Loaded(object sender, RoutedEventArgs args)
    {
        _web.Loaded -= Loaded;
        try
        {
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Azunote", "MonacoWebView2"), null);
            if (_disposed) return;
            await _web.EnsureCoreWebView2Async(environment);
            if (_disposed) return;
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.SetVirtualHostNameToFolderMapping("azunote-monaco.invalid",
                Path.Combine(AppContext.BaseDirectory, "Monaco"), CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += NavigationStarting;
            core.NewWindowRequested += NewWindowRequested;
            core.WebMessageReceived += MessageReceived;
            core.NavigationCompleted += NavigationCompleted;
            core.ProcessFailed += ProcessFailed;
            core.Navigate(EditorUrl);
        }
        catch (Exception exception)
        {
            if (!_disposed) Fail(exception.Message);
        }
    }

    private void NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args) =>
        args.Cancel = args.Uri != EditorUrl;

    private void NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args) =>
        args.Handled = true;

    private void NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess) Fail($"Monaco navigation failed: {args.WebErrorStatus}");
    }

    private void ProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args) =>
        Fail($"WebView2 process failed: {args.ProcessFailedKind}. Reopen this window to restart Monaco.");

    private void Fail(string message)
    {
        _ready = false;
        ErrorReporter.LogException("Monaco editor", new InvalidOperationException(message));
        _failed(message);
    }

    public void AttachDocument()
    {
        if (_document is not null)
        {
            _document.Changed -= Changed;
            _document.SelectionChanged -= SelectionChanged;
        }
        _document = _native.Document;
        _document.Changed += Changed;
        _document.SelectionChanged += SelectionChanged;
        _revision++;
        SendState();
    }

    private void MessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_disposed || args.Source != EditorUrl) return;
        try
        {
            using var json = JsonDocument.Parse(args.WebMessageAsJson);
            var m = json.RootElement;
            switch (m.GetProperty("type").GetString())
            {
                case "ready":
                    _ready = true;
                    SendState();
                    SendSettings();
                    _web.Focus(FocusState.Programmatic);
                    Action("focus");
                    break;
                case "edit":
                    if (_native.IsReadOnly || m.GetProperty("revision").GetInt32() != _revision)
                    {
                        SendState(conflict: true);
                        return;
                    }
                    var start = ReadPosition(m, "start");
                    var end = ReadPosition(m, "end");
                    var text = m.GetProperty("text").GetString() ?? "";
                    text = text.ReplaceLineEndings(PreferredLineEnding());
                    _receiving = true;
                    try { _document!.Replace(TextRange.FromBounds(start, end), text); }
                    finally { _receiving = false; }
                    _edited();
                    break;
                case "selection":
                    if (m.GetProperty("revision").GetInt32() != _revision) return;
                    _receiving = true;
                    try
                    {
                        _native.SetDocumentSelection(new TextSelection(
                            ReadPosition(m, "anchor"), ReadPosition(m, "active")));
                    }
                    finally { _receiving = false; }
                    _selectionChanged();
                    break;
                case "command":
                    _command(m.GetProperty("command").GetString()!, null);
                    break;
                case "recover":
                    _command("recover", m.GetProperty("text").GetString());
                    break;
                case "resync":
                    SendState(conflict: true);
                    break;
            }
        }
        catch (Exception exception)
        {
            ErrorReporter.LogException("Monaco message", exception);
            SendState(conflict: true);
        }
    }

    private void Changed(object? sender, DocumentChangedEventArgs args)
    {
        _revision++;
        if (_receiving) return;
        var message = SelectionMessage("change");
        var start = args.OldSnapshot.Lines.GetLineColumn(args.Change.OldRange.Start);
        var end = args.OldSnapshot.Lines.GetLineColumn(args.Change.OldRange.End);
        message["startLine"] = start.Line;
        message["startColumn"] = start.Column;
        message["endLine"] = end.Line;
        message["endColumn"] = end.Column;
        message["text"] = args.Change.NewText;
        Post(message);
    }

    private void SelectionChanged(object? sender, EventArgs args)
    {
        if (!_receiving) Post(SelectionMessage("selection"));
    }

    private int ReadPosition(JsonElement message, string prefix) =>
        _document!.Snapshot.Lines.GetPosition(new LineColumn(
            message.GetProperty(prefix + "Line").GetInt32(), message.GetProperty(prefix + "Column").GetInt32()));

    private string PreferredLineEnding()
    {
        var snapshot = _document!.Snapshot;
        if (snapshot.Lines.LineCount < 2) return Environment.NewLine;
        var end = snapshot.Lines.GetLineEnd(0);
        return snapshot.GetText(new TextRange(end, snapshot.Lines.GetLineStart(1) - end));
    }

    private JsonObject SelectionMessage(string type)
    {
        var snapshot = _document!.Snapshot;
        var anchor = snapshot.Lines.GetLineColumn(_document.Selection.Anchor);
        var active = snapshot.Lines.GetLineColumn(_document.Selection.Active);
        return new JsonObject
        {
            ["type"] = type, ["revision"] = _revision,
            ["anchorLine"] = anchor.Line, ["anchorColumn"] = anchor.Column,
            ["activeLine"] = active.Line, ["activeColumn"] = active.Column,
        };
    }

    private void SendState(bool conflict = false)
    {
        var message = SelectionMessage("state");
        message["text"] = _document!.Text;
        message["conflict"] = conflict;
        Post(message);
    }

    public void SetTheme(ElementTheme theme) { _theme = theme; SendSettings(); }
    public void SetLanguage(string id) { _language = id; SendSettings(); }
    public void SendSettings()
    {
        var indentation = TextEditorCommands.GetDocumentIndentationSettings(
            _native.Snapshot, _native.IndentSize, _native.TabDisplaySize, _native.IndentationInputMode);
        Post(new JsonObject
        {
            ["type"] = "settings", ["language"] = _language,
            ["theme"] = _theme == ElementTheme.Dark ? "vs-dark" : "vs",
            ["fontFamily"] = _native.FontFamily.Source, ["fontSize"] = _native.FontSize,
            ["wordWrap"] = _native.TextWrapping == TextWrapping.Wrap,
            ["readOnly"] = _native.IsReadOnly, ["tabSize"] = _native.TabDisplaySize,
            ["indentSize"] = indentation.Size,
            ["insertSpaces"] = indentation.Kind == IndentationKind.Spaces,
        });
    }

    public void Action(string action) => Post(new JsonObject { ["type"] = "action", ["action"] = action });

    private void Post(JsonObject message)
    {
        if (_ready && !_disposed) _web.CoreWebView2.PostWebMessageAsJson(message.ToJsonString());
    }

    public void Dispose()
    {
        _disposed = true;
        _web.Loaded -= Loaded;
        if (_document is not null)
        {
            _document.Changed -= Changed;
            _document.SelectionChanged -= SelectionChanged;
        }
        if (_web.CoreWebView2 is { } core)
        {
            core.NavigationStarting -= NavigationStarting;
            core.NewWindowRequested -= NewWindowRequested;
            core.WebMessageReceived -= MessageReceived;
            core.NavigationCompleted -= NavigationCompleted;
            core.ProcessFailed -= ProcessFailed;
        }
        _web.Close();
    }
}
