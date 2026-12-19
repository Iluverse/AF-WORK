using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AFWork.Core;

/// <summary>
/// Exécution « bac à sable léger » : la commande est lancée avec un jeton de niveau d'intégrité BAS
/// (même compte, mais Windows lui interdit d'écrire là où un processus normal a les droits :
/// profil, Documents, Program Files, registre HKCU…). Le dossier de travail reçoit une étiquette
/// « intégrité basse » pour rester modifiable. Ce n'est pas une isolation complète (lecture et réseau restent permis).
/// </summary>
public static class Isolation
{
    const uint TOKEN_DUPLICATE = 0x0002, TOKEN_QUERY = 0x0008, TOKEN_ASSIGN_PRIMARY = 0x0001, TOKEN_ADJUST_DEFAULT = 0x0080, TOKEN_ADJUST_SESSIONID = 0x0100;
    const int SecurityImpersonation = 2, TokenPrimary = 1, TokenIntegrityLevel = 25;
    const uint SE_GROUP_INTEGRITY = 0x20;
    const uint CREATE_NO_WINDOW = 0x08000000, CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    const int STARTF_USESTDHANDLES = 0x100;

    [StructLayout(LayoutKind.Sequential)] struct SID_AND_ATTRIBUTES { public IntPtr Sid; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct TOKEN_MANDATORY_LABEL { public SID_AND_ATTRIBUTES Label; }
    [StructLayout(LayoutKind.Sequential)] struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public bool bInheritHandle; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr h, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool DuplicateTokenEx(IntPtr tok, uint access, IntPtr attrs, int level, int type, out IntPtr newTok);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool ConvertStringSidToSid(string sid, out IntPtr psid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool SetTokenInformation(IntPtr tok, int cls, ref TOKEN_MANDATORY_LABEL info, int len);
    [DllImport("advapi32.dll", SetLastError = true)] static extern int GetLengthSid(IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr tok, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out IntPtr read, out IntPtr write, ref SECURITY_ATTRIBUTES sa, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(IntPtr h, int mask, int flags);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);

    /// <summary>Donne au dossier de travail l'étiquette « intégrité basse » (héritée), pour qu'un processus bas puisse y écrire.</summary>
    public static void LabelLow(string dir)
    {
        try
        {
            var psi = new ProcessStartInfo("icacls.exe", $"\"{dir}\" /setintegritylevel (OI)(CI)low /Q")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit(15000);
        }
        catch { }
    }

    /// <summary>Lance powershell avec le script donné en intégrité basse. Renvoie (code, stdout, stderr, délai dépassé).</summary>
    public static async Task<(int Code, string Out, string Err, bool TimedOut)> RunLowAsync(string script, string cwd, int timeoutSec, CancellationToken ct)
    {
        // le script doit être lisible par un processus bas : on l'écrit dans le dossier de travail (étiqueté bas)
        var tmp = Path.Combine(cwd, $".af-work-{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(tmp, script, new UTF8Encoding(true), ct);
        IntPtr proc = IntPtr.Zero, dup = IntPtr.Zero, sid = IntPtr.Zero;
        IntPtr outR = IntPtr.Zero, outW = IntPtr.Zero, errR = IntPtr.Zero, errW = IntPtr.Zero;
        var pi = new PROCESS_INFORMATION();
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID, out proc)) throw new Win32Exception();
            if (!DuplicateTokenEx(proc, 0x02000000, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out dup)) throw new Win32Exception();
            if (!ConvertStringSidToSid("S-1-16-4096", out sid)) throw new Win32Exception(); // Low Mandatory Level
            var tml = new TOKEN_MANDATORY_LABEL { Label = new SID_AND_ATTRIBUTES { Sid = sid, Attributes = SE_GROUP_INTEGRITY } };
            if (!SetTokenInformation(dup, TokenIntegrityLevel, ref tml, Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + GetLengthSid(sid))) throw new Win32Exception();

            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
            if (!CreatePipe(out outR, out outW, ref sa, 0) || !CreatePipe(out errR, out errW, ref sa, 0)) throw new Win32Exception();
            SetHandleInformation(outR, 1, 0);
            SetHandleInformation(errR, 1, 0);
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = STARTF_USESTDHANDLES, hStdOutput = outW, hStdError = errW, hStdInput = IntPtr.Zero };
            var exe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var cmd = new StringBuilder($"\"{exe}\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -File \"{tmp}\"");
            if (!CreateProcessAsUser(dup, null, cmd, IntPtr.Zero, IntPtr.Zero, true, CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT, IntPtr.Zero, cwd, ref si, out pi)) throw new Win32Exception();
            CloseHandle(outW); outW = IntPtr.Zero;
            CloseHandle(errW); errW = IntPtr.Zero;

            using var outStream = new FileStream(new SafeFileHandle(outR, true), FileAccess.Read); outR = IntPtr.Zero;
            using var errStream = new FileStream(new SafeFileHandle(errR, true), FileAccess.Read); errR = IntPtr.Zero;
            var oTask = new StreamReader(outStream, Encoding.UTF8).ReadToEndAsync();
            var eTask = new StreamReader(errStream, Encoding.UTF8).ReadToEndAsync();
            using var p = Process.GetProcessById(pi.dwProcessId);
            bool timedOut = false;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                try { await p.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { }
                    if (ct.IsCancellationRequested) throw;
                    timedOut = true;
                }
            }
            var o = await oTask.WaitAsync(TimeSpan.FromSeconds(5));
            var e = await eTask.WaitAsync(TimeSpan.FromSeconds(5));
            return (timedOut ? -1 : p.ExitCode, o, e.Replace(tmp, "commande"), timedOut);
        }
        finally
        {
            foreach (var h in new[] { outR, outW, errR, errW, pi.hProcess, pi.hThread, dup, proc }) if (h != IntPtr.Zero) CloseHandle(h);
            if (sid != IntPtr.Zero) LocalFree(sid);
            try { File.Delete(tmp); } catch { }
        }
    }
}
