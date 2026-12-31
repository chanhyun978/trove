using Microsoft.Win32;

namespace Trove
{
    public sealed class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "Trove";
        readonly string command;

        public Autostart(string command)
        {
            this.command = command;
        }

        public bool IsEnabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey)) return key != null && key.GetValue(ValueName) != null;
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(ValueName, command);
                    else key.DeleteValue(ValueName, false);
                }
            }
        }
    }
}
