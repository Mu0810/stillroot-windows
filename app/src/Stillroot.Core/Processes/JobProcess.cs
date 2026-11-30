using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Stillroot.Core.Processes;

/// <summary>
/// A child started suspended inside its own Job Object (KILL_ON_JOB_CLOSE), so nothing it spawns
/// escapes before we can kill it. stdin is a pipe we close at once; stdout and stderr are pipes.
/// Only those three handles are inherited (PROC_THREAD_ATTRIBUTE_HANDLE_LIST).
/// </summary>
internal sealed class JobProcess : IDisposable
{
    private readonly SafeJobHandle _job;
    private readonly SafeProcessHandle _process;
    private int _disposed;

    private JobProcess(SafeJobHandle job, SafeProcessHandle process, int processId, Stream stdout, Stream stderr)
    {
        _job = job;
        _process = process;
        ProcessId = processId;
        StandardOutput = stdout;
        StandardError = stderr;
    }

    public int ProcessId { get; }

    public Stream StandardOutput { get; }

    public Stream StandardError { get; }

    public static JobProcess Start(ProcessSpec spec)
    {
        SafeJobHandle job = CreateKillOnCloseJob();
        var stdin = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var stdout = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        var stderr = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        IntPtr attributeList = IntPtr.Zero;
        IntPtr handleBuffer = IntPtr.Zero;
        IntPtr environment = IntPtr.Zero;
        bool started = false;
        try
        {
            IntPtr[] inherited =
            [
                stdin.ClientSafePipeHandle.DangerousGetHandle(),
                stdout.ClientSafePipeHandle.DangerousGetHandle(),
                stderr.ClientSafePipeHandle.DangerousGetHandle(),
            ];

            IntPtr size = IntPtr.Zero;
            Native.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            attributeList = Marshal.AllocHGlobal(size);
            if (!Native.InitializeProcThreadAttributeList(attributeList, 1, 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed");
            }

            handleBuffer = Marshal.AllocHGlobal(IntPtr.Size * inherited.Length);
            for (int i = 0; i < inherited.Length; i++)
            {
                Marshal.WriteIntPtr(handleBuffer, i * IntPtr.Size, inherited[i]);
            }

            if (!Native.UpdateProcThreadAttribute(attributeList, 0, Native.PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handleBuffer, IntPtr.Size * inherited.Length, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed");
            }

            var startup = new Native.STARTUPINFOEX();
            startup.StartupInfo.cb = Marshal.SizeOf<Native.STARTUPINFOEX>();
            startup.StartupInfo.dwFlags = Native.STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdInput = inherited[0];
            startup.StartupInfo.hStdOutput = inherited[1];
            startup.StartupInfo.hStdError = inherited[2];
            startup.lpAttributeList = attributeList;

            uint flags = Native.CREATE_SUSPENDED | Native.CREATE_NO_WINDOW | Native.EXTENDED_STARTUPINFO_PRESENT;
            if (spec.Environment is not null)
            {
                environment = Marshal.StringToHGlobalUni(BuildEnvironmentBlock(spec.Environment));
                flags |= Native.CREATE_UNICODE_ENVIRONMENT;
            }

            var commandLine = new StringBuilder(CommandLine.Build(spec.FileName, spec.Arguments));
            if (!Native.CreateProcess(spec.FileName, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment, spec.WorkingDirectory, ref startup, out Native.PROCESS_INFORMATION info))
            {
                int error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error, $"Could not start {Path.GetFileName(spec.FileName)}: {new Win32Exception(error).Message}");
            }

            var process = new SafeProcessHandle(info.hProcess, ownsHandle: true);
            if (!Native.AssignProcessToJobObject(job, process))
            {
                int error = Marshal.GetLastWin32Error();
                Native.TerminateProcess(process, 1);
                Native.CloseHandle(info.hThread);
                process.Dispose();
                throw new Win32Exception(error, "Could not put the child in its job object");
            }

            Native.ResumeThread(info.hThread);
            Native.CloseHandle(info.hThread);

            // Our copies of the child's ends must go, or the reads never see end-of-file.
            stdin.DisposeLocalCopyOfClientHandle();
            stdout.DisposeLocalCopyOfClientHandle();
            stderr.DisposeLocalCopyOfClientHandle();

            // stdin closed: the child reads end-of-file and Mole sees a redirected, non-interactive input.
            stdin.Dispose();
            started = true;
            return new JobProcess(job, process, info.dwProcessId, stdout, stderr);
        }
        finally
        {
            if (attributeList != IntPtr.Zero)
            {
                Native.DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }

            if (handleBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(handleBuffer);
            }

            if (environment != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(environment);
            }

            if (!started)
            {
                stdin.Dispose();
                stdout.Dispose();
                stderr.Dispose();
                job.Dispose();
            }
        }
    }

    public Task<int> WaitForExitAsync()
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitHandle = new ProcessWaitHandle(_process);
        RegisteredWaitHandle registration = ThreadPool.RegisterWaitForSingleObject(
            waitHandle,
            (_, _) => done.TrySetResult(ExitCode),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true);
        done.Task.ContinueWith(
            _ =>
            {
                registration.Unregister(null);
                waitHandle.Dispose();
            },
            TaskScheduler.Default);
        return done.Task;
    }

    public int ExitCode => Native.GetExitCodeProcess(_process, out uint code) ? unchecked((int)code) : -1;

    /// <summary>Kills every process in the job: mo.exe, powershell.exe and whatever they started.</summary>
    public void KillTree()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            Native.TerminateJobObject(_job, 1);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StandardOutput.Dispose();
        StandardError.Dispose();
        _job.Dispose(); // KILL_ON_JOB_CLOSE: closing the last handle kills anything left.
        _process.Dispose();
    }

    private static SafeJobHandle CreateKillOnCloseJob()
    {
        SafeJobHandle job = Native.CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject failed");
        }

        var limits = new Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = Native.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!Native.SetInformationJobObject(job, Native.JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            int error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error, "SetInformationJobObject failed");
        }

        return job;
    }

    private static string BuildEnvironmentBlock(IReadOnlyDictionary<string, string> environment)
    {
        var sb = new StringBuilder();
        foreach (KeyValuePair<string, string> pair in environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (pair.Key.Length == 0 || pair.Key.Contains('=', StringComparison.Ordinal) || pair.Key.Contains('\0', StringComparison.Ordinal) || pair.Value.Contains('\0', StringComparison.Ordinal))
            {
                continue;
            }

            sb.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }

        sb.Append('\0');
        return sb.ToString();
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process)
        {
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
        }
    }
}
