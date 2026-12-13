using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace UsageTray;

/// <summary>
/// Starts a CLI on an inactive desktop and confines it to a one-process job from creation.
/// </summary>
internal sealed partial class SilentProcessJob : IDisposable
{
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitActiveProcess = 0x00000008;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const uint CreateNoWindow = 0x08000000;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateSuspended = 0x00000004;
    private const uint StartfUseShowWindow = 0x00000001;
    private const uint StartfForceOffFeedback = 0x00000080;
    private const uint StartfUseStdHandles = 0x00000100;
    private const uint DesktopCreateWindow = 0x0002;
    private const uint ProcThreadAttributeHandleList = 0x00020002;
    private const uint ProcThreadAttributeJobList = 0x0002000D;

    private nint _job;
    private nint _desktop;
    public Process Process { get; }
    public StreamWriter StandardInput { get; }
    public StreamReader StandardOutput { get; }
    public StreamReader StandardError { get; }

    private SilentProcessJob(nint job, nint desktop, Process process, StreamWriter input,
        StreamReader output, StreamReader error)
    {
        _job = job;
        _desktop = desktop;
        Process = process;
        StandardInput = input;
        StandardOutput = output;
        StandardError = error;
    }

    // Por defecto un solo proceso; quien necesite hijos (siguen en el job y el escritorio oculto) sube el límite.
    public static SilentProcessJob Start(ProcessStartInfo startInfo, uint maxProcesses = 1,
        string? desktopName = null)
    {
        nint job = CreateJobObjectW(0, null);
        nint desktop = 0;
        AnonymousPipeServerStream? input = null, output = null, error = null;
        Process? process = null;
        try
        {
            if (job == 0) throw new Win32Exception();
            ConfigureJob(job, maxProcesses);

            desktopName ??= $"UsageTray-{Guid.NewGuid():N}";
            uint thread = GetCurrentThreadId();
            nint originalDesktop = GetThreadDesktop(thread);
            if (originalDesktop == 0) throw new Win32Exception();
            desktop = CreateDesktopW(desktopName, 0, 0, 0, DesktopCreateWindow, 0);
            if (desktop == 0) throw new Win32Exception();
            // CreateDesktop can associate the new desktop with this thread. Keep the tray on its original desktop.
            if (GetThreadDesktop(thread) != originalDesktop && !SetThreadDesktop(originalDesktop))
                throw new Win32Exception();

            input = new(PipeDirection.Out, HandleInheritability.Inheritable);
            output = new(PipeDirection.In, HandleInheritability.Inheritable);
            error = new(PipeDirection.In, HandleInheritability.Inheritable);
            process = StartInJob(startInfo, job, desktopName, input, output, error);
            return new SilentProcessJob(job, desktop, process,
                new StreamWriter(input, startInfo.StandardInputEncoding ?? new UTF8Encoding(false)) { AutoFlush = true },
                new StreamReader(output, startInfo.StandardOutputEncoding ?? Console.OutputEncoding),
                new StreamReader(error, startInfo.StandardErrorEncoding ?? Console.OutputEncoding));
        }
        catch
        {
            if (job != 0) CloseHandle(job);
            process?.Dispose();
            input?.Dispose();
            output?.Dispose();
            error?.Dispose();
            if (desktop != 0) CloseDesktop(desktop);
            throw;
        }
    }

    // Carpeta propia y vacía para que los CLI no recojan configuración ajena de %TEMP%.
    internal static string WorkingDirectory()
    {
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI Usage Tray", "work");
        Directory.CreateDirectory(path);
        return path;
    }

    internal static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { } // Puede haber terminado al vencer el plazo.
        catch (Win32Exception) { }
    }

    // Cierra la entrada, vacía las dos tuberías a la vez (si una se llena, el proceso se bloquea) y espera
    // a que termine; si vence el plazo, mata el proceso y lanza TimeoutException. Devuelve la salida estándar.
    public async Task<string> RunToEndAsync(TimeSpan timeout)
    {
        StandardInput.Close();
        using var deadline = new CancellationTokenSource(timeout);
        var output = StandardOutput.ReadToEndAsync(deadline.Token);
        var errors = StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
        try
        {
            await Task.WhenAll(output, errors, Process.WaitForExitAsync(deadline.Token)).WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(Process);
            throw new TimeoutException();
        }
        return await output;
    }

    internal static void ConfigureJob(nint job, uint maxProcesses)
    {
        var limits = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                // Intentionally omit JOB_OBJECT_LIMIT_BREAKAWAY_OK so children cannot escape into detached consoles.
                LimitFlags = JobObjectLimitKillOnJobClose | JobObjectLimitActiveProcess,
                ActiveProcessLimit = maxProcesses
            }
        };

        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, in limits,
                (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
            throw new Win32Exception();
    }

    private static Process StartInJob(ProcessStartInfo startInfo, nint job, string desktopName,
        AnonymousPipeServerStream input, AnonymousPipeServerStream output, AnonymousPipeServerStream error)
    {
        var handles = new[] { (nint)long.Parse(input.GetClientHandleAsString()),
            (nint)long.Parse(output.GetClientHandleAsString()), (nint)long.Parse(error.GetClientHandleAsString()) };
        var commandLine = new StringBuilder().Append('"').Append(startInfo.FileName).Append('"');
        if (startInfo.ArgumentList.Count == 0)
            commandLine.Append(' ').Append(startInfo.Arguments);
        else
            foreach (string argument in startInfo.ArgumentList) AppendArgument(commandLine, argument);
        string environment = string.Concat(startInfo.Environment.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(entry => $"{entry.Key}={entry.Value}\0")) + "\0";

        nuint size = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref size);
        nint attributes = Marshal.AllocHGlobal(checked((nint)size));
        nint values = 0;
        // El generador de LibraryImport exige estructuras blittables: el nombre del escritorio se pasa como puntero.
        nint desktopPointer = 0;
        // CreateProcessW puede escribir en la línea de comandos, así que debe ir en memoria nativa propia.
        nint commandLinePointer = 0;
        try
        {
            values = Marshal.AllocHGlobal(4 * nint.Size);
            desktopPointer = Marshal.StringToHGlobalUni(desktopName);
            commandLinePointer = Marshal.StringToHGlobalUni(commandLine.ToString());
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size))
                throw new Win32Exception();
            try
            {
                Marshal.Copy(handles, 0, values, handles.Length);
                nint jobValue = values + 3 * nint.Size;
                Marshal.WriteIntPtr(jobValue, job);
                if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeHandleList, values, (nuint)(3 * nint.Size), 0, 0)
                    || !UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeJobList, jobValue, (nuint)nint.Size, 0, 0))
                    throw new Win32Exception();

                var startup = new StartupInfoEx
                {
                    StartupInfo = new StartupInfo
                    {
                        Size = (uint)Marshal.SizeOf<StartupInfoEx>(), Desktop = desktopPointer,
                        Flags = StartfUseShowWindow | StartfForceOffFeedback | StartfUseStdHandles,
                        Input = handles[0], Output = handles[1], Error = handles[2]
                    },
                    Attributes = attributes
                };
                const uint flags = CreateNoWindow | CreateUnicodeEnvironment | ExtendedStartupInfoPresent | CreateSuspended;
                if (!CreateProcessW(null, commandLinePointer, 0, 0, true, flags, environment,
                    startInfo.WorkingDirectory.Length == 0 ? null : startInfo.WorkingDirectory, in startup, out var created))
                    throw new Win32Exception();

                try
                {
                    input.DisposeLocalCopyOfClientHandle();
                    output.DisposeLocalCopyOfClientHandle();
                    error.DisposeLocalCopyOfClientHandle();
                    var process = Process.GetProcessById(created.ProcessId);
                    try
                    {
                        // Retain a handle even if the CLI exits as soon as its thread is resumed.
                        _ = process.SafeHandle;
                        if (ResumeThread(created.Thread) == uint.MaxValue) throw new Win32Exception();
                        return process;
                    }
                    catch
                    {
                        process.Dispose();
                        throw;
                    }
                }
                finally
                {
                    CloseHandle(created.Thread);
                    CloseHandle(created.Process);
                }
            }
            finally { DeleteProcThreadAttributeList(attributes); }
        }
        finally
        {
            if (desktopPointer != 0) Marshal.FreeHGlobal(desktopPointer);
            if (commandLinePointer != 0) Marshal.FreeHGlobal(commandLinePointer);
            Marshal.FreeHGlobal(values);
            Marshal.FreeHGlobal(attributes);
        }
    }

    internal static void AppendArgument(StringBuilder commandLine, string argument)
    {
        commandLine.Append(' ');
        if (argument.Length != 0 && !argument.Any(character => char.IsWhiteSpace(character) || character == '"'))
        {
            commandLine.Append(argument);
            return;
        }

        commandLine.Append('"');
        int slashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\')
            {
                slashes++;
                continue;
            }
            commandLine.Append('\\', character == '"' ? slashes * 2 + 1 : slashes).Append(character);
            slashes = 0;
        }
        commandLine.Append('\\', slashes * 2).Append('"');
    }

    public void Dispose()
    {
        nint job = Interlocked.Exchange(ref _job, 0);
        if (job != 0) CloseHandle(job);
        try { StandardInput.Dispose(); }
        finally
        {
            StandardOutput.Dispose();
            StandardError.Dispose();
            Process.Dispose();
            nint desktop = Interlocked.Exchange(ref _desktop, 0);
            if (desktop != 0) CloseDesktop(desktop);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public uint Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateJobObjectW(nint jobAttributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass,
        in JobObjectExtendedLimitInformation info, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value,
        nuint size, nint previousValue, nint returnSize);

    [LibraryImport("kernel32.dll")]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateProcessW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string? application, nint commandLine, nint processAttributes,
        nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, string environment,
        string? currentDirectory, in StartupInfoEx startupInfo, out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetThreadDesktop(uint thread);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadDesktop(nint desktop);

    [LibraryImport("user32.dll", EntryPoint = "CreateDesktopW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateDesktopW(string name, nint device, nint deviceMode, uint flags,
        uint desiredAccess, nint attributes);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseDesktop(nint desktop);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
