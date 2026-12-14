using System.Diagnostics;
using System.Text.Json;
using MacPadWin.Config;
using MacPadWin.Driver;
using MacPadWin.Input;
using MacPadWin.Interop;
using MacPadWin.Models;
using MacPadWin.UI;

namespace MacPadWin;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\MacPadWin_SingleInstance";

    private static readonly JsonSerializerOptions DriverJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            return HandleCliCommand(args);
        }

        using var singleInstanceMutex = new Mutex(initiallyOwned: false, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

        ApplicationConfiguration.Initialize();

        var configStore = new JsonConfigStore();
        var controller = new AmtPtpController();
        var injector = new Win32InputInjector();
        var inputSource = new RawInputPtpSource();

        using var trayContext = new TrayApplicationContext(configStore, controller, injector, inputSource);
        Application.Run(trayContext);
        return 0;
    }

    private static int HandleCliCommand(string[] args)
    {
        string command = args[0].Trim().ToLowerInvariant();
        try
        {
            switch (command)
            {
                case "--apply-driver-settings":
                    if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]) || !File.Exists(args[1]))
                    {
                        return 1;
                    }

                    string json = File.ReadAllText(args[1]);
                    AmtPtpSettings? settings = JsonSerializer.Deserialize<AmtPtpSettings>(json, DriverJsonOptions);
                    if (settings is null)
                    {
                        return 1;
                    }

                    var controller = new AmtPtpController();
                    return controller.ApplySettingsElevated(settings) ? 0 : 1;

                case "--restart-trackpad":
                    return new AmtPtpController().RestartActiveTrackpadNodes() ? 0 : 1;

                case "--setup-ptp":
                    return new JsonConfigStore().SetupPrecisionTouchPadDefaults() ? 0 : 1;

                case "--restore-ptp":
                    _ = new JsonConfigStore().RestorePrecisionTouchPadBackup();
                    return 0;

                case "--set-autostart":
                    new JsonConfigStore().SetAutostart(true);
                    return 0;

                case "--remove-autostart":
                    new JsonConfigStore().SetAutostart(false);
                    return 0;

                case "--shutdown":
                    if (EventWaitHandle.TryOpenExisting(TrayApplicationContext.ExitSignalEventName, out EventWaitHandle? exitEvent))
                    {
                        using (exitEvent)
                        {
                            exitEvent.Set();
                        }
                    }
                    return 0;

                default:
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"CLI command '{command}' failed: {ex.Message}");
            return 1;
        }
    }
}
