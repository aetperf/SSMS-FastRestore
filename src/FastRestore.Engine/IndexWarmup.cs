using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace FastRestore.Engine;

/// <summary>
/// Opens a backup through the ADBC C ABI to report the progress of its first open. The C# ADBC API creates and
/// initializes a database in one call, so the database cannot be polled while <c>DatabaseInit</c> indexes the backup.
/// Here <c>DatabaseInit</c> runs on a thread while <c>DatabaseGetOption("adbc.arpemsbackup.progress")</c> is polled
/// (ArpeMSBackup 0.4.0+, designed to be read concurrently). The driver saves the index at the end of the open: the
/// session opened next reads it back at once. Best effort: any failure here is left to that session to report.
/// </summary>
internal static class IndexWarmup
{
    private const int AdbcVersion110 = 1_001_000;
    /// <summary>AdbcStatusCode is a uint8_t: only the low byte of the return register is set.</summary>
    private const byte StatusOk = 0;

    // Slots of struct AdbcDriver (ADBC 1.1.0, one pointer each).
    private const int SlotRelease = 2;
    private const int SlotDatabaseInit = 3;
    private const int SlotDatabaseNew = 4;
    private const int SlotDatabaseSetOption = 5;
    private const int SlotDatabaseRelease = 6;
    private const int SlotDatabaseGetOption = 32;
    private const int DriverSlots = 128;

    private const string ProgressOption = "adbc.arpemsbackup.progress";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte DriverInitFn(int version, IntPtr driver, IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte DriverReleaseFn(IntPtr driver, IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte DatabaseFn(IntPtr database, IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte DatabaseSetOptionFn(IntPtr database, IntPtr key, IntPtr value, IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte DatabaseGetOptionFn(IntPtr database, IntPtr key, IntPtr value, ref UIntPtr length, IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ErrorReleaseFn(IntPtr error);

    /// <param name="report">Called with the JSON of each poll, from the calling thread.</param>
    private static readonly bool Debug = Environment.GetEnvironmentVariable("FASTRESTORE_ENGINE_DEBUG") == "1";

    private static void Trace(string message)
    {
        if (Debug) Console.Error.WriteLine("warmup: " + message);
    }

    public static void Run(string driverPath, IReadOnlyDictionary<string, string> options, Action<string> report, int pollMilliseconds = 500)
    {
        IntPtr module = LoadLibraryEx(driverPath, IntPtr.Zero, LoadWithAlteredSearchPath);
        Trace($"module {module}");
        if (module == IntPtr.Zero) return;
        IntPtr init = GetProcAddress(module, "AdbcDriverInit");
        Trace($"AdbcDriverInit {init}");
        if (init == IntPtr.Zero) return;

        IntPtr driver = Alloc(DriverSlots * IntPtr.Size);
        IntPtr database = Alloc(2 * IntPtr.Size);
        IntPtr error = Alloc(64);
        var strings = new List<IntPtr>();
        bool databaseCreated = false;
        try
        {
            int status = Marshal.GetDelegateForFunctionPointer<DriverInitFn>(init)(AdbcVersion110, driver, error);
            Trace($"driver init {status} {ErrorText(error)}");
            if (status != StatusOk) return;
            ReleaseError(error);

            var databaseNew = Function<DatabaseFn>(driver, SlotDatabaseNew);
            var setOption = Function<DatabaseSetOptionFn>(driver, SlotDatabaseSetOption);
            var databaseInit = Function<DatabaseFn>(driver, SlotDatabaseInit);
            var getOption = Function<DatabaseGetOptionFn>(driver, SlotDatabaseGetOption);
            if (databaseNew is null || setOption is null || databaseInit is null) return;

            status = databaseNew(database, error);
            Trace($"database new {status} {ErrorText(error)}; get option {(getOption is null ? "missing" : "present")}");
            if (status != StatusOk) return;
            databaseCreated = true;
            foreach (KeyValuePair<string, string> option in options)
            {
                if (setOption(database, Utf8(option.Key, strings), Utf8(option.Value, strings), error) != StatusOk)
                {
                    Trace($"set option {option.Key}: {ErrorText(error)}");
                    ReleaseError(error);
                    return;
                }
            }

            // DatabaseInit indexes the backup on its first open; its own error slot.
            IntPtr initError = Alloc(64);
            var thread = new Thread(() =>
            {
                int initStatus = databaseInit(database, initError);
                Trace($"database init {initStatus} {ErrorText(initError)}");
                ReleaseError(initError);
            }) { IsBackground = true, Name = "DatabaseInit" };
            thread.Start();

            IntPtr key = Utf8(ProgressOption, strings);
            IntPtr buffer = Alloc(4096);
            IntPtr pollError = Alloc(64);
            try
            {
                while (!thread.Join(pollMilliseconds))
                {
                    if (getOption is null) continue;
                    var length = new UIntPtr(4096);
                    int pollStatus = getOption(database, key, buffer, ref length, pollError);
                    if (pollStatus == StatusOk && length.ToUInt64() is > 1 and <= 4096)
                        report(Marshal.PtrToStringAnsi(buffer, (int)length.ToUInt64() - 1));
                    else
                    {
                        Trace($"get option {pollStatus} length {length} {ErrorText(pollError)}");
                        ReleaseError(pollError);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                Marshal.FreeHGlobal(pollError);
                Marshal.FreeHGlobal(initError);
            }
        }
        catch (Exception ex)
        {
            // Best effort: the regular open reports any problem.
            Trace(ex.ToString());
        }
        finally
        {
            if (databaseCreated) Function<DatabaseFn>(driver, SlotDatabaseRelease)?.Invoke(database, error);
            ReleaseError(error);
            Function<DriverReleaseFn>(driver, SlotRelease)?.Invoke(driver, error);
            ReleaseError(error);
            foreach (IntPtr s in strings) Marshal.FreeHGlobal(s);
            Marshal.FreeHGlobal(driver);
            Marshal.FreeHGlobal(database);
            Marshal.FreeHGlobal(error);
        }
    }

    private static string ErrorText(IntPtr error)
    {
        IntPtr message = Marshal.ReadIntPtr(error, 0);
        return message == IntPtr.Zero ? string.Empty : Marshal.PtrToStringAnsi(message) ?? string.Empty;
    }

    private static T? Function<T>(IntPtr driver, int slot) where T : Delegate
    {
        IntPtr pointer = Marshal.ReadIntPtr(driver, slot * IntPtr.Size);
        return pointer == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    /// <summary>struct AdbcError: message (0), vendor_code (8), sqlstate[5] (12), release (24).</summary>
    private static void ReleaseError(IntPtr error)
    {
        if (Marshal.ReadIntPtr(error, 0) == IntPtr.Zero) return;
        IntPtr release = Marshal.ReadIntPtr(error, 24);
        if (release != IntPtr.Zero) Marshal.GetDelegateForFunctionPointer<ErrorReleaseFn>(release)(error);
        for (int i = 0; i < 64; i++) Marshal.WriteByte(error, i, 0);
    }

    private static IntPtr Alloc(int bytes)
    {
        IntPtr p = Marshal.AllocHGlobal(bytes);
        for (int i = 0; i < bytes; i++) Marshal.WriteByte(p, i, 0);
        return p;
    }

    private static IntPtr Utf8(string value, List<IntPtr> owned)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        IntPtr p = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, p, bytes.Length);
        Marshal.WriteByte(p, bytes.Length, 0);
        owned.Add(p);
        return p;
    }

    private const uint LoadWithAlteredSearchPath = 0x00000008;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
}
