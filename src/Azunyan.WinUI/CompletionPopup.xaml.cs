using Azunyan.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace Azunyan.WinUI;

public sealed class CompletionAcceptedEventArgs : EventArgs
{
    public CompletionAcceptedEventArgs(
        CompletionResult result,
        CompletionItem item)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(item);
        Result = result;
        Item = item;
    }

    public CompletionResult Result { get; }

    public CompletionItem Item { get; }

    public TextRange ReplacementRange => Result.ReplacementRange;

    public bool Cancel { get; set; }
}

/// <summary>
/// Displays completion items independently from an editor document. The
/// consumer owns the provider and applies the accepted item's replacement
/// range to its input control.
/// </summary>
public sealed partial class CompletionPopup : UserControl
{
    private IReadOnlyList<CompletionItem>? _items;
    private CompletionResult? _result;
    private string _word = string.Empty;
    private AzunyanColorScheme _colorScheme = AzunyanColorScheme.Default;
    private bool _updatingItems;
    private readonly SolidColorBrush _labelForeground = new();
    private readonly SolidColorBrush _highlightForeground = new();
    private int _diagnosticRenderedFrames;
    private bool _tracingPresentation;

    internal Action<string>? DiagnosticSink { get; set; }

    public CompletionPopup()
    {
        InitializeComponent();
        PopupHost.Opened += (_, _) => DiagnosticSink?.Invoke("completion-popup-opened");
        PopupBorder.Loaded += (_, _) => DiagnosticSink?.Invoke("completion-popup-loaded");
        Unloaded += (_, _) => Hide();
        CompletionList.ItemClick += CompletionList_ItemClick;
        CompletionList.SelectionChanged += CompletionList_SelectionChanged;
        CompletionList.ContainerContentChanging += CompletionList_ContainerContentChanging;
        CompletionList.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(CompletionList_KeyDown),
            true);
        ApplyColorScheme();
    }

    public event EventHandler<CompletionAcceptedEventArgs>? Accepted;

    public bool IsOpen => PopupHost.IsOpen;

    public bool HasFocus => CompletionList.FocusState != FocusState.Unfocused;

    public AzunyanColorScheme ColorScheme
    {
        get => _colorScheme;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _colorScheme = value;
            ApplyColorScheme();
        }
    }

    /// <summary>
    /// Shows <paramref name="result"/> with the characters of each label that
    /// <paramref name="word"/>, the text typed so far, matches highlighted.
    /// </summary>
    public void Show(
        CompletionResult result,
        string word,
        double horizontalOffset,
        double verticalOffset,
        XamlRoot? xamlRoot = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (xamlRoot is null)
        {
            xamlRoot = XamlRoot;
        }

        if (xamlRoot is null)
        {
            return;
        }

        PopupHost.XamlRoot = xamlRoot;

        if (DiagnosticSink is not null)
        {
            PopupBorder.LayoutUpdated -= CompletionPopup_LayoutUpdated;
            PopupBorder.LayoutUpdated += CompletionPopup_LayoutUpdated;
            _diagnosticRenderedFrames = 0;
            CompositionTarget.Rendered -= CompletionPopup_Rendered;
            CompositionTarget.Rendered += CompletionPopup_Rendered;
            _tracingPresentation = true;
        }

        var updateItems = !ReferenceEquals(_result, result) || _word != word;
        if (updateItems)
        {
            _updatingItems = true;
            try
            {
                _items = result.Items;
                _result = result;
                _word = word;
                // Give the virtualizing panel data, so only realized rows build
                // TextBlocks and highlighted runs, even for a large result set.
                CompletionList.ItemsSource = null;
                CompletionList.ItemsSource = result.Items;
                CompletionList.SelectedIndex = result.Items.Count > 0 ? 0 : -1;
            }
            finally
            {
                _updatingItems = false;
            }
        }
        else if (CompletionList.SelectedIndex < 0 && result.Items.Count > 0)
        {
            CompletionList.SelectedIndex = 0;
        }

        UpdateDetails();
        PopupHost.HorizontalOffset = horizontalOffset;
        PopupHost.VerticalOffset = verticalOffset;
        PopupHost.IsOpen = result.Items.Count > 0;
        if (updateItems && CompletionList.SelectedItem is { } selectedItem)
        {
            CompletionList.ScrollIntoView(selectedItem);
        }
    }

    public void Hide()
    {
        if (_tracingPresentation)
        {
            PopupBorder.LayoutUpdated -= CompletionPopup_LayoutUpdated;
            CompositionTarget.Rendered -= CompletionPopup_Rendered;
            _tracingPresentation = false;
        }
        DiagnosticSink = null;
        PopupHost.IsOpen = false;
        CompletionList.ItemsSource = null;
        CompletionList.SelectedIndex = -1;
        _items = null;
        _result = null;
        CompletionDetailsBorder.Visibility = Visibility.Collapsed;
        CompletionDetailsTitle.Text = string.Empty;
        CompletionDetailsContent.Text = string.Empty;
    }

    public void MoveSelection(int direction)
    {
        var count = CompletionList.Items.Count;
        if (count == 0)
        {
            return;
        }

        var index = CompletionList.SelectedIndex < 0 ? 0 : CompletionList.SelectedIndex;
        CompletionList.SelectedIndex = (index + direction + count) % count;
    }

    public bool TryAcceptSelected()
    {
        var selectedIndex = CompletionList.SelectedIndex;
        if (_result is null
            || _items is null
            || selectedIndex < 0
            || selectedIndex >= _items.Count)
        {
            return false;
        }

        var args = new CompletionAcceptedEventArgs(
            _result,
            _items[selectedIndex]);
        Accepted?.Invoke(this, args);
        if (args.Cancel)
        {
            return false;
        }

        Hide();
        return true;
    }

    public bool HandleKeyDown(VirtualKey key, bool shiftDown)
    {
        if (!IsOpen)
        {
            return false;
        }

        switch (key)
        {
            case VirtualKey.Down:
                MoveSelection(1);
                return true;
            case VirtualKey.Up:
                MoveSelection(-1);
                return true;
            case VirtualKey.Enter:
            case VirtualKey.Tab when !shiftDown:
                return TryAcceptSelected();
            case VirtualKey.Escape:
                Hide();
                return true;
            default:
                return false;
        }
    }

    private static void AppendHighlightedLabel(
        Microsoft.UI.Xaml.Documents.InlineCollection inlines,
        Brush highlightForeground,
        string text,
        IReadOnlyList<int> positions)
    {
        var start = 0;
        while (start < text.Length)
        {
            var highlighted = positions.Contains(start);
            var end = start + 1;
            while (end < text.Length && positions.Contains(end) == highlighted)
            {
                end++;
            }

            var run = new Microsoft.UI.Xaml.Documents.Run { Text = text[start..end] };
            if (highlighted)
            {
                run.FontWeight = FontWeights.Bold;
                run.Foreground = highlightForeground;
            }

            inlines.Add(run);
            start = end;
        }
    }

    private void CompletionPopup_LayoutUpdated(object? sender, object args)
    {
        if (CompletionList.ContainerFromIndex(CompletionList.SelectedIndex) is FrameworkElement { ActualHeight: > 0 } row)
        {
            PopupBorder.LayoutUpdated -= CompletionPopup_LayoutUpdated;
            DiagnosticSink?.Invoke($"completion-popup-layout; rowHeight={row.ActualHeight:F3}; height={PopupBorder.ActualHeight:F3}");
        }
    }

    private void CompletionPopup_Rendered(object? sender, RenderedEventArgs args)
    {
        DiagnosticSink?.Invoke($"completion-popup-rendered; frame={++_diagnosticRenderedFrames}; frameMs={args.FrameDuration.TotalMilliseconds:F3}");
        if (_diagnosticRenderedFrames >= 2)
        {
            CompositionTarget.Rendered -= CompletionPopup_Rendered;
        }
    }

    private void CompletionLabel_DataContextChanged(
        FrameworkElement sender,
        DataContextChangedEventArgs args)
    {
        var label = (TextBlock)sender;
        label.Foreground = _labelForeground;
        label.Inlines.Clear();
        if (args.NewValue is CompletionItem item)
        {
            AppendHighlightedLabel(
                label.Inlines,
                _highlightForeground,
                item.Label,
                FuzzyMatch.MatchCompletion(_word, item.Label)?.Positions ?? []);
        }
    }

    private static void CompletionList_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            args.ItemContainer,
            !args.InRecycleQueue && args.Item is CompletionItem item ? item.Label : string.Empty);
    }

    private void CompletionList_ItemClick(object sender, ItemClickEventArgs args)
    {
        for (var index = 0; index < CompletionList.Items.Count; index++)
        {
            if (!ReferenceEquals(CompletionList.Items[index], args.ClickedItem))
            {
                continue;
            }

            CompletionList.SelectedIndex = index;
            TryAcceptSelected();
            return;
        }
    }

    private void CompletionList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        if (!_updatingItems && CompletionList.SelectedItem is { } selectedItem)
        {
            CompletionList.ScrollIntoView(selectedItem);
        }

        UpdateDetails();
    }

    private void CompletionList_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        var shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (HandleKeyDown(args.Key, shiftDown))
        {
            args.Handled = true;
        }
    }

    private void UpdateDetails()
    {
        var selectedIndex = CompletionList.SelectedIndex;
        if (_items is null
            || selectedIndex < 0
            || selectedIndex >= _items.Count)
        {
            CompletionDetailsBorder.Visibility = Visibility.Collapsed;
            CompletionDetailsTitle.Text = string.Empty;
            CompletionDetailsContent.Text = string.Empty;
            return;
        }

        var item = _items[selectedIndex];
        CompletionDetailsTitle.Text = item.Detail ?? string.Empty;
        CompletionDetailsTitle.Visibility = string.IsNullOrEmpty(item.Detail)
            ? Visibility.Collapsed
            : Visibility.Visible;
        CompletionDetailsContent.Text = item.Documentation ?? string.Empty;
        CompletionDetailsBorder.Visibility = string.IsNullOrEmpty(item.Detail)
            && string.IsNullOrEmpty(item.Documentation)
                ? Visibility.Collapsed
                : Visibility.Visible;
    }

    private void ApplyColorScheme()
    {
        _labelForeground.Color = _colorScheme.PopupForeground;
        _highlightForeground.Color = _colorScheme.PopupHighlightForeground;
        PopupBorder.Background = new SolidColorBrush(_colorScheme.PopupBackground);
        PopupBorder.BorderBrush = new SolidColorBrush(_colorScheme.PopupBorder);
        CompletionList.Foreground = new SolidColorBrush(_colorScheme.PopupForeground);
        CompletionDetailsBorder.Background = new SolidColorBrush(_colorScheme.PopupBackground);
        CompletionDetailsBorder.BorderBrush = new SolidColorBrush(_colorScheme.PopupBorder);
        CompletionDetailsTitle.Foreground = new SolidColorBrush(_colorScheme.PopupForeground);
        CompletionDetailsContent.Foreground = new SolidColorBrush(_colorScheme.PopupForeground);
    }
}
