using Avalonia;
using System;
using MajMusic.Core.Models;
using MajMusic.Presentation.Theme;

#nullable enable

namespace MajMusic
{
    /// <summary>Starts the desktop host independently of the shared views.</summary>
    internal static class Program
    {
        /// <summary>Starts the desktop application.</summary>
        /// <param name="args">The command-line arguments.</param>
        [STAThread]
        public static void Main(string[] args)
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        /// <summary>Configures the desktop application and the visual designer entry point.</summary>
        /// <returns>The configured application builder.</returns>
        public static AppBuilder BuildAvaloniaApp()
        {
            var builder = AppBuilder.Configure<App>()
                .UsePlatformDetect()
#if DEBUG
                .WithDeveloperTools()
#endif
                .WithInterFont()
                .UseMajMusicArc(material: AppSettings.DefaultMaterial)
                .LogToTrace();

            if (OperatingSystem.IsWindows())
            {
                // The opaque desktop window can use the low-latency DXGI swap chain where available.
                builder.With(new Win32PlatformOptions
                {
                    CompositionMode =
                    [
                        Win32CompositionMode.LowLatencyDxgiSwapChain,
                        Win32CompositionMode.WinUIComposition,
                        Win32CompositionMode.DirectComposition,
                        Win32CompositionMode.RedirectionSurface
                    ]
                });
            }

            return builder;
        }
    }
}
