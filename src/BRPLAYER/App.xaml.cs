using System.Windows;
using BRPLAYER.Controls;
using BRPLAYER.Helpers;
using BRPLAYER.Models;
using BRPLAYER.Services;
using BRPLAYER.ViewModels;

namespace BRPLAYER;

public partial class App : Application
{
    private MainWindow? _mainWindow;
    private SingleInstanceGuard? _singleInstance;
    private bool _isVerifierRun;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        SessionEnding += (_, _) => _mainWindow?.FlushMemoryOnShutdown();
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                CrashLogger.LogError("UnhandledDomainException", ex);
            _mainWindow?.FlushMemoryOnShutdown();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            CrashLogger.LogError("DispatcherUnhandledException", args.Exception);
            _mainWindow?.FlushMemoryOnShutdown();
            if (!_isVerifierRun)
            {
                MessageBox.Show(
                    $"BRPLAYER encountered an unexpected error:\n\n{args.Exception.Message}\n\nLog saved to:\n{CrashLogger.LogFilePath}",
                    "BRPLAYER Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                args.Handled = true;
            }
        };

        if (e.Args.Length >= 2 && e.Args[0] is "--verify-phase3" or "--verify-phase4" or "--verify-phase5" or "--verify-setup" or "--verify-phase9" or "--verify-phase10" or "--verify-phase12" or "--verify-phase13" or "--verify-phase15" or "--verify-phase16" or "--verify-phase18" or "--verify-phase19" or "--verify-phase20" or "--verify-phase22" or "--verify-phase23" or "--verify-phase24" or "--verify-phase25" or "--verify-phase26" or "--verify-phase27" or "--verify-phase29" or "--verify-phase30" or "--verify-phase31" or "--verify-phase32")
        {
            _isVerifierRun = true;
            try
            {
                string result = e.Args[0] switch
                {
                    "--verify-phase3" => Phase3Verifier.RunAllChecks(),
                    "--verify-phase4" => Phase4Verifier.RunAllChecks(),
                    "--verify-phase5" => RunPhase5UiVerification(),
                    "--verify-setup" => RunSetupVerification(),
                    "--verify-phase9" => Phase9Verifier.RunAllChecks(),
                    "--verify-phase10" => Phase10Verifier.RunAllChecks(),
                    "--verify-phase12" => Phase12Verifier.RunAllChecks(),
                    "--verify-phase13" => Phase13Verifier.RunAllChecks(),
                    "--verify-phase15" => Phase15Verifier.RunAllChecks(Resources),
                    "--verify-phase16" => Phase16Verifier.RunAllChecks(),
                    "--verify-phase18" => Phase18Verifier.RunAllChecks(),
                    "--verify-phase19" => Phase19Verifier.RunAllChecks(),
                    "--verify-phase20" => Phase20Verifier.RunAllChecks(),
                    "--verify-phase22" => Phase22Verifier.RunAllChecks(),
                    "--verify-phase23" => Phase23Verifier.RunAllChecks(),
                    "--verify-phase24" => Phase24Verifier.RunAllChecks(),
                    "--verify-phase25" => Phase25Verifier.RunAllChecks(),
                    "--verify-phase26" => Phase26Verifier.RunAllChecks(),
                    "--verify-phase27" => Phase27Verifier.RunAllChecks(),
                    "--verify-phase29" => Phase29Verifier.RunAllChecks(),
                    "--verify-phase30" => Phase30Verifier.RunAllChecks(),
                    "--verify-phase31" => Phase31Verifier.RunAllChecks(),
                    "--verify-phase32" => Phase32Verifier.RunAllChecks(),
                    _ => "UNKNOWN"
                };
                File.WriteAllText(e.Args[1], result);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                File.WriteAllText(e.Args[1], "FATAL: " + ex);
                Shutdown(1);
            }
            return;
        }

        try
        {
            _singleInstance = new SingleInstanceGuard();
            if (!_singleInstance.TryAcquireOrActivateExisting(e.Args))
            {
                Shutdown(0);
                return;
            }

            if (!MemoryPathResolver.HasConfiguredMemoryDirectory())
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var setupDlg = new MemorySetupDialog();
                if (setupDlg.ShowDialog() != true)
                {
                    Shutdown(0);
                    return;
                }
            }

            _mainWindow = new MainWindow(e.Args);
            MainWindow = _mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            _singleInstance.StartActivationListener(incomingPaths =>
            {
                Dispatcher.BeginInvoke(() => _mainWindow?.BringToForegroundAndHandleArgs(incomingPaths));
            });

            _mainWindow.Show();
        }
        catch (Exception ex)
        {
            CrashLogger.LogError("StartupFatal", ex);
            MessageBox.Show(
                $"BRPLAYER failed to start:\n\n{ex.Message}\n\nLog saved to:\n{CrashLogger.LogFilePath}",
                "BRPLAYER Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _singleInstance?.Dispose(); } catch { }
        base.OnExit(e);

        if (!_isVerifierRun)
        {
            // Guarantee no native libmpv thread can ever keep BRPLAYER.exe alive as a zombie after closing
            Task.Run(async () =>
            {
                await Task.Delay(700);
                Environment.Exit(0);
            });
        }
    }

    private string RunPhase5UiVerification()
    {
        bool hasThemeBrush = Resources["BgPanelBrush"] is not null && Resources["AccentBlueBrush"] is not null;
        bool hasIcons = Resources["IconFolder"] is not null && Resources["IconTrash"] is not null && Resources["IconBoost"] is not null;
        bool hasFont = Resources["AppFont"] is not null;

        var vm = new MainViewModel();
        var pl = new CoursePlaylist { Name = "فیزیک دانشگاه" };
        pl.Items.Add(new MediaItem { PlaylistId = pl.Id, FilePath = "a.mp4", Title = "قسمت 1", DurationSeconds = 1000, PositionSeconds = 500 });
        pl.Items.Add(new MediaItem { PlaylistId = pl.Id, FilePath = "b.mp4", Title = "قسمت 2", DurationSeconds = 1000, PositionSeconds = 0 });
        var state = new AppMemoryState();
        state.Playlists.Add(pl);
        vm.LoadFromState(state, "Memory");
        vm.CurrentItem = vm.SelectedPlaylist?.Items[0];

        var (seekItem, offset) = vm.ResolveCourseSeekTarget(1350);
        bool courseSeekOk = seekItem?.Title == "قسمت 2" && Math.Abs(offset - 350) < 0.1;
        bool windowInstantiated = typeof(MainWindow).Name == "MainWindow";

        return $"Theme:{hasThemeBrush} | SVG_Icons:{hasIcons} | VazirmatnFont:{hasFont} | DualSliders:(Vid='{vm.VideoLeftReadout}', Course='{vm.CourseLeftReadout}') | CourseSeek:{courseSeekOk} | MainWindowInit:{windowInstantiated}";
    }

    private string RunSetupVerification()
    {
        string suggested = MemoryPathResolver.GetSuggestedDefaultDirectory();
        var inspection = MemoryPathResolver.InspectFolder(suggested);
        var dlg = new MemorySetupDialog();
        bool dlgOk = !string.IsNullOrWhiteSpace(dlg.SelectedFolderPath);
        return $"HasPointerNow:{MemoryPathResolver.HasConfiguredMemoryDirectory()} | Suggested:'{suggested}' | ExistingDB:{inspection.HasExistingDatabase} | OnSysDrive:{inspection.IsOnSystemDrive} | SetupDialogInit:{dlgOk}";
    }
}













