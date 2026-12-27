using System;
using System.Drawing;
using System.Windows.Forms;

namespace VPNClient.Services
{
    public class TrayService : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _vpnItem;
        private readonly ToolStripMenuItem _zapretItem;

        public TrayService(Action onOpen, Action onToggleVpn, Action onToggleZapret, Action onExit)
        {
            _menu = new ContextMenuStrip();

            var openItem = new ToolStripMenuItem("Открыть", null, (_, _) => onOpen());
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);

            _vpnItem = new ToolStripMenuItem("VPN", null, (_, _) => onToggleVpn());
            _zapretItem = new ToolStripMenuItem("Zapret", null, (_, _) => onToggleZapret());

            _menu.Items.Add(openItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_vpnItem);
            _menu.Items.Add(_zapretItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Выход", null, (_, _) => onExit());

            Icon icon = SystemIcons.Shield;
            if (!string.IsNullOrEmpty(Environment.ProcessPath))
            {
                icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath) ?? SystemIcons.Shield;
            }

            _notifyIcon = new NotifyIcon
            {
                Icon = icon,
                Text = "SplitRoute",
                ContextMenuStrip = _menu,
                Visible = true
            };

            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    onOpen();
            };
        }

        public void UpdateStates(bool vpnOn, bool vpnEnabled, bool zapretOn, bool zapretEnabled)
        {
            void Apply()
            {
                _vpnItem.Checked = vpnOn;
                _vpnItem.Enabled = vpnEnabled;
                _zapretItem.Checked = zapretOn;
                _zapretItem.Enabled = zapretEnabled;
            }

            if (_menu.InvokeRequired)
                _menu.BeginInvoke((Action)Apply);
            else
                Apply();
        }

        public void ShowHint(string title, string text)
        {
            _notifyIcon.ShowBalloonTip(2000, title, text, ToolTipIcon.Info);
        }

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
        }
    }
}