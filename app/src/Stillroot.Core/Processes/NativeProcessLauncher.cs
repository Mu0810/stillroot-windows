using System.Diagnostics;
using System.Text;

namespace Stillroot.Core.Processes;

/// <summary>Runs a child in its own job and reads its pipes. Timeout or cancel kills the whole tree.</summary>
public sealed class NativeProcessLauncher : IProcessLauncher
{
    private static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(2);

    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        if (cancellationToken.IsCancellationRequested)
        {
            return new ProcessResult(-1, string.Empty, string.Empty, false, true, clock.Elapsed);
        }

        JobProcess process;
        try
        {
            process = JobProcess.Start(spec);
        }
        catch (Exception ex)
        {
            return ProcessResult.NotStarted(ex.Message, clock.Elapsed);
        }

        using (process)
        {
            Task<string> stdoutTask = Task.Factory.StartNew(
                () => Pump(process.StandardOutput, spec.StdoutEncoding, spec.OnStdoutLine, spec.CollectOutput),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Task<string> stderrTask = Task.Factory.StartNew(
                () => Pump(process.StandardError, spec.StderrEncoding, spec.OnStderrLine, collect: true),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            using var timeout = spec.Timeout is { } limit ? new CancellationTokenSource(limit) : new CancellationTokenSource();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            Task<int> exited = process.WaitForExitAsync();
            Task stopped = Task.Delay(Timeout.Infinite, stop.Token);

            bool timedOut = false;
            bool canceled = false;
            if (await Task.WhenAny(exited, stopped).ConfigureAwait(false) != exited)
            {
                timedOut = timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
                canceled = !timedOut;
                process.KillTree();
                await exited.ConfigureAwait(false);
            }

            // A grandchild that kept our pipe open would block the reads forever: give it a moment, then kill the job.
            Task drained = Task.WhenAll(stdoutTask, stderrTask);
            if (await Task.WhenAny(drained, Task.Delay(DrainGrace, CancellationToken.None)).ConfigureAwait(false) != drained)
            {
                process.KillTree();
                await Task.WhenAny(drained, Task.Delay(DrainGrace, CancellationToken.None)).ConfigureAwait(false);
            }

            int exitCode = process.ExitCode;
            process.KillTree();
            string stdout = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : string.Empty;
            string stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : string.Empty;
            if (timedOut || canceled)
            {
                // ENGINE.md: on timeout drop partial output instead of parsing half a document.
                stdout = string.Empty;
            }

            return new ProcessResult(exitCode, stdout, stderr, timedOut, canceled, clock.Elapsed, null, process.ProcessId);
        }
    }

    private static string Pump(Stream stream, Encoding encoding, Action<string>? onLine, bool collect)
    {
        Decoder decoder = encoding.GetDecoder();
        byte[] bytes = new byte[8192];
        char[] chars = new char[encoding.GetMaxCharCount(bytes.Length) + 4];
        StringBuilder? all = collect ? new StringBuilder() : null;
        var line = new StringBuilder();

        void Emit(char[] buffer, int count)
        {
            all?.Append(buffer, 0, count);
            if (onLine is null)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                char c = buffer[i];
                if (c == '\n')
                {
                    if (line.Length > 0 && line[^1] == '\r')
                    {
                        line.Length--;
                    }

                    SafeInvoke(onLine, line.ToString());
                    line.Clear();
                }
                else
                {
                    line.Append(c);
                }
            }
        }

        try
        {
            int read;
            while ((read = stream.Read(bytes, 0, bytes.Length)) > 0)
            {
                Emit(chars, decoder.GetChars(bytes, 0, read, chars, 0, flush: false));
            }
        }
        catch (IOException)
        {
            // Broken pipe: the writer is gone. Treat it as end of output.
        }
        catch (ObjectDisposedException)
        {
        }

        Emit(chars, decoder.GetChars([], 0, 0, chars, 0, flush: true));
        if (onLine is not null && line.Length > 0)
        {
            SafeInvoke(onLine, line.ToString().TrimEnd('\r'));
        }

        return all?.ToString() ?? string.Empty;
    }

    private static void SafeInvoke(Action<string> onLine, string text)
    {
        try
        {
            onLine(text);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Line handler failed: {ex.Message}");
        }
    }
}
