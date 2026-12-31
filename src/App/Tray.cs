using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace Trove
{
    public sealed class Tray : IDisposable
    {
        const int BalloonMs = 4000;
        readonly NotifyIcon icon;

        public Tray(IList<IMode> modes, IList<string> shortcuts, Action<ModeId> open, Autostart autostart, Action<bool> setPaused, Action exit)
        {
            var menu = new ContextMenuStrip();
            for (int i = 0; i < modes.Count; i++)
            {
                var id = modes[i].Id;
                menu.Items.Add(new ToolStripMenuItem(modes[i].Title + " 열기", null, (s, e) => open(id)) { ShortcutKeyDisplayString = shortcuts[i] });
            }
            menu.Items.Add(new ToolStripSeparator());

            var pause = new ToolStripMenuItem("기록 일시 중지") { CheckOnClick = true };
            pause.CheckedChanged += (s, e) =>
            {
                setPaused(pause.Checked);
                icon.Text = pause.Checked ? "Trove (기록 일시 중지)" : "Trove";
            };
            menu.Items.Add(pause);

            var startup = new ToolStripMenuItem("Windows 시작 시 실행");
            startup.Click += (s, e) => autostart.IsEnabled = !autostart.IsEnabled;
            menu.Items.Add(startup);
            menu.Opening += (s, e) => startup.Checked = autostart.IsEnabled;

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("종료", null, (s, e) => exit()));

            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("trove.ico"))
                icon = new NotifyIcon { Text = "Trove", Icon = new Icon(stream, SystemInformation.SmallIconSize), ContextMenuStrip = menu, Visible = true };
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) open(modes[0].Id); };
        }

        public void Notify(string text)
        {
            icon.ShowBalloonTip(BalloonMs, "Trove", text, ToolTipIcon.None);
        }

        public void Dispose()
        {
            // 숨기지 않고 끝나면 마우스를 올릴 때까지 트레이에 빈 아이콘이 남는다.
            icon.Visible = false;
            icon.Dispose();
        }
    }
}
