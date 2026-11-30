using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Stillroot.Console;

/// <summary>
/// A terminal: xterm.js in a WebView2 page, fed by a child process in a pseudo console (ConPTY).
/// Knows nothing about Mole: the host decides what may start (<see cref="StartPolicy"/>, deny-all when
/// unset) and what runs right before a start (<see cref="PreStartHook"/>).
/// Call StartAsync and ReadBufferAsync on the UI thread; Kill and SendInputAsync work from any thread.
/// </summary>
public sealed partial class ConsoleView : UserControl
{
    // The terminal page folder (index.html, console.js, vendor\ with xterm.js), relative to the app folder.
    // `dotnet build` of a referencing WinUI app copies library content under the library name
    // (like Microsoft.UI.Xaml\Assets); `dotnet publish` puts it at the app root. Checked in this order.
    private static readonly string[] WebFolders = [@"Stillroot.Console\ConsoleWeb", "ConsoleWeb"];

    private const string HostName = "stillroot-console.example";
    private const string Origin = "https://" + HostName + "/";
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    private readonly WebView2 _web = new();
    private readonly DispatcherQueue _dispatcher;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _outputLock = new();
    private readonly StringBuilder _pendingOutput = new();
    private readonly Dictionary<int, TaskCompletionSource<string>> _reads = new();
    private bool _flushQueued;
    private TaskCompletionSource? _sizeReply;
    private bool _initStarted;
    private bool _starting;
    private volatile bool _cancelStart;
    private int _nextReadId;
    private volatile PseudoConsoleSession? _session;

    public ConsoleView()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Create ConsoleView on a UI thread.");
        _web.DefaultBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0x1e, 0x1e, 0x1e);
        AutomationProperties.SetName(_web, "Terminal");
        Content = _web;
        Loaded += OnLoaded;
    }

    /// <summary>WebView2 user data folder. Set it before the control loads.</summary>
    public string WebView2UserDataFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stillroot", "WebView2");

    /// <summary>Checked before any process starts. Null: every request is denied.</summary>
    public Func<ConsoleStartRequest, ConsoleStartDecision>? StartPolicy { get; set; }

    /// <summary>Runs after the policy allowed a request, just before the process starts. If it throws, nothing starts.</summary>
    public Func<ConsoleStartRequest, Task>? PreStartHook { get; set; }

    public bool IsRunning => _session is not null;

    /// <summary>Terminal size in cells. It follows the control size and is passed to the pseudo console.</summary>
    public int Columns { get; private set; } = 80;
    public int Rows { get; private set; } = 24;

    /// <summary>Raised on the UI thread after the root process exited and its output reached the terminal.</summary>
    public event EventHandler<ConsoleExitedEventArgs>? Exited;

    /// <summary>Raised on the UI thread when the terminal page's browser process failed; the text says how.</summary>
    public event EventHandler<string>? PageProblem;

    /// <summary>
    /// Checks the policy, waits for the terminal page, runs the pre-start hook, then starts the process.
    /// Denied: nothing starts and the result carries the reason. One process at a time.
    /// </summary>
    public async Task<ConsoleStartResult> StartAsync(ConsoleStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        VerifyUiThread();
        if (_session is not null || _starting) throw new InvalidOperationException("A process is already running in this ConsoleView.");

        ConsoleStartDecision decision = StartPolicy is { } policy
            ? policy(request) ?? ConsoleStartDecision.Deny("The start policy gave no decision.")
            : ConsoleStartDecision.Deny("No start policy is set.");
        if (!decision.IsAllowed)
        {
            if (_ready.Task.IsCompletedSuccessfully)
            {
                Post("reset");
                Post("note", "Not started: " + decision.Reason);
            }
            return ConsoleStartResult.NotStarted(decision.Reason!);
        }

        _starting = true;
        _cancelStart = false;
        try
        {
            await WaitReadyAsync();
            if (PreStartHook is { } hook) await hook(request);
            if (_cancelStart) return ConsoleStartResult.NotStarted("Stopped before the process started.");

            await RefreshSizeAsync();
            if (_cancelStart) return ConsoleStartResult.NotStarted("Stopped before the process started.");

            Post("reset");
            var session = PseudoConsoleSession.Start(request, (short)Columns, (short)Rows, OnOutput, OnSessionExited);
            _session = session;
            return ConsoleStartResult.ForStarted(session.ProcessId);
        }
        finally
        {
            _starting = false;
        }
    }

    /// <summary>Ends the whole process tree (Job Object). Exited follows with exit code 1. No-op when idle.</summary>
    public void Kill()
    {
        if (_starting) _cancelStart = true;
        _session?.Kill();
    }

    /// <summary>Types text into the console as UTF-8 (Enter is "\r"). False when no process is running.</summary>
    public Task<bool> SendInputAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return _session is { } s && text.Length > 0 ? s.WriteAsync(text) : Task.FromResult(false);
    }

    /// <summary>
    /// The visible screen as plain text, one line per row (wrapped rows joined), trailing spaces trimmed.
    /// Includes all output read so far. No scrollback.
    /// </summary>
    public async Task<string> ReadBufferAsync()
    {
        VerifyUiThread();
        await WaitReadyAsync();
        FlushOutput();
        int id = ++_nextReadId;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reads[id] = tcs;
        try
        {
            Post("r", id: id);
            using var timeout = new CancellationTokenSource(ReadTimeout);
            using var _ = timeout.Token.Register(() => tcs.TrySetException(new TimeoutException("The terminal did not return its buffer.")));
            return await tcs.Task;
        }
        finally
        {
            _reads.Remove(id);
        }
    }

    // The pseudo console starts at the size the page last measured. Ask the page to measure now (a page that
    // was hidden, for example on a page the app navigated away from, reports nothing while hidden) and give it up
    // to a second to answer; without an answer the last known size stays.
    private async Task RefreshSizeAsync()
    {
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sizeReply = reply;
        try
        {
            Post("fit");
            await Task.WhenAny(reply.Task, Task.Delay(1000));
        }
        finally
        {
            _sizeReply = null;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initStarted)
        {
            // Back in the tree (its page was navigated back to): let the page measure itself again.
            if (_ready.Task.IsCompletedSuccessfully) Post("fit");
            return;
        }
        _initStarted = true;
        try
        {
            string webFolder = WebFolders.Select(f => Path.Combine(AppContext.BaseDirectory, f))
                .FirstOrDefault(f => File.Exists(Path.Combine(f, "index.html")))
                ?? throw new FileNotFoundException("The terminal page (Stillroot.Console\\ConsoleWeb\\index.html) is missing next to the app.");

            CoreWebView2Environment env = await SharedEnvironmentAsync(WebView2UserDataFolder);
            await _web.EnsureCoreWebView2Async(env);

            CoreWebView2 core = _web.CoreWebView2;
            CoreWebView2Settings settings = core.Settings;
            settings.AreDevToolsEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false; // no F5 reload, Ctrl+P, find, zoom keys
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.NavigationStarting += (_, a) =>
            {
                if (!a.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) a.Cancel = true;
            };
            core.NavigationCompleted += (_, a) =>
            {
                if (!a.IsSuccess) _ready.TrySetException(new InvalidOperationException($"The terminal page did not load: {a.WebErrorStatus}."));
            };
            core.WebMessageReceived += OnWebMessageReceived;
            core.ProcessFailed += OnProcessFailed;
            core.SetVirtualHostNameToFolderMapping(HostName, webFolder, CoreWebView2HostResourceAccessKind.Deny);
            core.Navigate(Origin + "index.html?build=" + Environment.OSVersion.Version.Build);
        }
        catch (Exception ex)
        {
            _ready.TrySetException(ex);
        }
    }

    // Every ConsoleView in this process with the same user data folder shares one WebView2 environment, so all
    // of them run with the same (default) options: WebView2 refuses a second environment with other options on
    // one folder. Created on the UI thread by the first view that loads; a failed creation is retried.
    private static readonly Dictionary<string, Task<CoreWebView2Environment>> s_environments = new(StringComparer.OrdinalIgnoreCase);

    private static Task<CoreWebView2Environment> SharedEnvironmentAsync(string userDataFolder)
    {
        string folder = Path.GetFullPath(userDataFolder);
        if (!s_environments.TryGetValue(folder, out Task<CoreWebView2Environment>? environment) || environment.IsFaulted || environment.IsCanceled)
        {
            Directory.CreateDirectory(folder);
            environment = CoreWebView2Environment.CreateWithOptionsAsync("", folder, new CoreWebView2EnvironmentOptions()).AsTask();
            s_environments[folder] = environment;
        }
        return environment;
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            JsonElement m = doc.RootElement;
            switch (m.GetProperty("t").GetString())
            {
                case "ready":
                    SetSize(m);
                    _ready.TrySetResult();
                    break;
                case "size":
                    SetSize(m);
                    _sizeReply?.TrySetResult();
                    break;
                case "in": // the user typed in the terminal
                    if (_session is { } s && m.GetProperty("d").GetString() is { Length: > 0 and <= 65536 } typed) _ = s.WriteAsync(typed);
                    break;
                case "buf":
                    if (_reads.Remove(m.GetProperty("id").GetInt32(), out var read)) read.TrySetResult(m.GetProperty("text").GetString() ?? "");
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Not one of our messages: ignore it.
        }
    }

    // The page's renderer exited or hung (for example under memory pressure). Reads waiting for it would only time
    // out, so fail them now; reload the page so the terminal works again. What was on screen is gone (a picker
    // redraws on the next key); the process in the console keeps running.
    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs e)
    {
        foreach (TaskCompletionSource<string> read in _reads.Values.ToList())
            read.TrySetException(new InvalidOperationException($"The terminal page failed ({e.ProcessFailedKind})."));
        PageProblem?.Invoke(this, $"The terminal page failed: {e.ProcessFailedKind} ({e.Reason}, exit code {e.ExitCode}).");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            try
            {
                sender.Reload();
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                // The browser process is gone too; nothing to reload.
            }
        }
    }

    private void SetSize(JsonElement m)
    {
        int cols = Math.Clamp(m.GetProperty("cols").GetInt32(), 2, 2000);
        int rows = Math.Clamp(m.GetProperty("rows").GetInt32(), 1, 1000);
        if (cols == Columns && rows == Rows) return;
        Columns = cols;
        Rows = rows;
        _session?.Resize((short)cols, (short)rows);
    }

    // Reader thread: batch output and hand it to the UI thread once per dispatcher turn.
    private void OnOutput(string text)
    {
        bool queue;
        lock (_outputLock)
        {
            _pendingOutput.Append(text);
            queue = !_flushQueued;
            _flushQueued = true;
        }
        if (queue) _dispatcher.TryEnqueue(FlushOutput);
    }

    private void FlushOutput()
    {
        string text;
        lock (_outputLock)
        {
            _flushQueued = false;
            if (_pendingOutput.Length == 0) return;
            text = _pendingOutput.ToString();
            _pendingOutput.Clear();
        }
        Post("o", text);
    }

    // Exit thread: the root process exited and the pseudo console is closed.
    private void OnSessionExited(PseudoConsoleSession session, int exitCode)
    {
        _dispatcher.TryEnqueue(() =>
        {
            FlushOutput();
            if (ReferenceEquals(_session, session)) _session = null;
            Exited?.Invoke(this, new ConsoleExitedEventArgs(exitCode));
        });
    }

    private async Task WaitReadyAsync()
    {
        Task ready = _ready.Task;
        if (await Task.WhenAny(ready, Task.Delay(ReadyTimeout)) != ready)
            throw new TimeoutException("The terminal page did not load within 30 s.");
        await ready;
    }

    private void Post(string type, string? data = null, int id = 0)
    {
        CoreWebView2? core = _web.CoreWebView2;
        if (core is null) return;
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("t", type);
            if (data is not null) w.WriteString("d", data);
            if (id != 0) w.WriteNumber("id", id);
            w.WriteEndObject();
        }
        core.PostWebMessageAsJson(Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    private void VerifyUiThread()
    {
        if (!_dispatcher.HasThreadAccess) throw new InvalidOperationException("Call this from the UI thread.");
    }
}
