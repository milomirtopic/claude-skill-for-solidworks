// Main.cs - entry point, global options, command registry.
//
// Usage: swauto.exe [global options] <command> [command args]
//   global options (anywhere on the line):
//     --workdir <dir>   folder for logs, snapshots, exports, saved parts
//                       (default: env SWAUTO_WORKDIR, else %LOCALAPPDATA%\solidworks-api-automation\work)
//     --out <dir>       a second folder where files may be written
//     --watchdog <s>    max seconds for one API call before the run is stopped (default 300)
//     --mingb <GB>      memory gate: minimum free system commit for modifying commands (default 12)
//     --maxswgb <GB>    optional limit for the private bytes of sldworks.exe during a build (default off)
//
// Adding a command: write a static method `public static int Name(string[] args)` in any class of any .cs file
// and mark it with [SwCommand("name", "one line of help")]. Compile that file together with the sources
// (scripts\build.ps1 -Extra myTask.cs). The registry below finds it by reflection.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

/// <summary>Marks a static method `int M(string[] args)` as a command of swauto.exe.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class SwCommandAttribute : System.Attribute
{
    public string Name;
    public string Help;
    /// <summary>false: the command runs without attaching to SOLIDWORKS.</summary>
    public bool NeedsSw = true;
    /// <summary>true: the command creates, opens or changes documents. Then the run is refused while a command or
    /// sketch is active in SOLIDWORKS or the memory gate fails, and the watchdog guards memory during the run.</summary>
    public bool Modifies = false;
    /// <summary>true: refuse while a command, PropertyManager or sketch is active (implied by Modifies).</summary>
    public bool NeedsIdle = false;
    /// <summary>Optional label for the command list (default: read / modifies / no SW).</summary>
    public string Tag = null;
    public SwCommandAttribute(string name, string help) { Name = name; Help = help; }
}

public static class Program
{
    class Cmd { public SwCommandAttribute A; public MethodInfo M; }

    [STAThread]
    public static int Main(string[] argv)
    {
        // ---- global options
        List<string> rest = new List<string>();
        string workDir = System.Environment.GetEnvironmentVariable("SWAUTO_WORKDIR");
        try
        {
            for (int i = 0; i < argv.Length; i++)
            {
                string a = argv[i];
                if (a == "--workdir") workDir = argv[++i];
                else if (a == "--out") Sw.OutDir = Path.GetFullPath(argv[++i]);
                else if (a == "--watchdog") Sw.WatchdogSec = int.Parse(argv[++i], Sw.IC);
                else if (a == "--mingb") Sw.MinFreeCommitGB = double.Parse(argv[++i], Sw.IC);
                else if (a == "--maxswgb") Sw.MaxSwPrivateGB = double.Parse(argv[++i], Sw.IC);
                else rest.Add(a);
            }
        }
        catch (Exception e) { Console.WriteLine("bad global option: " + e.Message); return 2; }
        if (string.IsNullOrEmpty(workDir))
            workDir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "solidworks-api-automation", "work");
        Sw.WorkDir = Path.GetFullPath(workDir);

        Dictionary<string, Cmd> cmds;
        try { cmds = Registry(); }
        catch (Exception e) { Console.WriteLine("command registry error: " + e.Message); return 2; }

        if (rest.Count == 0 || rest[0] == "help" || rest[0] == "--help" || rest[0] == "-h") { Usage(cmds); return 0; }
        string name = rest[0];
        Cmd c;
        if (!cmds.TryGetValue(name, out c)) { Console.WriteLine("unknown command '" + name + "'"); Usage(cmds); return 2; }
        string[] args = rest.GetRange(1, rest.Count - 1).ToArray();

        Directory.CreateDirectory(Sw.WorkDir);
        Sw.OpenLog(name);
        Sw.L("command: " + name + " " + string.Join(" ", args));
        Sw.L("work folder: " + Sw.WorkDir + (Sw.OutDir != null ? ", out folder: " + Sw.OutDir : ""));
        Sw.L("memory: " + Sw.MemNow());
        Sw.StartWatchdog();
        MessageFilter.Register();
        int rc;
        try { rc = Run(c, args); }
        catch (Exception e)
        {
            Exception x = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            if (x is SwFail) Sw.L("FAILED: " + x.Message);
            else Sw.L("FAILED: " + x);
            if (Sw.Dead) Sw.L("A COMException ended this run. Check SOLIDWORKS (is it still running? any dialog open? -> scripts\\dialogs.ps1).");
            rc = 1;
        }
        finally
        {
            Sw.GuardMemory = false;
            MessageFilter.Revoke();
        }
        Sw.L("exit code " + rc + ", " + Sw.MemNow());
        Sw.L("done " + DateTime.Now.ToString("s"));
        Sw.CloseLog();
        return rc;
    }

    /// <summary>Attach, check the preconditions of the command, run it. Exit codes: 0 ok, 1 failed, 2 usage,
    /// 3 watchdog (hung call), 4 memory gate / guard, 5 session busy.</summary>
    static int Run(Cmd c, string[] args)
    {
        {
            if (c.A.NeedsSw)
            {
                Sw.Connect();
                Sw.L("SOLIDWORKS revision " + Sw.Tm("RevisionNumber", delegate { return Sw.App.RevisionNumber(); }));
                Sw.RecordForeignDocs();
                if (c.A.Modifies || c.A.NeedsIdle)
                {
                    string why = SessionBusy();
                    if (why != null) { Sw.L("REFUSED: " + why); return 5; }
                }
                if (c.A.Modifies)
                {
                    string verdict;
                    bool ok = Sw.MemoryGateOk(out verdict);
                    Sw.L("memory gate: " + verdict);
                    if (!ok)
                    {
                        Sw.L("REFUSED: not enough free memory for a build. Close programs or documents, or restart SOLIDWORKS by hand " +
                             "(it only returns memory when it exits; 'exitidle' does that when no document is open).");
                        return 4;
                    }
                    Sw.GuardMemory = true;
                }
            }
            object r = c.M.Invoke(null, new object[] { args });
            return r is int ? (int)r : 0;
        }
    }

    /// <summary>Reason why the session must not be touched now, or null.</summary>
    public static string SessionBusy()
    {
        object done = Sw.TryProp(Sw.App, typeof(ISldWorks), "StartupProcessCompleted");
        if (done is bool && !(bool)done) return "SOLIDWORKS has not finished starting (StartupProcessCompleted = false)";
        int cid = 0; string pm = null; bool ui = false;
        Sw.Tv("GetRunningCommandInfo", delegate { Sw.App.GetRunningCommandInfo(out cid, out pm, out ui); });
        if (cid > 0 || ui)
            return "a command or PropertyManager is open in SOLIDWORKS (id " + cid + ", '" + pm + "'). The user must finish or cancel it first.";
        ModelDoc2 a = (ModelDoc2)Sw.Tm("ActiveDoc", delegate { return Sw.App.ActiveDoc; });
        if (a != null)
        {
            object sk = Sw.Tm("ActiveSketch of the active document", delegate { return a.SketchManager.ActiveSketch; });
            if (sk != null) return "a sketch is being edited in '" + a.GetTitle() + "'. The user must close it first.";
        }
        return null;
    }

    static Dictionary<string, Cmd> Registry()
    {
        Dictionary<string, Cmd> d = new Dictionary<string, Cmd>(StringComparer.OrdinalIgnoreCase);
        foreach (Type t in Assembly.GetExecutingAssembly().GetTypes())
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                object[] at = m.GetCustomAttributes(typeof(SwCommandAttribute), false);
                if (at.Length == 0) continue;
                SwCommandAttribute a = (SwCommandAttribute)at[0];
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != 1 || ps[0].ParameterType != typeof(string[]) || (m.ReturnType != typeof(int) && m.ReturnType != typeof(void)))
                    throw new Exception(t.Name + "." + m.Name + ": a [SwCommand] method must be 'static int Name(string[] args)'");
                if (d.ContainsKey(a.Name)) throw new Exception("command '" + a.Name + "' is defined twice");
                Cmd c = new Cmd(); c.A = a; c.M = m;
                d[a.Name] = c;
            }
        return d;
    }

    static void Usage(Dictionary<string, Cmd> cmds)
    {
        Console.WriteLine("swauto - drive a running SOLIDWORKS through its COM API");
        Console.WriteLine("usage: swauto.exe [--workdir dir] [--out dir] [--watchdog s] [--mingb GB] [--maxswgb GB] <command> [args]");
        Console.WriteLine("work folder: " + Sw.WorkDir);
        Console.WriteLine("commands:");
        List<string> names = new List<string>(cmds.Keys);
        names.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (string n in names)
        {
            SwCommandAttribute a = cmds[n].A;
            string tag = ("[" + (a.Tag != null ? a.Tag : !a.NeedsSw ? "no SW" : a.Modifies ? "modifies" : a.NeedsIdle ? "session" : "read") + "]").PadRight(10);
            Console.WriteLine(string.Format("  {0,-14} {1} {2}", n, tag, a.Help));
        }
    }

    [SwCommand("help", "list the commands", NeedsSw = false)]
    static int Help(string[] a) { Usage(Registry()); return 0; }
}

[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int dwCallType, IntPtr hTaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
    [PreserveSig] int RetryRejectedCall(IntPtr hTaskCallee, int dwTickCount, int dwRejectType);
    [PreserveSig] int MessagePending(IntPtr hTaskCallee, int dwTickCount, int dwPendingType);
}

/// <summary>OLE message filter: when SOLIDWORKS is busy it rejects incoming calls (RPC_E_CALL_REJECTED); this filter
/// tells COM to retry them for up to a minute instead of throwing. Works only on an STA thread ([STAThread]).</summary>
public class MessageFilter : IOleMessageFilter
{
    [DllImport("ole32.dll")]
    static extern int CoRegisterMessageFilter(IOleMessageFilter newFilter, out IOleMessageFilter oldFilter);

    public static void Register()
    {
        IOleMessageFilter old;
        try { CoRegisterMessageFilter(new MessageFilter(), out old); } catch { }
    }

    public static void Revoke()
    {
        IOleMessageFilter old;
        try { CoRegisterMessageFilter(null, out old); } catch { }
    }

    int IOleMessageFilter.HandleInComingCall(int callType, IntPtr caller, int tick, IntPtr info) { return 0; }   // SERVERCALL_ISHANDLED

    int IOleMessageFilter.RetryRejectedCall(IntPtr callee, int tick, int rejectType)
    {
        const int SERVERCALL_RETRYLATER = 2;
        if (rejectType == SERVERCALL_RETRYLATER && tick < 60000) return 250;   // retry after 250 ms
        return -1;                                                            // give up: the call throws
    }

    int IOleMessageFilter.MessagePending(IntPtr callee, int tick, int pendingType) { return 2; }                 // PENDINGMSG_WAITDEFPROCESS
}
