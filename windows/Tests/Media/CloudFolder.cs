using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>
/// A folder whose files are only in a cloud, made with the same part of Windows that OneDrive uses. This program is the
/// cloud: it hands files over piece by piece, as slowly as a check likes, and remembers who wanted what.
/// </summary>
internal sealed unsafe class CloudFolder : IDisposable
{
    /// <summary>Somebody needed a part of a file that wasn't there.</summary>
    /// <param name="Asked">Somebody asked Windows to download it, instead of just reading.</param>
    public sealed record Request(string File, long From, long Length, bool Asked, string Who)
    {
        public override string ToString() => $"{File} from {From} for {Length}{(Asked ? ", asked for" : "")}, by {Who}";
    }

    /// <summary>How the folder treats somebody who reads a file. Most clouds use one of these two.</summary>
    public enum Policy : ushort { Progressive = 1, Full = 2 }

    public string Folder { get; }
    public ConcurrentQueue<Request> Requests { get; } = new();
    /// <summary>What Windows no longer wanted, and why.</summary>
    public ConcurrentQueue<string> Stopped { get; } = new();
    /// <summary>What went wrong between Windows and this program.</summary>
    public ConcurrentQueue<string> Trouble { get; } = new();
    public long Sent => Interlocked.Read(ref sent);
    private long sent;

    /// <summary>How many bytes go over at once, and how many milliseconds each of these pieces takes.</summary>
    public int Piece { get; set; } = 1 << 20;
    public int Wait { get; set; }
    /// <summary>No connection, so everything is refused.</summary>
    public bool Offline { get; set; }

    private readonly Callback* table;
    private readonly GCHandle self;
    private long connection;
    private bool connected;
    private readonly ConcurrentDictionary<Job, byte> jobs = new();
    private sealed record Job(long Transfer, long From, long To, CancellationTokenSource Stop);

    /// <param name="register">Tells Windows about the folder in another way than usual.</param>
    public CloudFolder(Policy policy = Policy.Progressive, Action<string>? register = null)
    {
        Folder = Directory.CreateTempSubdirectory("sve-cloud-").FullName;
        self = GCHandle.Alloc(this);
        table = (Callback*)NativeMemory.AllocZeroed(3, (nuint)sizeof(Callback));
        table[0] = new() { Type = 0, Call = (nint)(delegate* unmanaged[Stdcall]<Info*, Wanted*, void>)&Fetch };
        table[1] = new() { Type = 2, Call = (nint)(delegate* unmanaged[Stdcall]<Info*, Unwanted*, void>)&Cancel };
        table[2] = new() { Type = uint.MaxValue };
        try
        {
            if (register is not null) register(Folder);
            else
                fixed (char* path = Folder, name = "simple_video_editor tests", version = "1")
                {
                    var about = new Registration { Size = (uint)sizeof(Registration), Name = name, Version = version, Provider = new("4b0b8f0e-6d5f-4f0e-9a43-3c1c5d0e7a11") };
                    // All folders are complete, so that Windows never asks what is in them.
                    var rules = new Policies { Size = (uint)sizeof(Policies), Hydration = (ushort)policy, Population = 3 };
                    Must(CfRegisterSyncRoot(path, &about, &rules, 0), "register the folder");
                }
            Connect();
        }
        catch (DllNotFoundException) { throw new NotHere("This edition of Windows knows no folders in a cloud."); }
    }

    /// <summary>The cloud's program begins to answer.</summary>
    public void Connect()
    {
        long key;
        // Tell who reads, and which file.
        fixed (char* path = Folder) Must(CfConnectSyncRoot(path, table, (void*)GCHandle.ToIntPtr(self), 2 | 4, &key), "connect to the folder");
        (connection, connected) = (key, true);
    }

    /// <summary>The cloud's program ends, as when somebody closes OneDrive.</summary>
    public void Disconnect()
    {
        if (!connected) return;
        connected = false;
        Must(CfDisconnectSyncRoot(connection), "disconnect");
    }

    /// <summary>Puts a file into the folder that only looks as if it was there.</summary>
    /// <param name="film">Where its content really is.</param>
    public string Add(string name, string film)
    {
        var from = new FileInfo(film);
        fixed (char* called = name, content = film)
        {
            var file = new Placeholder
            {
                Name = called, Created = from.CreationTimeUtc.ToFileTimeUtc(), Accessed = from.LastAccessTimeUtc.ToFileTimeUtc(), Written = from.LastWriteTimeUtc.ToFileTimeUtc(),
                Changed = from.LastWriteTimeUtc.ToFileTimeUtc(), Attributes = 0x20, Size = from.Length,
                // Windows hands this back with every request.
                Identity = content, IdentityLength = (uint)film.Length * 2,
                Flags = 2,      // the cloud has the same version
            };
            uint done;
            fixed (char* path = Folder) Must(CfCreatePlaceholders(path, &file, 1, 1, &done), $"add {name}");
            Must(file.Result, $"add {name}");
        }
        return Path.Combine(Folder, name);
    }

    /// <summary>Takes a file off the disk again, as Windows does when space runs out. It stays in the folder.</summary>
    public static int Empty(string file)
    {
        using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        return CfDehydratePlaceholder(handle.DangerousGetHandle(), 0, -1, 0, null);
    }

    /// <summary>What was asked for since the last time, once nothing more comes.</summary>
    public List<Request> Take(int patience = 400)
    {
        for (var seen = -1; seen != Requests.Count; Thread.Sleep(patience)) seen = Requests.Count;
        var list = new List<Request>();
        while (Requests.TryDequeue(out var r)) list.Add(r);
        return list;
    }

    public void Dispose()
    {
        try { Disconnect(); } catch (InvalidOperationException e) { Check.Note(e.Message); }
        foreach (var job in jobs.Keys) job.Stop.Cancel();
        fixed (char* path = Folder) CfUnregisterSyncRoot(path);
        for (var left = 20; left > 0 && Directory.Exists(Folder); left--)
        {
            try { Directory.Delete(Folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        NativeMemory.Free(table);
        self.Free();
    }

    private static void Must(int result, string what)
    {
        if (result < 0) throw new InvalidOperationException($"Windows didn't {what}: 0x{result:X8} {Marshal.GetPInvokeErrorMessage(result & 0xFFFF)}");
    }

    // MARK: What Windows wants

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Fetch(Info* info, Wanted* wanted)
    {
        var folder = (CloudFolder)GCHandle.FromIntPtr((nint)info->Context).Target!;
        var film = new string((char*)info->Identity, 0, (int)info->IdentityLength / 2);
        var who = info->Process is null || info->Process->Image is null ? "somebody" : Path.GetFileName(new string(info->Process->Image));
        folder.Requests.Enqueue(new(Path.GetFileName(new string(info->Path)), wanted->From, wanted->Length, (wanted->Flags & 2) != 0, who));
        var answer = new Answer { Size = (uint)sizeof(Answer), Type = 0, Connection = info->Connection, Transfer = info->Transfer, Request = info->Request };
        var job = new Job(info->Transfer, wanted->From, Math.Min(info->FileSize, wanted->From + wanted->Length), new());
        folder.jobs[job] = 0;
        Task.Factory.StartNew(() => folder.Serve(film, answer, job), TaskCreationOptions.LongRunning);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Cancel(Info* info, Unwanted* unwanted)
    {
        var folder = (CloudFolder)GCHandle.FromIntPtr((nint)info->Context).Target!;
        folder.Stopped.Enqueue($"{Path.GetFileName(new string(info->Path))} from {unwanted->From} for {unwanted->Length}{(unwanted->Flags == 0 ? "" : $", reason {unwanted->Flags}")}");
        foreach (var job in folder.jobs.Keys)
            if (job.Transfer == info->Transfer && unwanted->From < job.To && (unwanted->Length < 0 || job.From < unwanted->From + unwanted->Length)) job.Stop.Cancel();
    }

    private void Serve(string film, Answer answer, Job job)
    {
        try
        {
            using var content = File.OpenHandle(film, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[Piece];
            for (var at = job.From; at < job.To && !job.Stop.IsCancellationRequested;)
            {
                if (Wait > 0) job.Stop.Token.WaitHandle.WaitOne(Wait);
                if (job.Stop.IsCancellationRequested) return;
                var part = buffer.AsSpan(0, (int)Math.Min(buffer.Length, job.To - at));
                var data = new Data { Size = (uint)sizeof(Data), From = at, Length = part.Length };
                if (Offline) (data.Status, data.Length) = (unchecked((int)0xC000CF11), job.To - at);
                else for (var got = 0; got < part.Length;) got += RandomAccess.Read(content, part[got..], at + got) is > 0 and var n ? n : throw new EndOfStreamException(film);
                int result;
                fixed (byte* b = buffer)
                {
                    if (!Offline) data.Buffer = b;
                    result = CfExecute(&answer, &data);
                }
                // Windows refuses a piece that was on its way when the download was stopped, and tells us about the stop a moment later.
                if (result < 0 && job.Stop.Token.WaitHandle.WaitOne(1000)) return;
                if (result < 0) { Trouble.Enqueue($"0x{result:X8} for {Path.GetFileName(film)} at {at}"); return; }
                if (Offline) return;
                Interlocked.Add(ref sent, part.Length);
                at += part.Length;
            }
        }
        catch (Exception e) { Trouble.Enqueue($"{e.GetType().Name}: {e.Message}"); }
        finally { jobs.TryRemove(job, out _); }
    }

    // MARK: The part of Windows for this, as cfapi.h describes it

#pragma warning disable CS0649      // Windows fills in what looks unused here
    private struct Registration { public uint Size; public char* Name, Version; public void* Root; public uint RootLength; public void* File; public uint FileLength; public Guid Provider; }
    private struct Policies { public uint Size; public ushort Hydration, HydrationMore, Population, PopulationMore; public uint InSync, HardLinks, Management; }
    private struct Callback { public uint Type; public nint Call; }

    private struct Placeholder
    {
        public char* Name;
        public long Created, Accessed, Written, Changed;
        public uint Attributes;
        public long Size;
        public void* Identity;
        public uint IdentityLength, Flags;
        public int Result;
        public long Usn;
    }

    private struct Info
    {
        public uint Size;
        public long Connection;
        public void* Context;
        public char* VolumeId, Volume;
        public uint VolumeNumber;
        public long RootId;
        public void* Root;
        public uint RootLength;
        public long FileId, FileSize;
        public void* Identity;
        public uint IdentityLength;
        public char* Path;
        public long Transfer;
        public byte Priority;
        public void* Correlation;
        public Process* Process;
        public long Request;
    }

    private struct Process { public uint Size, Id; public char* Image, Package, App, Command; public uint Session; }

    [StructLayout(LayoutKind.Explicit)]
    private struct Wanted
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(8)] public uint Flags;
        [FieldOffset(16)] public long From;
        [FieldOffset(24)] public long Length;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Unwanted
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(8)] public uint Flags;
        [FieldOffset(16)] public long From;
        [FieldOffset(24)] public long Length;
    }

    private struct Answer { public uint Size, Type; public long Connection, Transfer; public void* Correlation, Status; public long Request; }

    [StructLayout(LayoutKind.Explicit)]
    private struct Data
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(8)] public uint Flags;
        [FieldOffset(12)] public int Status;
        [FieldOffset(16)] public byte* Buffer;
        [FieldOffset(24)] public long From;
        [FieldOffset(32)] public long Length;
    }
#pragma warning restore CS0649

    [DllImport("cldapi.dll")] private static extern int CfRegisterSyncRoot(char* folder, Registration* about, Policies* rules, uint flags);
    [DllImport("cldapi.dll")] private static extern int CfUnregisterSyncRoot(char* folder);
    [DllImport("cldapi.dll")] private static extern int CfConnectSyncRoot(char* folder, Callback* table, void* context, uint flags, long* key);
    [DllImport("cldapi.dll")] private static extern int CfDisconnectSyncRoot(long key);
    [DllImport("cldapi.dll")] private static extern int CfCreatePlaceholders(char* folder, Placeholder* files, uint count, uint flags, uint* done);
    [DllImport("cldapi.dll")] private static extern int CfDehydratePlaceholder(nint file, long from, long length, uint flags, void* overlapped);
    [DllImport("cldapi.dll")] private static extern int CfExecute(Answer* answer, Data* data);
}
