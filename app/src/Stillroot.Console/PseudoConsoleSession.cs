using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using static Stillroot.Console.NativeMethods;

namespace Stillroot.Console;

/// <summary>
/// One child process in a pseudo console (ConPTY), inside a Job Object with KILL_ON_JOB_CLOSE.
/// Output is read on its own thread and decoded as UTF-8. No UI types here.
/// </summary>
internal sealed class PseudoConsoleSession
{
    private const uint KilledExitCode = 1;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Action<string> _onOutput;
    private readonly Action<PseudoConsoleSession, int> _onExit;
    private IntPtr _hpc;
    private SafeKernelHandle? _job;
    private SafeKernelHandle _process = null!;
    private FileStream _input = null!;
    private FileStream _output = null!;
    private Thread _reader = null!;
    private long _lastOutputTicks;
    private bool _inputClosed;

    private PseudoConsoleSession(Action<string> onOutput, Action<PseudoConsoleSession, int> onExit)
    {
        _onOutput = onOutput;
        _onExit = onExit;
    }

    public int ProcessId { get; private set; }

    /// <summary>Creates the pseudo console and the job, then the child (suspended until it is in the job).</summary>
    public static PseudoConsoleSession Start(ConsoleStartRequest request, short cols, short rows,
        Action<string> onOutput, Action<PseudoConsoleSession, int> onExit)
    {
        var s = new PseudoConsoleSession(onOutput, onExit);
        try
        {
            s.StartCore(request, cols, rows);
            return s;
        }
        catch
        {
            s.CleanUpAfterFailedStart();
            throw;
        }
    }

    private void StartCore(ConsoleStartRequest request, short cols, short rows)
    {
        SafeFileHandle? ptyIn = null, ptyOut = null;
        int hr;
        try
        {
            if (!CreatePipe(out ptyIn, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
            _input = new FileStream(inWrite, FileAccess.Write, 1);
            if (!CreatePipe(out var outRead, out ptyOut, IntPtr.Zero, 0)) throw new Win32Exception();
            _output = new FileStream(outRead, FileAccess.Read, 1);
            hr = CreatePseudoConsole(new COORD { X = cols, Y = rows }, ptyIn, ptyOut, 0, out _hpc);
        }
        finally
        {
            // The pseudo console holds its own copies of these ends.
            ptyIn?.Dispose();
            ptyOut?.Dispose();
        }
        if (hr != 0)
        {
            _hpc = IntPtr.Zero;
            throw new Win32Exception(hr, $"CreatePseudoConsole failed: HRESULT 0x{hr:X8}");
        }

        // Drain output from the start: an undrained pipe can block the child and ClosePseudoConsole.
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "Stillroot.Console output" };
        _reader.Start();

        _job = CreateJobObject(IntPtr.Zero, null);
        if (_job.IsInvalid) throw new Win32Exception();
        var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!SetInformationJobObject(_job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            throw new Win32Exception();

        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        IntPtr attrs = Marshal.AllocHGlobal(size);
        IntPtr envBlock = IntPtr.Zero;
        try
        {
            if (!InitializeProcThreadAttributeList(attrs, 1, 0, ref size)) throw new Win32Exception();
            try
            {
                if (!UpdateProcThreadAttribute(attrs, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, _hpc, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception();

                var si = new STARTUPINFOEX();
                si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
                // STARTF_USESTDHANDLES with null handles: the child must not inherit this process's stdio (SPIKE.md).
                si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
                si.lpAttributeList = attrs;

                if (request.Environment.Count > 0) envBlock = Marshal.StringToHGlobalUni(BuildEnvironmentBlock(request.Environment));

                uint flags = EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED;
                if (!CreateProcessW(request.ExePath, BuildCommandLine(request), IntPtr.Zero, IntPtr.Zero, false, flags,
                        envBlock, request.WorkingDirectory, ref si, out var pi))
                    throw new Win32Exception();

                _process = new SafeKernelHandle(pi.hProcess);
                using var thread = new SafeKernelHandle(pi.hThread);
                ProcessId = pi.dwProcessId;

                // Into the job before it runs a single instruction, so every descendant is in it too.
                if (!AssignProcessToJobObject(_job, _process))
                {
                    var error = new Win32Exception();
                    TerminateProcess(_process, KilledExitCode);
                    throw error;
                }
                if (ResumeThread(thread) == uint.MaxValue)
                {
                    var error = new Win32Exception();
                    TerminateJobObject(_job, KilledExitCode);
                    throw error;
                }
            }
            finally
            {
                DeleteProcThreadAttributeList(attrs);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(attrs);
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
        }

        new Thread(WaitForExit) { IsBackground = true, Name = "Stillroot.Console exit" }.Start();
    }

    /// <summary>Ends every process in the job (the whole tree). Exit code 1. Safe from any thread.</summary>
    public void Kill()
    {
        lock (_gate)
        {
            if (_job is { IsClosed: false } job) TerminateJobObject(job, KilledExitCode);
        }
    }

    public void Resize(short cols, short rows)
    {
        lock (_gate)
        {
            if (_hpc != IntPtr.Zero) ResizePseudoConsole(_hpc, new COORD { X = cols, Y = rows });
        }
    }

    /// <summary>Writes text to the console input as UTF-8. False when the console is closed.</summary>
    public async Task<bool> WriteAsync(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_inputClosed) return false;
            await Task.Run(() =>
            {
                _input.Write(bytes, 0, bytes.Length);
                _input.Flush();
            }).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void ReadLoop()
    {
        var decoder = new UTF8Encoding(false).GetDecoder();
        var bytes = new byte[16384];
        var chars = new char[bytes.Length + 4];
        try
        {
            int n;
            while ((n = _output.Read(bytes, 0, bytes.Length)) > 0)
            {
                Interlocked.Exchange(ref _lastOutputTicks, Environment.TickCount64);
                int c = decoder.GetChars(bytes, 0, n, chars, 0, flush: false);
                if (c > 0) _onOutput(new string(chars, 0, c));
            }
        }
        catch (IOException) { } // broken pipe once the pseudo console is closed
        catch (ObjectDisposedException) { }
    }

    private void WaitForExit()
    {
        WaitForSingleObject(_process, INFINITE);
        GetExitCodeProcess(_process, out uint exitCode);

        // Let the pseudo console paint its last frame: wait for 200 ms of quiet output, at most 1 s.
        long deadline = Environment.TickCount64 + 1000;
        while (Environment.TickCount64 < deadline && Environment.TickCount64 - Interlocked.Read(ref _lastOutputTicks) < 200)
            Thread.Sleep(50);

        IntPtr hpc;
        lock (_gate)
        {
            _job?.Dispose(); // KILL_ON_JOB_CLOSE ends anything the root left behind
            hpc = _hpc;
            _hpc = IntPtr.Zero;
        }
        ClosePseudoConsole(hpc); // after exit (SPIKE.md); ends the output stream. Outside the lock: it can block.
        _reader.Join(5000);

        _inputClosed = true;
        if (_writeLock.Wait(2000))
        {
            _input.Dispose();
            _writeLock.Release();
        }
        _output.Dispose();
        _process.Dispose();

        _onExit(this, unchecked((int)exitCode));
    }

    private void CleanUpAfterFailedStart()
    {
        IntPtr hpc;
        lock (_gate)
        {
            _job?.Dispose();
            hpc = _hpc;
            _hpc = IntPtr.Zero;
        }
        if (hpc != IntPtr.Zero) ClosePseudoConsole(hpc);
        _reader?.Join(2000);
        _input?.Dispose();
        _output?.Dispose();
        _process?.Dispose();
    }

    private static StringBuilder BuildCommandLine(ConsoleStartRequest request)
    {
        // argv[0] is parsed without backslash escapes; the path cannot contain a quote.
        var sb = new StringBuilder().Append('"').Append(request.ExePath).Append('"');
        foreach (string arg in request.Arguments)
        {
            sb.Append(' ');
            AppendQuoted(sb, arg);
        }
        if (sb.Length >= 32767) throw new ArgumentException("The command line is longer than 32766 characters.");
        return sb;
    }

    /// <summary>Quotes one argument so CommandLineToArgvW and the C runtime read it back unchanged.</summary>
    internal static void AppendQuoted(StringBuilder sb, string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            sb.Append(arg);
            return;
        }
        sb.Append('"');
        for (int i = 0; ; i++)
        {
            int backslashes = 0;
            while (i < arg.Length && arg[i] == '\\')
            {
                backslashes++;
                i++;
            }
            if (i == arg.Length)
            {
                sb.Append('\\', backslashes * 2);
                break;
            }
            if (arg[i] == '"') sb.Append('\\', backslashes * 2 + 1).Append('"');
            else sb.Append('\\', backslashes).Append(arg[i]);
        }
        sb.Append('"');
    }

    private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string?> changes)
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            env[(string)e.Key] = (string?)e.Value ?? "";
        foreach (var (name, value) in changes)
        {
            if (value is null) env.Remove(name);
            else env[name] = value;
        }
        var sb = new StringBuilder();
        foreach (var (name, value) in env) sb.Append(name).Append('=').Append(value).Append('\0');
        return sb.Append('\0').ToString();
    }
}
