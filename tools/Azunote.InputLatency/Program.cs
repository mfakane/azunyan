using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Azunote.InputLatency;

internal static class Program
{
    private static readonly Random Random = new(64721);
    private static readonly List<object> Results = [];
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private const int PrefixLength = 32;
    private static string _output = "";

    [STAThread]
    private static async Task Main(string[] args)
    {
        if (args.Length < 4)
            throw new ArgumentException("variant executable documentCharacters outputDirectory [samples=40] [all|delete-pairs] [gdi|dxgi]");
        var variant = args[0];
        var executable = Path.GetFullPath(args[1]);
        var characters = int.Parse(args[2], CultureInfo.InvariantCulture);
        _output = Path.GetFullPath(args[3]);
        var samples = args.Length > 4 ? int.Parse(args[4], CultureInfo.InvariantCulture) : 40;
        var workload = args.Length > 5 ? args[5] : "all";
        var captureBackend = args.Length > 6 ? args[6] : "gdi";
        if (captureBackend is not ("gdi" or "dxgi")) throw new ArgumentException("Invalid capture backend.");
        if (samples <= 0 || workload is not ("all" or "delete-pairs")) throw new ArgumentException("Invalid sample count or workload.");
        Directory.CreateDirectory(_output);
        var documentPath = Path.Combine(_output, "document.txt");
        var text = new StringBuilder(new string(' ', PrefixLength) + "\r\n" + string.Concat(Enumerable.Repeat("\r\n", 32)));
        var line = 0;
        while (text.Length < characters)
            text.Append(CultureInfo.InvariantCulture, $"benchmarkAlpha{line++ % 200:D3} benchmarkBeta benchmarkGamma sample text for editor comparison.\r\n");
        File.WriteAllText(documentPath, text.ToString(), new UTF8Encoding(false));
        var appdata = Path.Combine(Path.GetDirectoryName(executable)!, "appdata");
        if (!File.Exists(Path.Combine(appdata, ".input-latency-owned")))
            throw new InvalidOperationException("Use a dedicated benchmark build with appdata/.input-latency-owned.");
        var backups = Path.Combine(appdata, "backups");
        if (Directory.Exists(backups)) foreach (var backup in Directory.EnumerateFiles(backups)) File.Delete(backup);
        var previousForeground = Native.GetForegroundWindow();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        start.ArgumentList.Add(documentPath);
        start.Environment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = $"--remote-debugging-port={port}";
        start.Environment["WEBVIEW2_USER_DATA_FOLDER"] = Path.Combine(_output, "webview-profile");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start benchmark app.");
        _ = Native.timeBeginPeriod(1);
        Cdp? cdp = null;
        nint window = 0;
        try
        {
            await Until(() => { process.Refresh(); window = process.MainWindowHandle; return window != 0; }, "main window");
            Native.MoveWindow(window, 60, 60, 1050, 760, true);
            Native.SetForegroundWindow(window);
            var root = AutomationElement.FromHandle(window);
            AutomationElement? editor = null;
            await Until(() =>
            {
                editor = root.FindFirst(TreeScope.Descendants, new PropertyCondition(
                    AutomationElement.NameProperty, variant == "monaco" ? "Monaco document editor" : "Document editor"));
                return editor is not null;
            }, "editor automation element");
            double x, y, pitch, height;
            if (variant == "monaco")
            {
                cdp = await Cdp.ConnectAsync(port);
                await cdp.Eval("import('./editor.js').then(m => { window.__benchmarkEditor = m.editor; })");
                await UntilAsync(async () => (await cdp.Eval("!!window.__benchmarkEditor && !window.__benchmarkEditor.getRawOptions().readOnly && window.__benchmarkEditor.getModel().getValue().length > 100")).GetBoolean(), "Monaco ready");
                await cdp.Eval("window.__benchmarkEditor.setPosition({lineNumber:1,column:33}); window.__benchmarkEditor.focus()");
                var bounds = editor!.Current.BoundingRectangle;
                var geometry = await cdp.Eval("(() => { const e=window.__benchmarkEditor,a=e.getScrolledVisiblePosition({lineNumber:1,column:33}),b=e.getScrolledVisiblePosition({lineNumber:1,column:1}),r=e.getDomNode().getBoundingClientRect(); return {x:r.left+a.left,y:r.top+a.top,pitch:(a.left-b.left)/32,height:a.height,scale:devicePixelRatio}; })()");
                var scale = geometry.GetProperty("scale").GetDouble();
                x = bounds.Left + geometry.GetProperty("x").GetDouble() * scale;
                y = bounds.Top + geometry.GetProperty("y").GetDouble() * scale;
                pitch = geometry.GetProperty("pitch").GetDouble() * scale;
                height = geometry.GetProperty("height").GetDouble() * scale;
            }
            else
            {
                await Until(() => ((ValuePattern)editor!.GetCurrentPattern(ValuePattern.Pattern)).Current.Value.Length == text.Length, "native document loaded");
                editor!.SetFocus();
                Native.Chord(0x11, 0x24);
                await Task.Delay(250);
                var pattern = (TextPattern)editor.GetCurrentPattern(TextPattern.Pattern);
                var beginning = pattern.GetSelection()[0].GetBoundingRectangles();
                Native.Chord(0x23); await Task.Delay(150);
                var caret = pattern.GetSelection()[0];
                var bounds = caret.GetBoundingRectangles();
                if (bounds.Length < 1 || beginning.Length < 1) throw new InvalidOperationException("No caret rectangle.");
                x = bounds[0].Left; y = bounds[0].Top; height = bounds[0].Height; pitch = (x - beginning[0].Left) / PrefixLength;
            }
            await Task.Delay(1200);
            var browserUserAgent = cdp is null ? null : (await cdp.Eval("navigator.userAgent")).GetString();
            ScreenProbe.InitializeCapture(captureBackend, (int)x, (int)y);
            var metadata = new { variant, characters = text.Length, samples, workload, processId = process.Id, browserUserAgent,
                captureBackend, captureOutput = ScreenProbe.CaptureDescription,
                dpi = Native.GetDpiForWindow(window), x, y, pitch, height,
                stopwatchFrequency = Stopwatch.Frequency, os = Environment.OSVersion.ToString(),
                framework = RuntimeInformation.FrameworkDescription, started = DateTimeOffset.Now };
            File.WriteAllText(Path.Combine(_output, "metadata.json"), JsonSerializer.Serialize(metadata, Pretty));
            Console.WriteLine(JsonSerializer.Serialize(metadata));
            if (pitch < 4 || pitch > 40 || height < 8 || height > 60) throw new InvalidOperationException("Unexpected glyph geometry.");

            using var glyph = new ScreenProbe((int)Math.Floor(x + 2), (int)Math.Floor(y + 2), Math.Max(3, (int)Math.Floor(pitch) - 3), Math.Max(8, (int)Math.Floor(height) - 4));
            var baseline = glyph.CaptureInk();
            SnapshotWindow(window, Path.Combine(_output, "baseline-window.png"));
            Native.Character();
            await Task.Delay(250);
            var calibration = glyph.CaptureInk();
            glyph.Save(Path.Combine(_output, "glyph-calibration.png"));
            SnapshotWindow(window, Path.Combine(_output, "calibration-window.png"));
            Native.Chord(0x08);
            await Task.Delay(250);
            Console.WriteLine($"Glyph baseline={baseline}, typed={calibration}");
            if (calibration < baseline + 4) throw new InvalidOperationException("Glyph calibration failed.");
            var threshold = baseline + Math.Max(3, (calibration - baseline) / 3);

            if (workload == "delete-pairs")
            {
                foreach (var condition in new[] { "visible+0", "visible+100", "visible+500", "send+100" })
                {
                    for (var i = -3; i < samples; i++)
                    {
                        await Task.Delay(Random.Next(80, 131));
                        EnsureForeground(window);
                        var inserted = Stopwatch.GetTimestamp(); Native.Character();
                        var visible = Poll(() => glyph.CaptureInk() >= threshold);
                        var hold = condition switch { "visible+100" => 100, "visible+500" => 500, _ => 0 };
                        if (condition == "send+100")
                            hold = Math.Max(0, (int)Math.Ceiling(100 - Ms(inserted, Stopwatch.GetTimestamp())));
                        if (hold > 0) await Task.Delay(hold);
                        EnsureForeground(window);
                        var erased = Stopwatch.GetTimestamp(); Native.Chord(0x08);
                        var absent = Poll(() => glyph.CaptureInk() < threshold);
                        if (i >= 0) Results.Add(new { operation = $"delete-pair-{condition}", sample = i,
                            milliseconds = Ms(erased, absent), pairMilliseconds = Ms(inserted, absent),
                            insertMilliseconds = Ms(inserted, visible), actualKeyGapMs = Ms(inserted, erased),
                            observedHoldMs = Ms(visible, erased), sentTicks = erased, observedTicks = absent,
                            insertSentTicks = inserted, insertObservedTicks = visible });
                    }
                    var actual = await ReadText(editor!, cdp);
                    if (actual != text.ToString() && actual.Replace("\n", "\r\n", StringComparison.Ordinal) != text.ToString())
                        throw new InvalidOperationException("Deletion pair text verification failed.");
                    Console.WriteLine($"Deletion pairs completed: {condition}");
                }
                File.WriteAllText(Path.Combine(_output, "samples.json"), JsonSerializer.Serialize(Results, Pretty));
                SnapshotWindow(window, Path.Combine(_output, "final-window.png"));
                return;
            }

            for (var i = -5; i < samples; i++)
            {
                EnsureForeground(window);
                await Task.Delay(Random.Next(80, 131));
                var started = Stopwatch.GetTimestamp(); Native.Character();
                var detected = Poll(() => glyph.CaptureInk() >= threshold);
                if (i >= 0) Results.Add(new { operation = "single-key", sample = i, milliseconds = Ms(started, detected), sentTicks = started, observedTicks = detected, desktop = glyph.DesktopObservation, polls = glyph.Captures });
                var eraseStarted = Stopwatch.GetTimestamp(); Native.Chord(0x08);
                var erased = Poll(() => glyph.CaptureInk() < threshold);
                if (i >= 0) Results.Add(new { operation = "backspace", sample = i, milliseconds = Ms(eraseStarted, erased), sentTicks = eraseStarted, observedTicks = erased, desktop = glyph.DesktopObservation });
                glyph.Captures = 0;
            }
            Console.WriteLine("Single key completed");

            // Thirty-two characters at 20 and 100 keys/second; each glyph gets its own visible timestamp.
            foreach (var interval in new[] { 50, 10 })
            {
                const int count = 32;
                using var row = new ScreenProbe((int)Math.Floor(x), (int)Math.Floor(y + 2), (int)Math.Ceiling(pitch * count + 2), Math.Max(8, (int)Math.Floor(height) - 4));
                for (var run = 0; run < 3; run++)
                {
                    EnsureForeground(window);
                    var sent = new long[count]; var seen = new long[count]; var sentCount = 0;
                    var desktop = new ScreenProbe.DesktopFrame?[count];
                    var clock = Stopwatch.GetTimestamp();
                    Exception? sendFailure = null;
                    using var stopSender = new CancellationTokenSource();
                    var sender = new Thread(() =>
                    {
                        try
                        {
                            for (var next = 0; next < count && !stopSender.IsCancellationRequested; next++)
                            {
                                while (Ms(clock, Stopwatch.GetTimestamp()) < next * interval)
                                {
                                    if (stopSender.IsCancellationRequested) return;
                                    Thread.Sleep(1);
                                }
                                EnsureForeground(window);
                                sent[next] = Stopwatch.GetTimestamp(); Native.Character();
                                Volatile.Write(ref sentCount, next + 1);
                            }
                        }
                        catch (Exception exception) { sendFailure = exception; }
                    }) { IsBackground = true };
                    sender.Start();
                    try
                    {
                        while (seen.Any(t => t == 0))
                        {
                            if (sendFailure is not null) throw sendFailure;
                            row.Capture();
                            var captured = Stopwatch.GetTimestamp();
                            for (var k = 0; k < Volatile.Read(ref sentCount); k++)
                            {
                                if (seen[k] == 0 && row.Ink((int)Math.Round(k * pitch) + 2, Math.Max(3, (int)Math.Floor(pitch) - 3)) >= threshold)
                                {
                                    seen[k] = captured;
                                    desktop[k] = row.DesktopObservation;
                                }
                            }
                            if (Ms(clock, captured) > count * interval + 10000) throw new TimeoutException("Continuous input glyphs did not appear.");
                        }
                    }
                    finally { stopSender.Cancel(); sender.Join(5000); }
                    for (var k = 0; k < count; k++) Results.Add(new { operation = $"continuous-{1000 / interval}keys-s", sample = run * count + k, milliseconds = Ms(sent[k], seen[k]), sentTicks = sent[k], observedTicks = seen[k], desktop = desktop[k], actualSendOffsetMs = Ms(clock, sent[k]) });
                    var actual = await ReadText(editor!, cdp);
                    if (!actual.StartsWith(new string(' ', PrefixLength) + new string('m', count) + "\r\n", StringComparison.Ordinal)
                        && !actual.StartsWith(new string(' ', PrefixLength) + new string('m', count) + "\n", StringComparison.Ordinal))
                        throw new InvalidOperationException("Continuous input text verification failed: " + actual[..Math.Min(actual.Length, 100)]);
                    for (var k = 0; k < count; k++) { Native.Chord(0x08); await Task.Delay(20); }
                    Poll(() => glyph.CaptureInk() < threshold, timeoutMs: 30000);
                    await Task.Delay(250);
                }
            }
            Console.WriteLine("Continuous input completed, all characters verified");

            // Prefix on an otherwise blank first line, with candidate words below the viewport.
            Native.Chord(0x42); Native.Chord(0x45); Native.Chord(0x4E);
            await Task.Delay(800);
            Native.Chord(0x1B);
            await Task.Delay(250);
            using var popup = new ScreenProbe((int)Math.Round(x + pitch * 3 + 5), (int)Math.Round(y + height + 8), 170, 75);
            var popupBaseline = popup.CaptureInk();
            for (var i = -1; i < samples; i++)
            {
                EnsureForeground(window);
                await Task.Delay(Random.Next(80, 131));
                var started = Stopwatch.GetTimestamp(); Native.Chord(0x11, 0x20);
                var detected = Poll(() => popup.CaptureInk() > popupBaseline + 25, timeoutMs: 5000);
                Results.Add(new { operation = i == -1 ? "completion-first-explicit" : "completion-warm", sample = i, milliseconds = Ms(started, detected), sentTicks = started, observedTicks = detected, desktop = popup.DesktopObservation, polls = popup.Captures });
                if (i == 0) SnapshotWindow(window, Path.Combine(_output, "completion-window.png"));
                Native.Chord(0x1B);
                Poll(() => popup.CaptureInk() <= popupBaseline + 5);
                popup.Captures = 0;
            }
            Console.WriteLine("Completion completed");
            File.WriteAllText(Path.Combine(_output, "samples.json"), JsonSerializer.Serialize(Results, Pretty));
            SnapshotWindow(window, Path.Combine(_output, "final-window.png"));
        }
        catch (Exception exception)
        {
            if (window != 0) SnapshotWindow(window, Path.Combine(_output, "failure-window.png"));
            var state = cdp is null ? null : (await cdp.Eval("JSON.stringify({firstLine:window.__benchmarkEditor?.getModel().getLineContent(1),notice:document.getElementById('notice')?.innerText})")).GetString();
            File.WriteAllText(Path.Combine(_output, "failure.json"), JsonSerializer.Serialize(new { error = exception.ToString(), state }, Pretty));
            throw;
        }
        finally
        {
            File.WriteAllText(Path.Combine(_output, "samples.partial.json"), JsonSerializer.Serialize(Results, Pretty));
            File.WriteAllText(Path.Combine(_output, "capture-times.json"), JsonSerializer.Serialize(ScreenProbe.CaptureMilliseconds, Pretty));
            File.WriteAllText(Path.Combine(_output, "capture-spans.json"), JsonSerializer.Serialize(
                new { probes = ScreenProbe.Geometries, spans = ScreenProbe.CaptureSpans }, Pretty));
            if (cdp is not null) await cdp.DisposeAsync();
            var restore = Native.GetForegroundWindow() == window;
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            if (restore && previousForeground != 0) Native.SetForegroundWindow(previousForeground);
            _ = Native.timeEndPeriod(1);
            ScreenProbe.DisposeCapture();
        }
    }

    private static async Task<string> ReadText(AutomationElement editor, Cdp? cdp) => cdp is null
        ? ((ValuePattern)editor.GetCurrentPattern(ValuePattern.Pattern)).Current.Value
        : (await cdp.Eval("window.__benchmarkEditor.getModel().getValue()")).GetString()!;
    private static double Ms(long start, long end) => (end - start) * 1000.0 / Stopwatch.Frequency;
    private static long Poll(Func<bool> predicate, int timeoutMs = 3000)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            if (predicate()) return Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > timeoutMs) throw new TimeoutException("Pixels did not reach expected state.");
            Thread.Sleep(1);
        }
    }
    private static void EnsureForeground(nint window)
    {
        if (Native.GetForegroundWindow() != window) throw new InvalidOperationException("Benchmark window lost foreground; no further keys were sent.");
    }
    private static async Task Until(Func<bool> predicate, string label)
    {
        var start = Stopwatch.GetTimestamp();
        while (!predicate()) { if (Stopwatch.GetElapsedTime(start).TotalSeconds > 30) throw new TimeoutException(label); await Task.Delay(50); }
    }
    private static async Task UntilAsync(Func<Task<bool>> predicate, string label)
    {
        var start = Stopwatch.GetTimestamp();
        while (!await predicate()) { if (Stopwatch.GetElapsedTime(start).TotalSeconds > 30) throw new TimeoutException(label); await Task.Delay(50); }
    }
    private static void SnapshotWindow(nint window, string path)
    {
        Native.GetWindowRect(window, out var rect);
        using var screenshot = new ScreenProbe(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        screenshot.Capture(); screenshot.Save(path);
    }
}

internal sealed class Cdp : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private int _sequence;
    public static async Task<Cdp> ConnectAsync(int port)
    {
        using var http = new HttpClient();
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                using var json = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json/list"));
                foreach (var page in json.RootElement.EnumerateArray())
                {
                    if (page.GetProperty("url").GetString() != "https://azunote-monaco.invalid/index.html") continue;
                    var cdp = new Cdp();
                    await cdp._socket.ConnectAsync(new Uri(page.GetProperty("webSocketDebuggerUrl").GetString()!), default);
                    _ = cdp.Receive();
                    return cdp;
                }
            }
            catch (HttpRequestException) { }
            if (Stopwatch.GetElapsedTime(start).TotalSeconds > 30) throw new TimeoutException("WebView2 debugger");
            await Task.Delay(50);
        }
    }
    private async Task Receive()
    {
        var buffer = new byte[1024 * 1024];
        try
        {
            while (_socket.State == WebSocketState.Open)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult part;
                do { part = await _socket.ReceiveAsync(buffer, default); message.Write(buffer, 0, part.Count); } while (!part.EndOfMessage);
                using var json = JsonDocument.Parse(message.ToArray());
                if (json.RootElement.TryGetProperty("id", out var id) && _pending.TryRemove(id.GetInt32(), out var completion))
                    completion.SetResult(json.RootElement.Clone());
            }
        }
        catch (Exception exception) { foreach (var pending in _pending.Values) pending.TrySetException(exception); }
    }
    public async Task<JsonElement> Eval(string expression)
    {
        var id = Interlocked.Increment(ref _sequence);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { id, method = "Runtime.evaluate", @params = new { expression, returnByValue = true, awaitPromise = true } });
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, default);
        var result = await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
        if (result.TryGetProperty("error", out var error)) throw new InvalidOperationException(error.ToString());
        var payload = result.GetProperty("result");
        if (payload.TryGetProperty("exceptionDetails", out var exception)) throw new InvalidOperationException(exception.ToString());
        return payload.GetProperty("result").TryGetProperty("value", out var value) ? value.Clone() : default;
    }
    public ValueTask DisposeAsync() { _socket.Abort(); _socket.Dispose(); return ValueTask.CompletedTask; }
}

internal sealed unsafe class ScreenProbe : IDisposable
{
    internal static readonly List<double> CaptureMilliseconds = [];
    internal static readonly List<object> Geometries = [];
    internal static readonly List<CaptureSpan> CaptureSpans = [];
    internal readonly record struct CaptureSpan(int ProbeId, long StartedTicks, long EndedTicks, DesktopFrame? Desktop);
    internal readonly record struct DesktopFrame(long UpdatedTicks, uint AccumulatedFrames);
    private static DesktopCapture? _desktop;
    internal static object? CaptureDescription => _desktop?.Description;
    internal static void InitializeCapture(string backend, int x, int y)
    {
        if (backend == "dxgi") _desktop = new DesktopCapture(x, y);
    }
    internal static void DisposeCapture() { _desktop?.Dispose(); _desktop = null; }
    private readonly Vortice.Direct3D11.ID3D11Texture2D? _region;
    internal DesktopFrame? DesktopObservation { get; private set; }
    private readonly int _probeId;
    private readonly nint _screen, _memory, _bitmap, _previous, _pixels;
    private readonly int _x, _y, _width, _height;
    public int Captures;
    public ScreenProbe(int x, int y, int width, int height)
    {
        _x = x; _y = y; _width = width; _height = height;
        _probeId = Geometries.Count;
        _region = _desktop?.CreateRegion(x, y, width, height);
        Geometries.Add(new { probeId = _probeId, x, y, width, height });
        _screen = Native.GetDC(0); _memory = Native.CreateCompatibleDC(_screen);
        var info = new Native.BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        _bitmap = Native.CreateDIBSection(_screen, ref info, 0, out _pixels, 0, 0);
        _previous = Native.SelectObject(_memory, _bitmap);
    }
    public void Capture()
    {
        var started = Stopwatch.GetTimestamp();
        if (_desktop is not null)
        {
            _desktop.Capture(_region!, _x, _y, _width, _height, _pixels);
            DesktopObservation = new DesktopFrame(_desktop.LastPresentTicks, _desktop.AccumulatedFrames);
        }
        else
        {
            if (!Native.BitBlt(_memory, 0, 0, _width, _height, _screen, _x, _y, 0x00CC0020)) throw new InvalidOperationException("Screen capture failed.");
            Native.GdiFlush();
        }
        Captures++;
        var ended = Stopwatch.GetTimestamp();
        CaptureMilliseconds.Add((ended - started) * 1000.0 / Stopwatch.Frequency);
        CaptureSpans.Add(new CaptureSpan(_probeId, started, ended, DesktopObservation));
    }
    public int CaptureInk() { Capture(); return Ink(0, _width); }
    public int Ink(int x, int width)
    {
        var count = 0;
        for (var row = 0; row < _height; row++)
        for (var col = Math.Max(0, x); col < Math.Min(_width, x + width); col++)
        {
            var pixel = (byte*)_pixels + (row * _width + col) * 4;
            if (pixel[0] + pixel[1] + pixel[2] < 390) count++;
        }
        return count;
    }
    public void Save(string path)
    {
        using var image = new System.Drawing.Bitmap(_width, _height, _width * 4, PixelFormat.Format32bppRgb, _pixels);
        image.Save(path, ImageFormat.Png);
    }
    public void Dispose()
    {
        _region?.Dispose();
        Native.SelectObject(_memory, _previous); Native.DeleteObject(_bitmap);
        Native.DeleteDC(_memory); _ = Native.ReleaseDC(0, _screen);
    }
}

internal static class Native
{
    [DllImport("winmm.dll")] internal static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] internal static extern uint timeEndPeriod(uint milliseconds);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct BitmapInfo
    { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPels, YPels; public uint Used, Important; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public Union Data; }
    [StructLayout(LayoutKind.Explicit)] private struct Union { [FieldOffset(0)] public Keyboard Keyboard; [FieldOffset(0)] public Mouse Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard { public ushort VirtualKey, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    internal static void Character() => Chord((GetKeyState(0x14) & 1) == 0 ? [0x4D] : [0x10, 0x4D]);
    internal static void Chord(params ushort[] keys)
    {
        var inputs = keys.Select(k => Key(k, false)).Concat(keys.Reverse().Select(k => Key(k, true))).ToArray();
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length) throw new InvalidOperationException("SendInput failed.");
    }
    private static Input Key(ushort key, bool up) => new() { Type = 1, Data = new Union { Keyboard = new Keyboard { VirtualKey = key, Scan = (ushort)MapVirtualKey(key, 0), Flags = (up ? 2u : 0) | (key is >= 0x21 and <= 0x28 ? 1u : 0) } } };
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] internal static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] internal static extern nint GetDC(nint window);
    [DllImport("user32.dll")] internal static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] internal static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] internal static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] internal static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] internal static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] internal static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] internal static extern bool GdiFlush();
}
