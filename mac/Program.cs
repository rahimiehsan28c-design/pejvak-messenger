using System;
using Avalonia;

namespace Hallway
{
    static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            App.Args = args;
            if (Array.IndexOf(args, "--snapshot") < 0)
            {
                // Linux: starting it again (app menu, autostart) just brings the running copy to the front.
                int i = Array.IndexOf(args, "--profile");
                var profile = i >= 0 && i + 1 < args.Length && Util.ValidId(args[i + 1]) ? args[i + 1] : null;
                if (!Platform.ClaimSingleInstance(profile, () => App.ShowRequested?.Invoke())) return 0;
            }
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .With(new MacOSPlatformOptions { ShowInDock = true })
                // Matches StartupWMClass in the .desktop file, so docks group the window with its launcher icon.
                .With(new X11PlatformOptions { WmClass = Platform.LinuxAppId })
                .LogToTrace();
        }
    }
}
