# Only once: whom would Windows' Restart Manager close for an update? It is only asked here, and closes nothing.
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
[Desk]::Limit(120)
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class Manager
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Info
    {
        public int Id; public uint StartLow, StartHigh;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Kind, Status; public uint Session; public int Restartable;
    }
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr app, uint services, string[] service);
    [DllImport("rstrtmgr", CharSet = CharSet.Unicode)] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] Info[] all, out uint reasons);
    [DllImport("rstrtmgr")] static extern int RmEndSession(uint session);
    [DllImport("kernel32")] public static extern uint GetConsoleProcessList([Out] uint[] ids, uint count);
    public static List<string> Users(string[] files)
    {
        var found = new List<string>();
        var error = RmStartSession(out var session, 0, new StringBuilder(64));
        if (error == 0) error = RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, null);
        var all = new Info[40]; uint count = 40;
        if (error == 0) error = RmGetList(session, out _, ref count, all, out var why);
        if (error != 0) found.Add("error " + error); else for (var i = 0; i < count; i++) found.Add($"{all[i].Name} (process {all[i].Id}, kind {all[i].Kind})");
        RmEndSession(session);
        return found;
    }
}
'@
$folder = "$env:LOCALAPPDATA\Programs\simple_video_editor"
$files = (Get-ChildItem $folder -Recurse -File).FullName
function Ask($when) { "$when`: $(([Manager]::Users($files) -join '; ') -replace '^$', 'nobody')" }
"This is process $PID. Kinds: 1 a window, 3 a service, 4 Explorer, 5 a console program, 1000 critical."
Get-Process simple_video_editor -ErrorAction Ignore | Stop-Process; Start-Sleep 1
Ask 'With the app closed'
[Desk]::Offered('.mp4').Count
Ask 'After asking what "Open with" offers'
[GC]::Collect(); [GC]::WaitForPendingFinalizers(); Start-Sleep 1
Ask 'After tidying up'
$ids = [uint[]]::new(60)
$count = [Manager]::GetConsoleProcessList($ids, 60)
"In the same console as this process: $(($ids | Select-Object -First $count | ForEach-Object { "$((Get-Process -Id $_ -ErrorAction Ignore).ProcessName) $_" }) -join ', ')"
