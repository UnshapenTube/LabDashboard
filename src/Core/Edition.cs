// The seam between the free part (src\Core) and the Pro part (src\Pro).
//
// The free part builds and runs on its own: PC stats, the ads, and the Pro screens listed with a lock.
// The official LabDashboard build also compiles in the Pro part, which hands the app one IProModule
// (ProHook.Find). Everything the free part needs from Pro goes through the interfaces in this file:
// which screens are open, the Pro screens' pages and pollers, their tray items and their Settings pages.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;

namespace ShaferWare.LabDashboard
{
    /// <summary>What the Pro part gives the app. null (Edition.Pro) = this is the free-only build.</summary>
    internal interface IProModule
    {
        // ---- which screens are open
        /// <summary>May this Pro screen be shown and edited now (a license, or the running trial)?</summary>
        bool IsUnlocked(string key);
        /// <summary>Open only because of the trial (it gets a small "Trial" tag).</summary>
        bool IsTrialScreen(string key);
        /// <summary>The free version now (no license, no trial): the ads show.</summary>
        bool IsFree { get; }
        /// <summary>"12 days" while the trial runs, otherwise null.</summary>
        string TrialDaysText { get; }
        /// <summary>One line for the log at start: "pro", "trial, 12 days left" or "free".</summary>
        string StateText { get; }
        /// <summary>Today (a test can move it).</summary>
        DateTime Today { get; }
        /// <summary>The first day after the trial, when that is known.</summary>
        DateTime? FreeSince { get; }

        // ---- is a screen set up?
        bool IsSetUp(string key);
        string SetUpNote(string key);

        // ---- start
        /// <summary>Command-line switches of the Pro part (connection tests). True = it was one, and it is done.</summary>
        bool RunCommand(List<string> args);
        /// <summary>--preview: the Pro screens' preview pictures. pcFrame = the PC stats picture, with its title.</summary>
        void Preview(LabDashboardSettings rc, Bitmap pcFrame, DateTime now);
        /// <summary>A Pro screen filled with sample data (no server is asked).</summary>
        Page SamplePage(string key, LabDashboardSettings rc, out double progress);

        // ---- the three places the Pro part plugs in
        IProRuntime StartRuntime(LabDashboardSettings rc);
        IProTray AttachTray(ITrayHost host);
        IProSettings OpenSettings(SettingsForm form);
    }

    /// <summary>The Pro screens while the app runs: their pages, and the pollers that fill them. Used by the worker thread.</summary>
    internal interface IProRuntime
    {
        /// <summary>The Pro screens by key.</summary>
        IDictionary<string, Page> Pages { get; }
        /// <summary>Pro screens that can't show yet (no real address, or a token or key is missing).</summary>
        HashSet<string> NotSetUp { get; }
        /// <summary>Which pollers are on, for the log.</summary>
        string Pollers { get; }
        /// <summary>The Pro part of the "starting ..." log line.</summary>
        string StartText { get; }
        /// <summary>False = this screen is switched off in its own settings (hidden, and no requests).</summary>
        bool IsOn(string key);
        /// <summary>Settings were saved, or the license changed: read them again.</summary>
        void Reload(LabDashboardSettings rc);
        /// <summary>Ask the servers again at the next Tick (after sleep).</summary>
        void ResetTimers();
        /// <summary>Once per frame: fetch what is due and hand the pages their newest numbers.</summary>
        void Tick(DateTime now);
        void Stop();
    }

    /// <summary>What the Pro part may ask of the tray.</summary>
    internal interface ITrayHost
    {
        void RequestReload();
        void ShowSettingsPage(string page);
        void Balloon(string text);
        HashSet<string> NotSetUp { get; }
    }

    /// <summary>The Pro part's tray menu items and its once-a-minute look at the license.</summary>
    internal interface IProTray
    {
        /// <summary>Tools menu, first items: the connection tests and the console links.</summary>
        void AddTools(ToolStripMenuItem tools);
        /// <summary>Tools menu, right after "SysDash Layout Editor...".</summary>
        void AddLayoutTools(ToolStripMenuItem tools);
        /// <summary>Advanced menu, after "Open log folder".</summary>
        void AddAdvanced(ToolStripMenuItem advanced);
        /// <summary>Just before the menu opens: grey what can't be used now.</summary>
        void RefreshMenu();
        /// <summary>The tray icon is up: start the timer.</summary>
        void Start();
        /// <summary>Look at the license now (also run by the timer).</summary>
        void Tick();
    }

    /// <summary>The Pro part's pages in the Settings window.</summary>
    internal interface IProSettings
    {
        /// <summary>The boxes of one Pro screen's page. True = it added the "How do I set this up?" link itself.</summary>
        bool BuildFields(SettingsForm.Builder b, string key);
        Panel BuildLicensePage();
        /// <summary>The License page came to the front.</summary>
        void LicensePageOpened();
    }

    /// <summary>The Pro part fills this in (src\Pro\ProModule.cs). Without it, Find returns null.</summary>
    internal static partial class ProHook
    {
        static partial void Register(ref IProModule module);
        public static IProModule Find() { IProModule m = null; Register(ref m); return m; }
    }

    /// <summary>Free or Pro: the one place the free part asks.</summary>
    internal static class Edition
    {
        /// <summary>PC stats is always free.</summary>
        public const string FreeScreen = "pc";
        /// <summary>Where "Buy Pro" goes.</summary>
        public const string BuyPage = "https://shaferware.com/labdashboard/";
        public const string ProOnlyNote = "Available in LabDashboard Pro.";

        /// <summary>The Pro part, or null in the free-only build.</summary>
        public static readonly IProModule Pro = ProHook.Find();
        public static bool HasPro { get { return Pro != null; } }

        public static bool IsUnlocked(string key)
        {
            if (string.Equals(key, FreeScreen, StringComparison.OrdinalIgnoreCase)) return true;
            return Pro != null && Pro.IsUnlocked(key);
        }
        public static bool IsTrialScreen(string key) { return Pro != null && Pro.IsTrialScreen(key); }
        public static bool IsFree { get { return Pro == null || Pro.IsFree; } }
        public static string TrialDaysText { get { return Pro != null ? Pro.TrialDaysText : null; } }
        public static string StateText { get { return Pro != null ? Pro.StateText : "free (free-only build)"; } }
        public static DateTime Today { get { return Pro != null ? Pro.Today : DateTime.Today; } }
        public static DateTime? FreeSince { get { return Pro != null ? Pro.FreeSince : null; } }
        public static bool IsSetUp(string key) { return Pro == null || Pro.IsSetUp(key); }
        public static string SetUpNote(string key) { return Pro != null ? Pro.SetUpNote(key) : ""; }
    }

    /// <summary>What kind of build this is, and the day it was built (stamped in by LabDashboard.csproj).</summary>
    internal static class BuildInfo
    {
#if DEBUG
        /// <summary>The test build: test switches work and test-signed licenses are accepted. Never given to customers.</summary>
        public const bool TestBuild = true;
#else
        public const bool TestBuild = false;
#endif
        public const string DateFmt = "yyyy-MM-dd";
        /// <summary>The UTC day this exe was built. null = no stamp (then no license gives Pro).</summary>
        public static readonly DateTime? Date = ReadDate();

        /// <summary>The version as shown to people: "0.10.0", or "0.10.0 (test build)". The free-only build says so.</summary>
        public static string VersionText { get { return ShownVersion + (TestBuild ? " (test build)" : ""); } }
        /// <summary>The version for About and the tray menu: "0.11.0", or "0.11.0 Free" in the free-only build.</summary>
        public static string ShownVersion { get { return Program.Version + (Edition.HasPro ? "" : " Free"); } }

        private static DateTime? ReadDate()
        {
            try
            {
                foreach (AssemblyMetadataAttribute a in typeof(BuildInfo).Assembly.GetCustomAttributes(typeof(AssemblyMetadataAttribute), false))
                {
                    DateTime d;
                    if (a.Key == "BuildDate" && DateTime.TryParseExact(a.Value, DateFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return d;
                }
            }
            catch { }
            return null;
        }
    }
}
