using System.Windows;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TranslationHelper.Forms;
using TranslationHelper.Forms.UI.Views;
using TranslationHelper.Forms.ViewModels;
using TranslationHelper.Lego;
using TranslationHelper.Main.History;
using TranslationHelper.Main.Hosting;
using TranslationHelper.Main.Panes;
using TranslationHelper.Main.Tutor;

namespace TranslationHelper;

public class App : Application
{
    private IHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) => ConfigureServices(services))
            .Build();

        AppServices.Current = _host.Services;

        // 시작할 때 번역 연습과 레고 추천 중 고른다. --mode translation|lego 나 설정의 「시작 화면」으로 건너뛴다.
        // 시작 화면을 정해 두었어도 Shift 를 누른 채 켜면 고르는 창이 나온다.
        var settings = _host.Services.GetRequiredService<AppSettings>();
        var mode = ModeFromArgs(e.Args);
        if (mode is null && settings.StartMode is ModeWindow.Translation or ModeWindow.Lego
            && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            mode = settings.StartMode;
        if (mode is null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var chooser = new ModeWindow(settings.LastMode);
            chooser.ShowDialog();
            mode = chooser.Choice;
            if (mode is null)
            {
                Shutdown();
                return;
            }
            settings.LastMode = mode;
            settings.Save();
        }

        Window window = mode == ModeWindow.Lego
            ? _host.Services.GetRequiredService<LegoWindow>()
            : _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    private static string? ModeFromArgs(string[] args)
    {
        var i = Array.FindIndex(args, a => a is "--mode" or "-m");
        var value = i >= 0 && i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : null;
        return value is ModeWindow.Translation or ModeWindow.Lego ? value : null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        base.OnExit(e);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // 설정은 시작할 때 한 번 읽어 앱 전체가 같은 인스턴스를 본다.
        services.AddSingleton(AppSettings.Load());
        // 웹 화면 셋(PDF·에디터·교정)은 같은 WebView2 환경과 app.local 서버를 함께 쓴다.
        services.AddSingleton<WebAssetServer>();
        services.AddSingleton<PdfPane>();
        services.AddSingleton<EditorPane>();
        services.AddSingleton<FeedbackPane>();
        services.AddSingleton<ClaudeTutor>();
        services.AddSingleton<HistoryStore>();
        services.AddSingleton<AudioPlayerViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        // 레고 추천. 웹 서버와 Claude 호출은 번역 쪽과 같은 것을 쓴다.
        services.AddSingleton(_ => LegoStore.Load());
        services.AddSingleton<LDrawLibrary>();
        services.AddSingleton<LegoPane>();
        services.AddSingleton<LegoWindow>();
    }
}
