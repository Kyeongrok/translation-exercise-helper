using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AvalonDock;
using AvalonDock.Layout;
using AvalonDock.Layout.Serialization;
using TranslationHelper.Forms.ViewModels;
using TranslationHelper.Main;
using TranslationHelper.Main.Panes;
using TranslationHelper.Support.UI.Units;

namespace TranslationHelper.Forms.UI.Views;

public class MainWindow : HelperWindow
{
    static MainWindow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(MainWindow),
            new FrameworkPropertyMetadata(typeof(MainWindow)));
    }

    private readonly MainWindowViewModel _viewModel;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, object> _contents;
    private DockingManager? _dock;
    private string? _defaultLayout;
    private bool _closing;

    public MainWindow(MainWindowViewModel viewModel, AppSettings settings, PdfPane pdf, EditorPane editor, FeedbackPane feedback)
    {
        DataContext = viewModel;
        _viewModel = viewModel;
        _settings = settings;
        // 도킹 칸 ContentId → 넣을 화면. 웹 화면 셋은 여기서, 원문·기록 칸은 XAML 에 있다.
        _contents = new Dictionary<string, object>
        {
            ["pdf"] = pdf.View,
            ["editor"] = editor.View,
            ["feedback"] = feedback.View,
        };

        var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
        if (version is not null)
            Title = $"번역 연습 도우미 v{version.ToString(3)}";

        ApplySavedBounds();

        InputBindings.Add(new KeyBinding(viewModel.CheckCommand, Key.Enter, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(viewModel.OpenPdfCommand, Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(viewModel.OpenMarkdownCommand, Key.O, ModifierKeys.Control | ModifierKeys.Shift));

        viewModel.CloseRequested += () => Dispatcher.BeginInvoke(Close);
        viewModel.LayoutResetRequested += ResetLayout;
        Activated += (_, _) => viewModel.OnActivated();
        Loaded += (_, _) => viewModel.Start();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (GetTemplateChild("PART_MinimizeButton") is Button minimizeButton)
            minimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;

        if (GetTemplateChild("PART_MaximizeButton") is Button maximizeButton)
            maximizeButton.Click += (_, _) =>
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        if (GetTemplateChild("PART_CloseButton") is Button closeButton)
            closeButton.Click += (_, _) => Close();
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        AttachDock();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        AttachDock();
    }

    /// <summary>스타일이 넣은 DockingManager 를 찾아 화면을 채우고, 저장된 배치가 있으면 불러온다.</summary>
    private void AttachDock()
    {
        if (_dock is not null || Content is not DockingManager dock)
            return;
        _dock = dock;

        foreach (var anchorable in dock.Layout.Descendents().OfType<LayoutAnchorable>())
        {
            if (_contents.TryGetValue(anchorable.ContentId, out var view))
                anchorable.Content = view;
            else if (anchorable.Content is not null)
                _contents[anchorable.ContentId] = anchorable.Content;

            // 떠 있는 창으로 빼면 창의 DataContext 를 못 물려받으므로 직접 넣어 둔다.
            if (anchorable.Content is FrameworkElement element and not Microsoft.Web.WebView2.Wpf.WebView2)
                element.DataContext = _viewModel;
        }

        _defaultLayout = Serialize();
        if (File.Exists(AppPaths.Layout))
        {
            try
            {
                Deserialize(File.ReadAllText(AppPaths.Layout));
            }
            catch
            {
                // 배치 파일이 깨졌으면 기본 배치로 둔다.
            }
        }
    }

    private string Serialize()
    {
        using var writer = new StringWriter();
        new XmlLayoutSerializer(_dock!).Serialize(writer);
        return writer.ToString();
    }

    private void Deserialize(string xml)
    {
        var serializer = new XmlLayoutSerializer(_dock!);
        serializer.LayoutSerializationCallback += (_, e) =>
        {
            if (e.Model.ContentId is { } id && _contents.TryGetValue(id, out var content))
                e.Content = content;
            else
                e.Cancel = true;
        };
        using var reader = new StringReader(xml);
        serializer.Deserialize(reader);

        // 저장된 배치에 빠진 칸(새로 생긴 칸 등)이 있으면 기본 배치로 되돌린다.
        var ids = _dock!.Layout.Descendents().OfType<LayoutAnchorable>().Select(a => a.ContentId).ToHashSet();
        if (!_contents.Keys.All(ids.Contains) && _defaultLayout is not null && xml != _defaultLayout)
            Deserialize(_defaultLayout);
    }

    private void ResetLayout()
    {
        if (_dock is null || _defaultLayout is null)
            return;
        Deserialize(_defaultLayout);
        try
        {
            File.Delete(AppPaths.Layout);
        }
        catch
        {
            // 다음 저장 때 덮어쓴다.
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_viewModel.CanClose())
        {
            e.Cancel = true;
            return;
        }

        if (!_closing)
        {
            _closing = true;
            SaveBounds();
            if (_dock is not null)
            {
                try
                {
                    Directory.CreateDirectory(AppPaths.Data);
                    File.WriteAllText(AppPaths.Layout, Serialize());
                }
                catch
                {
                    // 배치 저장 실패는 무시
                }
            }
        }
        base.OnClosing(e);
    }

    private void ApplySavedBounds()
    {
        Width = Math.Max(_settings.WindowWidth, MinWidth);
        Height = Math.Max(_settings.WindowHeight, MinHeight);
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!double.IsNaN(_settings.WindowLeft) && !double.IsNaN(_settings.WindowTop)
            && screen.Contains(new Point(_settings.WindowLeft + 50, _settings.WindowTop + 20)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _settings.WindowLeft;
            Top = _settings.WindowTop;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (_settings.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    private void SaveBounds()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.WindowLeft = bounds.Left;
        _settings.WindowTop = bounds.Top;
        _settings.WindowWidth = bounds.Width;
        _settings.WindowHeight = bounds.Height;
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        _settings.Save();
    }
}
