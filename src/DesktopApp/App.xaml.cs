using System.Windows;
using System.Windows.Threading;
using AndroidXYD.ApplicationCore;
using AndroidXYD.DesktopApp.Services;
using AndroidXYD.DesktopApp.ViewModels;
using AndroidXYD.DesktopApp.Views;
using AndroidXYD.SharedContracts.Models;
using AndroidXYD.SharedContracts.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AndroidXYD.DesktopApp;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var splash = new SplashWindow();
        splash.Show();

        try
        {
            _host = Host.CreateDefaultBuilder(e.Args)
                .ConfigureServices((_, services) =>
                {
                    services.AddAndroidXydCore();
                    services.AddSingleton<ThemeService>();
                    services.AddSingleton<LocalMcpServer>();
                    services.AddSingleton<MainViewModel>();
                    services.AddSingleton<MainWindow>();
                })
                .Build();

            await _host.StartAsync();

            var configService = _host.Services.GetRequiredService<IConfigurationService>();
            var settings = await configService.LoadAsync();

            var themeService = _host.Services.GetRequiredService<ThemeService>();
            themeService.ApplyTheme(settings.Theme);

            var mainVm = _host.Services.GetRequiredService<MainViewModel>();
            await mainVm.InitializeAsync();

            var mainWindow = _host.Services.GetRequiredService<MainWindow>();
            mainWindow.DataContext = mainVm;
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            var logger = _host?.Services.GetService<ILogger<App>>();
            logger?.LogCritical(ex, "Fatal error during Android XYD startup.");
            MessageBox.Show(
                $"Android XYD failed to start:\n{ex.Message}",
                "Android XYD Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
        finally
        {
            splash.Close();
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var logger = _host?.Services.GetService<ILogger<App>>();
        logger?.LogError(e.Exception, "Handled UI dispatcher exception.");
        e.Handled = true;

        if (_host?.Services.GetService<MainViewModel>() is { } vm)
        {
            vm.StatusMessage = $"Error: {e.Exception.Message}";
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var logger = _host?.Services.GetService<ILogger<App>>();
        if (e.ExceptionObject is Exception ex)
        {
            logger?.LogCritical(ex, "Unhandled AppDomain exception (IsTerminating={Term})", e.IsTerminating);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        var logger = _host?.Services.GetService<ILogger<App>>();
        logger?.LogError(e.Exception, "Unobserved task exception.");
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            foreach (var win in Windows.OfType<Window>().ToList())
            {
                if (!ReferenceEquals(win, MainWindow))
                {
                    try { win.Close(); } catch { }
                }
            }
        }
        catch
        {
            // Ignore window enumeration errors during exit
        }

        if (_host is not null)
        {
            try
            {
                if (_host.Services.GetService<MainViewModel>() is { } vm)
                {
                    vm.CancelPendingBoot();
                }

                if (_host.Services.GetService<LocalMcpServer>() is { } mcp)
                {
                    try { mcp.Stop(); } catch { }
                }

                using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(9));
                var ct = shutdownCts.Token;

                Task.Run(async () =>
                {
                    var config = _host.Services.GetService<IConfigurationService>();
                    if (config is not null)
                    {
                        await config.SaveAsync(config.Current, ct).ConfigureAwait(false);
                    }

                    var engine = _host.Services.GetService<IEmulatorEngine>();
                    var devices = _host.Services.GetService<IDeviceManager>();
                    if (engine is not null && devices is not null)
                    {
                        var list = await devices.GetDevicesAsync(ct).ConfigureAwait(false);
                        foreach (var d in list.Where(x => engine.IsDeviceRunning(x.Id)))
                        {
                            await engine.StopDeviceAsync(d.Id, ct).ConfigureAwait(false);
                        }
                    }
                }, CancellationToken.None).Wait(TimeSpan.FromSeconds(10));
            }
            catch
            {
                // Best-effort bounded cleanup on exit
            }

            try
            {
                Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(3))).Wait(TimeSpan.FromSeconds(4));
            }
            catch
            {
                // Ignore host stop timeout/exceptions on shutdown
            }

            try
            {
                _host.Dispose();
            }
            catch
            {
                // Ignore host dispose exceptions on shutdown
            }
            _host = null;
        }

        base.OnExit(e);
    }
}
