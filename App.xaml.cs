using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Windows;
using UniversalPdfStudio.Infrastructure;
using UniversalPdfStudio.Services;

namespace UniversalPdfStudio;

public partial class App : Application
{
    private const string MutexName = "UniversalPdfStudio_SingleInstance_Mutex";
    private const string PipeName = "UniversalPdfStudio_FileOpen_Pipe";
    private Mutex? _instanceMutex;
    private CancellationTokenSource? _pipeCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // PdfSharp's process-wide font settings must be configured before any PDF
        // object or XFont is created; changing them later throws at runtime.
        PdfFontHelper.EnsureInitialized();

        _instanceMutex = new Mutex(true, MutexName, out bool isPrimary);
        if (!isPrimary)
        {
            ForwardArgsToPrimaryInstance(e.Args);
            Shutdown();
            return;
        }

        // Non-destructively register HKCU handler & Open With entry (never overrides user's default)
        FileAssociationService.RegisterPdfFileAssociation();

        // Restore persisted Dark/Light theme preference
        var settings = AppSettingsService.Load();
        ThemeManager.ApplyTheme(settings.IsDarkTheme);

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();

        StartPipeServer(mainWindow);

        var startupFiles = e.Args.Where(File.Exists).ToList();
        if (startupFiles.Count > 0)
            _ = mainWindow.ViewModel.OpenExternalFilesAsync(startupFiles);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void StartPipeServer(MainWindow window)
    {
        _pipeCts = new CancellationTokenSource();
        var token = _pipeCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server);
                    string json = await reader.ReadToEndAsync(token);
                    var paths = JsonSerializer.Deserialize<List<string>>(json);
                    if (paths is { Count: > 0 })
                    {
                        await Dispatcher.InvokeAsync(async () =>
                        {
                            if (window.WindowState == WindowState.Minimized)
                                window.WindowState = WindowState.Normal;
                            window.Activate();
                            window.Topmost = true;
                            window.Topmost = false;
                            await window.ViewModel.OpenExternalFilesAsync(paths);
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(150, token);
                }
            }
        }, token);
    }

    private static void ForwardArgsToPrimaryInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var writer = new StreamWriter(client);
            writer.Write(JsonSerializer.Serialize(args));
            writer.Flush();
        }
        catch
        {
            // Ignore if primary instance is closing
        }
    }
}
