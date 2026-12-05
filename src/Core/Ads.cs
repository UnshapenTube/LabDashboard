// ShaferWare ads in the free version (step 1.7). Trial and Pro never show one and never download the list.
// Design: docs\Plan-of-Procedure.md, "Step 1.7 design: ShaferWare ads (free version)".
//
// - The list comes from https://shaferware.com/labdashboard/ads.json (start, then every 24 hours) and is kept
//   with its pictures in %LOCALAPPDATA%\ShaferWare\LabDashboard\ads\, so ads show offline. One ad is inside the
//   exe for a PC that has never downloaded a list.
// - Privacy: a plain GET with User-Agent "LabDashboard/<version>". No ID, no cookies, nothing about the PC.
//   The log holds only ad ids and counts.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    internal sealed class Ad
    {
        public string Id = "", Title = "", Link = "", Image = "", Trigger = "";
        public double Weight = 1;
        public DateTime? Start, End;          // whole days, both included
        public string File;                   // the cached picture; null = the picture inside the exe
        public bool BuiltIn { get { return File == null; } }
        public bool InDates(DateTime today) { return (!Start.HasValue || today.Date >= Start.Value) && (!End.HasValue || today.Date <= End.Value); }
    }

    internal static class Ads
    {
        static Ads() { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }

        public const string ListUrl = "https://shaferware.com/labdashboard/ads.json";
        /// <summary>Where "Remove ads: LabDashboard Pro" goes: the same page as the License page's Buy Pro button.</summary>
        public const string ProPage = Edition.BuyPage;
        public const int MaxPictureBytes = 2 * 1024 * 1024, MaxListBytes = 256 * 1024;
        public static readonly string[] Triggers = { "cpu_hot", "disk_full", "internet_down" };

        /// <summary>The cache folder (a test points it at a scratch folder).</summary>
#if DEBUG
        internal static string Dir = DefaultDir();
#else
        internal static string Dir { get { return DefaultDir(); } }   // customer build: fixed, nothing to set
#endif
        private static string DefaultDir() { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShaferWare", "LabDashboard", "ads"); }

        private static readonly Ad BuiltInAd = new Ad { Id = "shaferware-websites", Title = "ShaferWare websites", Link = "https://shaferware.com", Weight = 1 };
        private static volatile List<Ad> _current;       // null = no downloaded list yet
        private static readonly Random Rng = new Random();

        /// <summary>The ads to pick from: the downloaded list, or the one built-in ad when there is no list yet.</summary>
        public static List<Ad> Current { get { return _current ?? new List<Ad> { BuiltInAd }; } }
        public static bool HaveList { get { return _current != null; } }

        // ------------------------------------------------------------------ settings

        /// <summary>Test build only (never in the customer build, the template or the README): [ads] test_url = http://127.0.0.1:PORT
        /// makes the list and the pictures come from a test server on this PC. Anything else is ignored.</summary>
        public static Uri TestBase()
        {
#if DEBUG
            string raw;
            try { raw = Common.Ini.Str(Common.Ini.ReadSections(IniFile.FilePath), "ads.test_url", "").Trim(); } catch { return null; }
            if (raw.Length == 0) return null;
            Uri u;
            bool ok = Uri.TryCreate(raw.TrimEnd('/') + "/", UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttp && (u.Host == "127.0.0.1" || u.Host == "localhost");
            if (!ok) { Log.Write("ads: test_url ignored (only http://127.0.0.1 or http://localhost is accepted)"); return null; }
            return u;
#else
            return null;   // the customer build has no test switch
#endif
        }

        /// <summary>The list and the pictures come only from https://shaferware.com (or the test server on this PC).</summary>
        private static bool Allowed(Uri u, Uri testBase)
        {
            if (testBase != null) return u.Scheme == Uri.UriSchemeHttp && u.Host == testBase.Host && u.Port == testBase.Port;
            return u.Scheme == Uri.UriSchemeHttps && (u.Host == "shaferware.com" || u.Host == "www.shaferware.com");
        }

        // ------------------------------------------------------------------ the list

        private static readonly Regex IdOk = new Regex("^[a-z0-9][a-z0-9._-]{0,63}$");

        /// <summary>Reads an ad list. Entries that break a rule are left out, with the reason in skipped.</summary>
        internal static List<Ad> Parse(string json, List<string> skipped)
        {
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("ads") || !(root["ads"] is object[])) throw new Exception("not an ad list");
            var list = new List<Ad>();
            foreach (var o in (object[])root["ads"])
            {
                var d = o as Dictionary<string, object>;
                if (d == null) { skipped.Add("(entry): not an ad"); continue; }
                Func<string, string> s = k => d.ContainsKey(k) && d[k] != null ? Convert.ToString(d[k], CultureInfo.InvariantCulture).Trim() : "";
                var ad = new Ad { Id = s("id"), Title = s("title"), Link = s("link"), Image = s("image"), Trigger = s("trigger").ToLowerInvariant() };
                string name = IdOk.IsMatch(ad.Id) ? ad.Id : "(entry " + (list.Count + skipped.Count + 1) + ")";
                if (!IdOk.IsMatch(ad.Id)) { skipped.Add(name + ": id missing or not plain (a-z, 0-9, - . _)"); continue; }
                if (list.Any(x => x.Id == ad.Id)) { skipped.Add(name + ": same id twice"); continue; }
                Uri link;
                if (!Uri.TryCreate(ad.Link, UriKind.Absolute, out link) || link.Scheme != Uri.UriSchemeHttps) { skipped.Add(name + ": link isn't https"); continue; }
                if (ad.Trigger.Length > 0 && !Triggers.Contains(ad.Trigger)) { skipped.Add(name + ": unknown trigger"); continue; }
                double w;
                if (s("weight").Length > 0) { if (!double.TryParse(s("weight"), NumberStyles.Float, CultureInfo.InvariantCulture, out w) || w < 0 || w > 1000) { skipped.Add(name + ": bad weight"); continue; } ad.Weight = w; }
                bool badDate = false;
                foreach (var k in new[] { "start", "end" })
                {
                    if (s(k).Length == 0) continue;
                    DateTime day;
                    if (!DateTime.TryParseExact(s(k), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) { badDate = true; break; }
                    if (k == "start") ad.Start = day; else ad.End = day;
                }
                if (badDate) { skipped.Add(name + ": bad start or end date (use 2026-12-31)"); continue; }
                list.Add(ad);
            }
            return list;
        }

        /// <summary>PNG or JPEG, by its first bytes. null = neither.</summary>
        internal static string PictureType(byte[] b)
        {
            if (b == null || b.Length < 8) return null;
            if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "png";
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpg";
            return null;
        }

        private static string CheckPicture(byte[] b)
        {
            if (b.Length > MaxPictureBytes) return "picture is over 2 MB";
            if (PictureType(b) == null) return "picture isn't PNG or JPEG";
            try { using (var ms = new MemoryStream(b)) using (var img = Image.FromStream(ms)) { if (img.Width < 16 || img.Height < 16 || img.Width > 4096 || img.Height > 4096) return "picture has an odd size"; } }
            catch { return "picture can't be opened"; }
            return null;
        }

        // ------------------------------------------------------------------ the cache

        private static string FindPicture(string id)
        {
            foreach (var ext in new[] { ".png", ".jpg" }) { var p = Path.Combine(Dir, id + ext); if (System.IO.File.Exists(p)) return p; }
            return null;
        }

        /// <summary>Loads the last good list and its pictures from the cache folder. False = there is none.</summary>
        public static bool LoadCache()
        {
            try
            {
                string listPath = Path.Combine(Dir, "ads.json");
                if (!System.IO.File.Exists(listPath)) return false;
                var skipped = new List<string>();
                var ads = Parse(System.IO.File.ReadAllText(listPath, Encoding.UTF8), skipped);
                var ok = new List<Ad>();
                foreach (var ad in ads)
                {
                    string p = FindPicture(ad.Id);
                    if (p == null) continue;
                    try { if (CheckPicture(System.IO.File.ReadAllBytes(p)) != null) continue; } catch { continue; }
                    ad.File = p; ok.Add(ad);
                }
                _current = ok;
                return true;
            }
            catch (Exception ex) { Log.Write("ads: the saved list can't be read (" + ex.Message + ")"); return false; }
        }

        /// <summary>GET with nothing about the PC in it. Redirects are followed by hand, and only to an allowed address.</summary>
        private static byte[] Get(Uri url, Uri testBase, int maxBytes)
        {
            for (int hop = 0; hop < 4; hop++)
            {
                if (!Allowed(url, testBase)) throw new InvalidDataException("address not allowed");
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET"; req.Timeout = 15000; req.ReadWriteTimeout = 15000;
                req.AllowAutoRedirect = false;
                req.UserAgent = "LabDashboard/" + Program.Version;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        string to = resp.Headers["Location"];
                        if (string.IsNullOrEmpty(to)) throw new InvalidDataException("redirect with no address");
                        url = new Uri(url, to);
                        continue;
                    }
                    if (resp.ContentLength > maxBytes) throw new InvalidDataException("too big");
                    using (var st = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        var buf = new byte[16384]; int n;
                        while ((n = st.Read(buf, 0, buf.Length)) > 0)
                        {
                            ms.Write(buf, 0, n);
                            if (ms.Length > maxBytes) throw new InvalidDataException("too big");
                        }
                        return ms.ToArray();
                    }
                }
            }
            throw new InvalidDataException("too many redirects");
        }

        public enum RefreshResult { Ok, Failed, NetworkDown }

        /// <summary>Downloads the list and the pictures and makes them the current ads. Any failure keeps the last good copy.</summary>
        public static RefreshResult Refresh()
        {
            Uri testBase = TestBase();
            Uri listUrl = testBase != null ? new Uri(testBase, "ads.json") : new Uri(ListUrl);
            string json; List<Ad> ads; var skipped = new List<string>();
            try
            {
                json = Encoding.UTF8.GetString(Get(listUrl, testBase, MaxListBytes));
                if (json.Length > 0 && json[0] == '﻿') json = json.Substring(1);
                ads = Parse(json, skipped);
            }
            catch (WebException ex)
            {
                var hr = ex.Response as HttpWebResponse;
                if (hr != null) { Log.Write("ads: list not updated (HTTP " + (int)hr.StatusCode + "); keeping the last good copy"); return RefreshResult.Failed; }
                Log.Write("ads: list not updated (no connection: " + ex.Status + "); keeping the last good copy");
                return RefreshResult.NetworkDown;
            }
            catch (Exception ex) { Log.Write("ads: list not updated (" + ex.Message + "); keeping the last good copy"); return RefreshResult.Failed; }

            try
            {
                Directory.CreateDirectory(Dir);
                int kept = 0;
                var good = new List<Ad>();
                foreach (var ad in ads)
                {
                    string why = null; byte[] pic = null;
                    Uri img;
                    if (!Uri.TryCreate(ad.Image, UriKind.Absolute, out img)) why = "picture address missing";
                    else
                    {
                        // test server: a shaferware.com picture address is asked from the test server by its file name
                        if (testBase != null && !Allowed(img, testBase) && Allowed(img, null)) img = new Uri(testBase, Path.GetFileName(img.AbsolutePath));
                        if (!Allowed(img, testBase)) why = "picture isn't on shaferware.com (https)";
                        else
                        {
                            try { pic = Get(img, testBase, MaxPictureBytes); why = CheckPicture(pic); }
                            catch (InvalidDataException ex) { why = ex.Message == "too big" ? "picture is over 2 MB" : "picture: " + ex.Message; }
                            catch (WebException ex)
                            {
                                // the picture didn't arrive: the copy from last time is kept if there is one
                                var hr = ex.Response as HttpWebResponse;
                                if (FindPicture(ad.Id) != null) { kept++; good.Add(ad); continue; }
                                why = "picture not downloaded (" + (hr != null ? "HTTP " + (int)hr.StatusCode : "no connection") + ")";
                            }
                        }
                    }
                    if (why != null) { skipped.Add(ad.Id + ": " + why); continue; }
                    foreach (var ext in new[] { ".png", ".jpg" }) { var old = Path.Combine(Dir, ad.Id + ext); if (System.IO.File.Exists(old)) System.IO.File.Delete(old); }
                    System.IO.File.WriteAllBytes(Path.Combine(Dir, ad.Id + "." + PictureType(pic)), pic);
                    good.Add(ad);
                }
                // pictures of ads that left the list
                foreach (var f in Directory.GetFiles(Dir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if ((ext == ".png" || ext == ".jpg") && !good.Any(a => a.Id == Path.GetFileNameWithoutExtension(f))) System.IO.File.Delete(f);
                }
                System.IO.File.WriteAllText(Path.Combine(Dir, "ads.json"), json, new UTF8Encoding(false));
                LoadCache();
                foreach (var s in skipped) Log.Write("ads: skipped " + s);
                var now = Current;
                Log.Write("ads: list updated: " + now.Count(a => a.Trigger.Length == 0) + " in the rotation, " + now.Count(a => a.Trigger.Length > 0) + " triggered, " + skipped.Count + " skipped"
                          + (kept > 0 ? ", " + kept + " kept from last time" : ""));
                return RefreshResult.Ok;
            }
            catch (Exception ex) { Log.Write("ads: list not saved (" + ex.Message + "); keeping the last good copy"); return RefreshResult.Failed; }
        }

        // ------------------------------------------------------------------ picking and links

        /// <summary>One ad for this slot: a waiting trigger's ad first, otherwise one from the rotation, by weight.</summary>
        public static Ad Pick(DateTime now, AdTriggers triggers, Random rng = null)
        {
            var ads = Current.Where(a => a.InDates(now)).ToList();
            if (triggers != null)
            {
                string t = triggers.Take(now, name => ads.Any(a => a.Trigger == name));
                if (t != null) return ads.First(a => a.Trigger == t);
            }
            var pool = ads.Where(a => a.Trigger.Length == 0 && a.Weight > 0).ToList();
            if (pool.Count == 0) return null;
            double roll = (rng ?? Rng).NextDouble() * pool.Sum(a => a.Weight);
            foreach (var a in pool) { roll -= a.Weight; if (roll < 0) return a; }
            return pool[pool.Count - 1];
        }

        /// <summary>The ad's link with the tags that let the site count clicks from the app (no ID, nobody is tracked).</summary>
        public static string ClickUrl(Ad ad)
        {
            string link = ad.Link, frag = "";
            int hash = link.IndexOf('#');
            if (hash >= 0) { frag = link.Substring(hash); link = link.Substring(0, hash); }
            Uri u;
            if (!link.Contains("?") && Uri.TryCreate(link, UriKind.Absolute, out u) && u.AbsolutePath == "/" && !link.EndsWith("/")) link += "/";   // https://shaferware.com -> https://shaferware.com/
            string tags = "utm_source=labdashboard&utm_medium=ad&utm_campaign=" + Uri.EscapeDataString(ad.Id);
            return link + (link.Contains("?") ? (link.EndsWith("?") || link.EndsWith("&") ? "" : "&") : "?") + tags + frag;
        }

        public static byte[] PictureBytes(Ad ad)
        {
            if (!ad.BuiltIn) return System.IO.File.ReadAllBytes(ad.File);
            using (var st = typeof(Ads).Assembly.GetManifestResourceStream("ads.builtin.png"))
            using (var ms = new MemoryStream()) { st.CopyTo(ms); return ms.ToArray(); }
        }
    }

    /// <summary>Triggered ads: cpu_hot, disk_full, internet_down. Each shows at most once a day (kept in the cache
    /// folder, so a restart doesn't show it again).</summary>
    internal sealed class AdTriggers
    {
        private readonly object _gate = new object();
        private readonly HashSet<string> _waiting = new HashSet<string>();
        private readonly Dictionary<string, DateTime> _shown = new Dictionary<string, DateTime>();
        private DateTime? _hotSince;
        private DateTime _nextDisk = DateTime.MinValue;
        private static string StatePath { get { return Path.Combine(Ads.Dir, "shown.txt"); } }

        public AdTriggers()
        {
            try
            {
                if (!File.Exists(StatePath)) return;
                foreach (var line in File.ReadAllLines(StatePath))
                {
                    var p = line.Split('=');
                    DateTime day;
                    if (p.Length == 2 && DateTime.TryParseExact(p[1].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day)) _shown[p[0].Trim()] = day;
                }
            }
            catch { }
        }

        private bool ShownToday(string name, DateTime now) { DateTime d; return _shown.TryGetValue(name, out d) && d.Date == now.Date; }

        /// <summary>Something happened (called as often as it is true). Waits for the next ad slot unless it already showed today.</summary>
        public void Raise(string name, DateTime now)
        {
            lock (_gate)
            {
                if (ShownToday(name, now) || !_waiting.Add(name)) return;
            }
            Log.Write("ad: trigger " + name + " (its ad takes the next ad slot)");
        }

        /// <summary>CPU temperature at or above the cap for 2 minutes in a row.</summary>
        public void Cpu(float? temp, double cap, DateTime now)
        {
            if (!temp.HasValue || temp.Value < cap) { _hotSince = null; return; }
            if (!_hotSince.HasValue) _hotSince = now;
            if ((now - _hotSince.Value).TotalSeconds >= 120) Raise("cpu_hot", now);
        }

        /// <summary>Any fixed drive 90% full or more (looked at once a minute).</summary>
        public void Disks(DateTime now, Func<IEnumerable<double>> usedFractions = null)
        {
            if (now < _nextDisk) return;
            _nextDisk = now.AddSeconds(60);
            try { if ((usedFractions ?? FixedDrives)().Any(f => f >= 0.90)) Raise("disk_full", now); } catch { }
        }

        private static IEnumerable<double> FixedDrives()
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                double used;
                try { if (d.DriveType != DriveType.Fixed || !d.IsReady || d.TotalSize <= 0) continue; used = 1.0 - (double)d.TotalFreeSpace / d.TotalSize; }
                catch { continue; }
                yield return used;
            }
        }

        /// <summary>The trigger whose ad shows now, or null. has(name) = the list has an ad for it today.</summary>
        public string Take(DateTime now, Func<string, bool> has)
        {
            string take = null;
            lock (_gate)
            {
                _waiting.RemoveWhere(n => ShownToday(n, now));
                foreach (var n in Ads.Triggers) if (_waiting.Contains(n) && has(n)) { take = n; break; }
                if (take == null) return null;
                _waiting.Remove(take); _shown[take] = now.Date;
                try
                {
                    Directory.CreateDirectory(Ads.Dir);
                    File.WriteAllLines(StatePath, _shown.Select(kv => kv.Key + "=" + kv.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray());
                }
                catch { }
            }
            return take;
        }
    }

    /// <summary>The ad ladder (decided Dec 3): the free version alternates PC stats and an ad, and gets one step
    /// harder each day after the trial ends, then stays at the top step. A restart doesn't reset it, and setting
    /// the PC clock back never lowers the step below the highest one already reached.</summary>
    internal static class AdLadder
    {
        /// <summary>THE table: seconds of stats, then seconds of ad. Row 1 = day 1 of the free version; the last
        /// row is used from that day on. Change the steps here only.</summary>
        public static readonly double[][] Steps =
        {
            new double[] { 20, 10 },
            new double[] { 15, 15 },
            new double[] { 10, 20 },
            new double[] {  5, 25 },
        };
        public static double StatsSeconds(int step) { return Steps[Clamp(step) - 1][0]; }
        public static double AdSeconds(int step) { return Steps[Clamp(step) - 1][1]; }
        private static int Clamp(int step) { return Math.Max(1, Math.Min(Steps.Length, step)); }

        private const string DateFmt = "yyyy-MM-dd";
        private static string StatePath { get { return Path.Combine(Ads.Dir, "ladder.txt"); } }
        private static readonly object Gate = new object();
        private static DateTime _checked = DateTime.MinValue; private static int _step = 1; private static string _lastNote;

        /// <summary>Today's step (1 = day 1), looked up again every 30 seconds. Only called in the free version.</summary>
        public static int Step(DateTime now)
        {
            lock (Gate)
            {
                if (_checked != DateTime.MinValue && Math.Abs((now - _checked).TotalSeconds) < 30) return _step;
                _checked = now;
                string note;
                try { _step = Compute(out note); }
                catch (Exception ex) { note = "ads: ladder check failed (" + ex.Message + "); step " + _step + " kept"; }
                if (note != _lastNote) { _lastNote = note; Log.Write(note); }
                return _step;
            }
        }
#if DEBUG
        internal static void Forget() { lock (Gate) { _checked = DateTime.MinValue; _lastNote = null; } }   // tests
#endif

        private static int Compute(out string note)
        {
            // Test build only (never in the customer build, the template or the README): [ads] test_free_day = N
#if DEBUG
            double test = -1;
            try { test = Common.Ini.Num(Common.Ini.ReadSections(IniFile.FilePath), "ads.test_free_day", -1); } catch { }
            if (test >= 1)
            {
                int ts = Clamp((int)Math.Floor(test));
                note = "ads: ladder day " + (int)Math.Floor(test) + " (test_free_day): step " + ts + ", stats " + StatsSeconds(ts) + " s, ad " + AdSeconds(ts) + " s";
                return ts;   // the saved record is neither read nor changed
            }
#endif

            DateTime today = Edition.Today.Date;
            DateTime? firstSeen = null; int top = 0;
            if (File.Exists(StatePath))
                foreach (var line in File.ReadAllLines(StatePath))
                {
                    var p = line.Split('='); if (p.Length != 2) continue;
                    DateTime d; int n;
                    if (p[0].Trim() == "first_free" && DateTime.TryParseExact(p[1].Trim(), DateFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) firstSeen = d;
                    else if (p[0].Trim() == "top_step" && int.TryParse(p[1].Trim(), out n)) top = Clamp(n);
                }
            bool save = false;
            if (!firstSeen.HasValue || firstSeen.Value > today) { if (!firstSeen.HasValue) { firstSeen = today; save = true; } }
            // day 1 = the day after the trial's last day (from the trial record). With a damaged record, or a clock
            // that was set back, the first day this PC was seen as free counts instead - whichever gives more days.
            DateTime? since = Edition.FreeSince;
            int day = Math.Max(1, (today - firstSeen.Value).Days + 1);
            if (since.HasValue) day = Math.Max(day, (today - since.Value).Days + 1);
            int step = Clamp(day);
            bool held = top > step;                    // the clock went back: the highest step reached stays
            if (step > top) { top = step; save = true; }
            if (save)
            {
                try
                {
                    Directory.CreateDirectory(Ads.Dir);
                    File.WriteAllLines(StatePath, new[] { "first_free=" + firstSeen.Value.ToString(DateFmt, CultureInfo.InvariantCulture), "top_step=" + top });
                }
                catch { }
            }
            note = "ads: ladder day " + day + ": step " + top + (held ? " (the highest step reached is kept)" : "") + ", stats " + StatsSeconds(top) + " s, ad " + AdSeconds(top) + " s";
            return top;
        }
    }

    /// <summary>When an ad shows: free version only. Stats and ad simply alternate at the lengths of today's step
    /// of the ad ladder. Never while something else holds the screen (an alert, zoom, touch calibration): the ad
    /// waits for that to end.</summary>
    internal sealed class AdSchedule
    {
        public enum Change { None, Started, Ended }
        public Ad Showing { get; private set; }
        public DateTime Until { get; private set; }
        /// <summary>The ladder step the ad on screen was started at.</summary>
        public int ShownStep { get; private set; }
        private DateTime? _statsSince;      // when the stats came back (or the free version started)

        /// <summary>Called on every pass of the main loop. step = today's ladder step (1 = day 1).</summary>
        public Change Tick(DateTime now, bool free, bool blocked, int step, Func<Ad> pick)
        {
            if (Showing != null)
            {
                if (free && now < Until) return Change.None;
                Showing = null; _statsSince = now;
                return Change.Ended;
            }
            if (!free) { _statsSince = null; return Change.None; }   // trial or Pro: nothing, ever
            if (!_statsSince.HasValue) _statsSince = now;
            if (blocked || (now - _statsSince.Value).TotalSeconds < AdLadder.StatsSeconds(step)) return Change.None;
            var ad = pick();
            if (ad == null) { _statsSince = now; return Change.None; }
            Showing = ad; ShownStep = step; Until = now.AddSeconds(AdLadder.AdSeconds(step));
            return Change.Started;
        }
    }

    /// <summary>Keeps the ad list fresh on its own thread: at start, then every 24 hours (an hour after a failed
    /// try). Only in the free version, so trial and Pro send nothing.</summary>
    internal sealed class AdLoader
    {
        private readonly AdTriggers _triggers;
        private readonly Thread _thread;
        private readonly AutoResetEvent _kick = new AutoResetEvent(false);
        private volatile bool _stop;

        public AdLoader(AdTriggers triggers)
        {
            _triggers = triggers;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Ad list" };
            _thread.Start();
        }

        public void Stop() { _stop = true; _kick.Set(); }

        private void Loop()
        {
            DateTime next = DateTime.MinValue; bool loaded = false;
            while (!_stop)
            {
                try
                {
                    if (Edition.IsFree)
                    {
                        if (!loaded) { loaded = true; if (Ads.LoadCache()) Log.Write("ads: " + Ads.Current.Count + " saved ads ready"); else Log.Write("ads: no saved list yet; the built-in ad is used until one is downloaded"); }
                        if (DateTime.Now >= next)
                        {
                            var r = Ads.Refresh();
                            next = DateTime.Now.AddHours(r == Ads.RefreshResult.Ok ? 24 : 1);
                            if (r == Ads.RefreshResult.NetworkDown) _triggers.Raise("internet_down", DateTime.Now);
                        }
                    }
                }
                catch (Exception ex) { Log.Write("ads: " + ex.Message); next = DateTime.Now.AddHours(1); }
                _kick.WaitOne(60000);
            }
        }
    }

    /// <summary>The ad on screen: the picture scaled to fit, a small "Ad" tag top-right and the "Remove ads" line
    /// along the bottom (the pictures keep both spots clear).</summary>
    internal sealed class AdPage : Page
    {
        public const string RemoveText = "Remove ads: LabDashboard Pro";
        private const float BottomLine = 32;      // design pixels (800x480)
        public Ad Current;
        private string _loadedId; private Bitmap _picture;

        public override string Key { get { return "ad"; } }
        public override string Title { get { return "Ad"; } }
        public override Color Accent { get { return Common.Palette.DIM; } }
        public override List<RectangleF> Regions() { return new List<RectangleF>(); }

        /// <summary>True when a tap or click at this screen point is on the "Remove ads" line.</summary>
        public static bool OnRemoveLine(float x, float y, int width, int height)
        {
            float sc = Math.Min(width / 800f, height / 480f);
            float oy = (height - 480 * sc) / 2f;
            return (y - oy) / sc >= 480 - BottomLine;
        }

        public override Bitmap Render(int width, int height, DateTime now)
        {
            var ad = Current;
            if (ad != null && (_picture == null || _loadedId != ad.Id + "|" + ad.File))
            {
                if (_picture != null) { _picture.Dispose(); _picture = null; }
                try { using (var ms = new MemoryStream(Ads.PictureBytes(ad))) using (var img = Image.FromStream(ms)) _picture = new Bitmap(img); }
                catch (Exception ex) { Log.Write("ad: picture of " + ad.Id + " can't be opened (" + ex.Message + ")"); }
                _loadedId = ad.Id + "|" + ad.File;
            }
            var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Common.Palette.BG);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float sc = Math.Min(width / 800f, height / 480f);
                float ox = (width - 800 * sc) / 2f, oy = (height - 480 * sc) / 2f;
                if (_picture != null)
                {
                    float f = Math.Min(800f * sc / _picture.Width, 480f * sc / _picture.Height);
                    float pw = _picture.Width * f, ph = _picture.Height * f;
                    g.DrawImage(_picture, new RectangleF(ox + (800 * sc - pw) / 2, oy + (480 * sc - ph) / 2, pw, ph));
                }
                else if (ad != null) Gfx.Text(g, ox, oy, 800 * sc, 480 * sc, ad.Title, 28 * sc, Color.White, StringAlignment.Center, true);

                // "Ad" tag, top-right
                var tag = new RectangleF(ox + (800 - 8 - 38) * sc, oy + 8 * sc, 38 * sc, 20 * sc);
                using (var path = Round(tag, 4 * sc))
                using (var back = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
                using (var edge = new Pen(Color.FromArgb(150, 255, 255, 255), Math.Max(1f, sc)))
                { g.FillPath(back, path); g.DrawPath(edge, path); }
                Gfx.Text(g, tag.X, tag.Y, tag.Width, tag.Height, "Ad", 12 * sc, Color.White, StringAlignment.Center, true);

                // "Remove ads" line, along the bottom edge
                var line = new RectangleF(ox, oy + (480 - 26) * sc, 800 * sc, 26 * sc);
                using (var back = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillRectangle(back, line);
                Gfx.Text(g, line.X, line.Y, line.Width, line.Height, RemoveText, 13 * sc, Color.FromArgb(225, 230, 236), StringAlignment.Center);
            }
            return bmp;
        }

        private static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
