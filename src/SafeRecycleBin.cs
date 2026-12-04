using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AICleaner;

internal static class SafeRecycleBin
{
    internal const int Abort = unchecked((int)0x80004004);
    private const uint RecycleIfPossible = 0x80;
    private const uint Silent = 0x0004, NoConfirmMkDir = 0x0200, NoErrorUi = 0x0400, NoConnectedElements = 0x2000;
    private const uint RecycleOnDelete = 0x00080000, EarlyFailure = 0x00100000, AddUndoRecord = 0x20000000;
    private static readonly Guid FileOperationClass = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    internal static bool MayRecycle(uint flags) => (flags & RecycleIfPossible) != 0;
    internal static bool HasReceipt(int result, bool hasRecycledItem) => result >= 0 && hasRecycledItem;

    internal static bool MatchesShellPath(string expected, string actual)
    {
        if (string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase)) return true;
        // For long paths, SIGDN_FILESYSPATH can return DOS 8.3 names. Expand only the Shell response.
        const string prefix = @"\\?\";
        if (expected.Length < 260 || expected.Length + prefix.Length >= 32767 ||
            actual.Length < 4 || !char.IsAsciiLetter(expected[0]) || expected[1] != ':' || expected[2] != '\\' ||
            !actual.StartsWith(expected[..3], StringComparison.OrdinalIgnoreCase) || !actual.Contains('~'))
            return false;
        foreach (string part in actual[3..].Split('\\'))
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny([':', '/', '*', '?', '"', '<', '>', '|', '\0']) >= 0) return false;

        string expectedExtended = prefix + expected;
        var expanded = new StringBuilder(expectedExtended.Length + 1);
        uint length = GetLongPathNameW(prefix + actual, expanded, (uint)expanded.Capacity);
        return length == expectedExtended.Length &&
            string.Equals(expanded.ToString(), expectedExtended, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetLongPathNameW(string path, StringBuilder result, uint capacity);

    // The Shell identifies objects by name. Check the frozen target again in its pre-operation callback.
    internal static void Move(string path, Action validateTarget)
    {
        RunSta(() =>
        {
            validateTarget();
            var type = Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!;
            var op = (IFileOperation)Activator.CreateInstance(type)!;
            IShellItem? item = null;
            try
            {
                Guid iid = typeof(IShellItem).GUID;
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item));
                var sink = new RecycleProgressSink(path, validateTarget);
                op.SetOperationFlags(Silent | NoConfirmMkDir | NoErrorUi | NoConnectedElements | RecycleOnDelete | EarlyFailure | AddUndoRecord);
                op.DeleteItem(item, sink);
                try { op.PerformOperations(); }
                catch (COMException ex) when (sink.Failure != null)
                {
                    throw new IOException(sink.Failure, ex);
                }
                op.GetAnyOperationsAborted(out bool aborted);
                if (aborted || !sink.Confirmed)
                    throw new IOException(sink.Failure ?? "Windows did not confirm that this item entered the Recycle Bin.");
                GC.KeepAlive(sink);
            }
            finally
            {
                if (item != null) Marshal.ReleaseComObject(item);
                Marshal.ReleaseComObject(op);
            }
        });
    }

    internal static void RunSta(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) { action(); return; }
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); } catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true, Name = "AI Cleaner Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid iid, out IShellItem item);

    // Shell32 IFileOperation vtable, including the slots preceding DeleteItem and PerformOperations.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IRecycleProgress sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr window);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item, IntPtr name, IntPtr sink);
        void RenameItems(IntPtr items, IntPtr name);
        void MoveItem(IShellItem item, IShellItem destination, IntPtr name, IntPtr sink);
        void MoveItems(IntPtr items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, IntPtr name, IntPtr sink);
        void CopyItems(IntPtr items, IShellItem destination);
        void DeleteItem(IShellItem item, IRecycleProgress sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem destination, uint attributes, IntPtr name, IntPtr templateName, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItem
{
    void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    void GetAttributes(uint mask, out uint attributes);
    void Compare(IShellItem other, uint hint, out int order);
}

[ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IRecycleProgress
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr name);
    [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created);
    [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr name);
    [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr name, int result, IntPtr created);
    [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr name);
    [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr name, int result, IntPtr created);
    [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
    [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IntPtr created);
    [PreserveSig] int PreNewItem(uint flags, IntPtr destination, IntPtr name);
    [PreserveSig] int PostNewItem(uint flags, IntPtr destination, IntPtr name, IntPtr templateName, uint attributes, int result, IntPtr created);
    [PreserveSig] int UpdateProgress(uint total, uint done);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class RecycleProgressSink : IRecycleProgress
{
    private readonly string expectedPath;
    private readonly Action validateTarget;
    private bool approved;
    internal bool Confirmed { get; private set; }
    internal string? Failure { get; private set; }

    internal RecycleProgressSink(string path, Action validation) { expectedPath = path; validateTarget = validation; }
    public int PreDeleteItem(uint flags, IShellItem item)
    {
        try
        {
            if (!SafeRecycleBin.MayRecycle(flags)) throw new IOException("Recycle Bin unavailable for this item.");
            item.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out var actual);
            if (!SafeRecycleBin.MatchesShellPath(expectedPath, actual))
                throw new IOException("Shell selected a different item.");
            validateTarget();
            approved = true;
            return 0;
        }
        catch (Exception ex) { Failure = ex.Message; return SafeRecycleBin.Abort; }
    }

    public int PostDeleteItem(uint flags, IShellItem item, int result, IntPtr created)
    {
        Confirmed = approved && SafeRecycleBin.HasReceipt(result, created != IntPtr.Zero);
        if (Confirmed) return 0;
        Failure ??= $"No Recycle Bin receipt (HRESULT 0x{result:X8}).";
        return SafeRecycleBin.Abort;
    }

    public int StartOperations() => 0;
    public int FinishOperations(int result) => 0;
    public int PreRenameItem(uint f, IntPtr i, IntPtr n) => SafeRecycleBin.Abort;
    public int PostRenameItem(uint f, IntPtr i, IntPtr n, int r, IntPtr c) => 0;
    public int PreMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n) => SafeRecycleBin.Abort;
    public int PostMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n, int r, IntPtr c) => 0;
    public int PreCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n) => SafeRecycleBin.Abort;
    public int PostCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n, int r, IntPtr c) => 0;
    public int PreNewItem(uint f, IntPtr d, IntPtr n) => SafeRecycleBin.Abort;
    public int PostNewItem(uint f, IntPtr d, IntPtr n, IntPtr t, uint a, int r, IntPtr c) => 0;
    public int UpdateProgress(uint total, uint done) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}
