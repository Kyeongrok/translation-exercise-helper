using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TranslationHelper.Forms;
using TranslationHelper.Forms.UI.Views;
using TranslationHelper.Forms.ViewModels;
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

        _host.Services.GetRequiredService<MainWindow>().Show();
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
    }
}
