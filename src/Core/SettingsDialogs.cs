// The small themed dialogs: the base they share, and About.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ShaferWare.LabDashboard
{
    internal abstract class DarkDialog : Form
    {
        // colors come from the current look (light or dark, following Windows); see Theme.cs
        protected static Color Bg { get { return Theme.P.Bg; } }
        protected static Color ListBg { get { return Theme.P.ListBg; } }
        protected static Color Text1 { get { return Theme.P.Text; } }
        protected static Color Dim { get { return Theme.P.Dim; } }
        protected static Color Accent { get { return Theme.P.Accent; } }
        protected static Color Good { get { return Theme.P.Good; } }
        protected static Color Bad { get { return Theme.P.Bad; } }

        protected DarkDialog(string title, Icon icon, Size size)
        {
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            BackColor = Bg; ForeColor = Text1;
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = size;
            Theme.Track(this, true, () => OnLookChanged());
        }

        /// <summary>Called after Windows switched light/dark and the colors were moved over.</summary>
        protected virtual void OnLookChanged() { }

        protected ThemedButton NewButton(string text, int x, int y, int w = 90)
        {
            var b = new ThemedButton { Text = text, Location = new Point(x, y), Size = new Size(w, 28) };
            Controls.Add(b);
            return b;
        }

        protected Label NewLabel(string text, int x, int y, int w, int h, Color? color = null)
        {
            var l = new Label { Text = text, Location = new Point(x, y), Size = new Size(w, h), ForeColor = color ?? Text1 };
            Controls.Add(l);
            return l;
        }

        protected LinkLabel NewLink(string text, int x, int y)
        {
            var l = new LinkLabel { Text = text, Location = new Point(x, y), AutoSize = true, LinkColor = Accent, ActiveLinkColor = Accent, VisitedLinkColor = Accent };
            Controls.Add(l);
            return l;
        }
    }

    /// <summary>About: the name, who made it, the version and a link.</summary>
    internal sealed class AboutDialog : DarkDialog
    {
        private const int LogoW = 240;
        private readonly PictureBox _logo;

        public AboutDialog(Icon icon) : base("About " + Program.AppName, icon, new Size(300, 212))
        {
            StartPosition = FormStartPosition.CenterScreen;
            // ShaferWare wordmark (light one on light, dark one on dark), then the app's name and version under it
            _logo = new PictureBox { Location = new Point(8, 10), Size = new Size(LogoW, 72), SizeMode = PictureBoxSizeMode.CenterImage, Image = Theme.Wordmark(LogoW) };
            Controls.Add(_logo);
            var name = NewLabel(Program.AppName, 20, 88, 260, 30);
            name.Font = new Font("Segoe UI", 14f, FontStyle.Bold);
            NewLabel("Version " + BuildInfo.ShownVersion, 22, 120, 256, 20);
            var link = NewLink("https://shaferware.com", 22, 144);
            link.LinkClicked += (s, e) => Program.OpenUrl("https://shaferware.com");
            var ok = NewButton("OK", 190, 172);
            ok.Primary = true;
            ok.Click += (s, e) => Close();
            AcceptButton = ok; CancelButton = ok;
        }

        protected override void OnLookChanged() { _logo.Image = Theme.Wordmark(LogoW); }
    }
}
