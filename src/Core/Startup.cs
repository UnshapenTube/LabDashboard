// "Start with Windows" for LabDashboard: an elevated logon task in Task Scheduler.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace ShaferWare.LabDashboard
{
    /// <summary>"Start with Windows": an elevated logon task, same one install.bat makes
    /// (an elevated app can't use the Startup folder or Run key without a UAC prompt).</summary>
    internal static class Startup
    {
        public const string TaskName = "LabDashboard";
        private const string SysDashTask = "ShaferWare SysDash";
        private static string DnsShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "ShaferWare DNS Monitor.lnk"); }
        }

        public static bool IsEnabled() { string o; return Schtasks("/Query /TN \"" + TaskName + "\"", out o) == 0; }

        public static bool Enable(out string error)
        {
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string exe = Application.ExecutablePath;
            Func<string, string> X = System.Security.SecurityElement.Escape;
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Shows ShaferWare SysDash and DNS Monitor on the VoCore screen.</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + X(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + X(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>7</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + X(exe) + "</Command><WorkingDirectory>" + X(Program.Dir.TrimEnd('\\')) + "</WorkingDirectory></Exec></Actions>\r\n" +
"</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "LabDashboard-task.xml");
            try
            {
                File.WriteAllText(tmp, xml, System.Text.Encoding.Unicode);
                int rc = Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tmp + "\" /F", out error);
                return rc == 0;
            }
            catch (Exception ex) { error = ex.Message; return false; }
            finally { try { File.Delete(tmp); } catch { } }
        }

        public static bool Disable(out string error)
        {
            return Schtasks("/Delete /TN \"" + TaskName + "\" /F", out error) == 0;
        }

        /// <summary>SysDash / DNS Monitor still set to start at logon? (they'd fight over the screen)</summary>
        public static List<string> OthersAtLogon()
        {
            var list = new List<string>();
            string o;
            if (Schtasks("/Query /TN \"" + SysDashTask + "\"", out o) == 0) list.Add("SysDash");
            if (File.Exists(DnsShortcut)) list.Add("DNS Monitor");
            return list;
        }

        public static void RemoveOthers()
        {
            string o;
            Schtasks("/Delete /TN \"" + SysDashTask + "\" /F", out o);
            try { if (File.Exists(DnsShortcut)) File.Delete(DnsShortcut); } catch (Exception ex) { Log.Write("could not remove DNS Monitor shortcut: " + ex.Message); }
        }

        private static int Schtasks(string args, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    string so = p.StandardOutput.ReadToEnd(), se = p.StandardError.ReadToEnd();
                    p.WaitForExit(10000);
                    output = (se.Length > 0 ? se : so).Trim();
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { output = ex.Message; return -1; }
        }
    }
}
