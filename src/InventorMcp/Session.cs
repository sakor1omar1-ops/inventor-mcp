using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace InventorMcp;

/// <summary>
/// Owns the connection to Inventor and the one thread that talks to it.
/// - Attach, never launch: creating "Inventor.Application" starts a second, hidden Inventor.
/// - One STA thread: COM pointers must not hop threads, and Inventor runs one call at a time.
/// - A message filter retries calls Inventor rejects while it is busy, instead of failing at once.
/// </summary>
public sealed class Session
{
    readonly Func<object> factory;
    readonly Func<object, Constants> loadConstants;
    readonly Func<object, Constants, ApiIndex> buildIndex;
    readonly BlockingCollection<Action> queue = new();
    readonly object gate = new();
    Task? inflight;
    DateTime inflightSince;

    public dynamic? App { get; private set; }
    public Constants K { get; private set; } = new(Constants.Fallback());
    public Refs Refs { get; } = new();
    ApiIndex? api;
    public ApiIndex ApiIndex => api ??= buildIndex(Connect(), K);

    public Session(Func<object>? factory = null, Func<object, Constants>? loadConstants = null,
                   Func<object, Constants, ApiIndex>? buildIndex = null)
    {
        this.factory = factory ?? Attach;
        this.loadConstants = loadConstants ?? TypeLib.LoadConstants;
        this.buildIndex = buildIndex ?? TypeLib.BuildIndex;
        var thread = new Thread(Loop) { IsBackground = true, Name = "inventor-sta" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    void Loop()
    {
        if (OperatingSystem.IsWindows()) MessageFilter.Register();
        foreach (var work in queue.GetConsumingEnumerable()) work();
    }

    // -- on the STA thread -----------------------------------------------------------------

    public dynamic Connect()
    {
        if (App is null)
        {
            App = factory();
            K = loadConstants(App);
            api = null;
        }
        return App;
    }

    T Guarded<T>(Func<Session, T> fn)
    {
        try
        {
            Connect();
            return fn(this);
        }
        catch (InventorError) { throw; }
        catch (Exception e) when (Com.Failed(e))
        {
            if (Errors.Gone.Contains(Errors.HResult(e))) App = null; // reattach on the next call
            throw new InventorError(Errors.Describe(e));
        }
    }

    // -- from any thread -------------------------------------------------------------------

    /// <summary>Queue work for the STA thread. Refuses while an earlier call still runs: a COM call in
    /// flight cannot be cancelled, and silently queueing behind it would hide the problem.</summary>
    public Task<T> Submit<T>(Func<Session, T> fn)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (inflight is { IsCompleted: false })
                throw new InventorError(
                    $"Inventor is still working on the previous request ({(DateTime.UtcNow - inflightSince).TotalSeconds:0} s so far). " +
                    "It may be waiting on a dialog: ask the user to look at the Inventor window, then retry.");
            inflight = done.Task;
            inflightSince = DateTime.UtcNow;
        }
        queue.Add(() =>
        {
            try { done.SetResult(Guarded(fn)); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    public T Run<T>(Func<Session, T> fn, double timeoutSeconds = 120)
    {
        var task = Submit(fn);
        if (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(timeoutSeconds)))
            throw new InventorError(Errors.Timeout(timeoutSeconds));
        return task.GetAwaiter().GetResult();   // rethrows the original exception, not an AggregateException
    }

    // -- attaching ---------------------------------------------------------------------------

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    static extern int CLSIDFromProgID(string progId, out Guid clsid);

    [DllImport("oleaut32.dll")]
    static extern int GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object? obj);

    /// <summary>Late-bound handle to the Inventor the user already has open. Never starts one.</summary>
    public static object Attach()
    {
        if (!OperatingSystem.IsWindows())
            throw new InventorError("This server must run on Windows, on the same PC as Autodesk Inventor.");
        if (CLSIDFromProgID("Inventor.Application", out var clsid) != 0)
            throw new InventorError("Autodesk Inventor is not installed on this PC (its COM class is not registered).");
        if (GetActiveObject(ref clsid, IntPtr.Zero, out var app) != 0 || app is null)
            throw new InventorError("Inventor is not running (or still starting). Ask the user to start Inventor and open " +
                                    "their document, then retry. If Inventor runs as administrator, start it normally.");
        return app;
    }
}

/// <summary>Retries calls Inventor rejects while busy (RPC_E_CALL_REJECTED) for up to 30 s.</summary>
[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int callType, IntPtr caller, int tickCount, IntPtr interfaceInfo);
    [PreserveSig] int RetryRejectedCall(IntPtr callee, int tickCount, int rejectType);
    [PreserveSig] int MessagePending(IntPtr callee, int tickCount, int pendingType);
}

sealed class MessageFilter : IOleMessageFilter
{
    [DllImport("ole32.dll")]
    static extern int CoRegisterMessageFilter(IOleMessageFilter? filter, out IOleMessageFilter? previous);

    static MessageFilter? instance; // keep it alive for the life of the thread

    public static void Register()
    {
        instance = new MessageFilter();
        CoRegisterMessageFilter(instance, out _);
    }

    public int HandleInComingCall(int callType, IntPtr caller, int tickCount, IntPtr interfaceInfo) => 0;  // SERVERCALL_ISHANDLED
    public int RetryRejectedCall(IntPtr callee, int tickCount, int rejectType) =>
        rejectType == 2 && tickCount < 30_000 ? 250 : -1;                                                 // retry in 250 ms
    public int MessagePending(IntPtr callee, int tickCount, int pendingType) => 2;                        // PENDINGMSG_WAITDEFPROCESS
}
