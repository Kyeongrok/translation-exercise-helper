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
    private readonly AudioPlayerViewModel _audio;
    private readonly Dictionary<string, object> _contents;
    private readonly AudioPlayerView _audioView;
    private readonly WebPane[] _webPanes;
    private DockingManager? _dock;
    private string? _defaultLayout;
    private bool _closing;

    public MainWindow(MainWindowViewModel viewModel, AppSettings settings, PdfPane pdf, EditorPane editor, FeedbackPane feedback,
        AudioPlayerViewModel audio)
    {
        DataContext = viewModel;
        _viewModel = viewModel;
        _settings = settings;
        _audio = audio;
        _audioView = new AudioPlayerView { DataContext = audio };
        _webPanes = [pdf, editor, feedback];
        // 도킹 칸 ContentId → 넣을 화면. 웹 화면 셋과 오디오 플레이어는 여기서, 원문·기록 칸은 XAML 에 있다.
        _contents = new Dictionary<string, object>
        {
            ["pdf"] = pdf.View,
            ["editor"] = editor.View,
            ["feedback"] = feedback.View,
            ["audio"] = _audioView,
        };

        var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
        if (version is not null)
            Title = $"번역 연습 도우미 v{version.ToString(3)}";

        ApplySavedBounds();

        InputBindings.Add(new KeyBinding(viewModel.CheckCommand, Key.Enter, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(viewModel.OpenPdfCommand, Key.O, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(viewModel.OpenMarkdownCommand, Key.O, ModifierKeys.Control | ModifierKeys.Shift));

        // 글자 입력칸(원문 등)이 아니면 Space: 오디오 재생/일시정지, ←/→: 앞뒤 이동.
        // ←/→ 는 오디오 칸에 초점이 있을 때만(설정에서 '다른 칸에서도' 를 켜면 어디서나).
        // 웹 화면(PDF·에디터·교정) 안의 키는 각 화면이 따로 알려 준다.
        PreviewKeyDown += (_, e) =>
        {
            var action = e.Key switch { Key.Space => "toggle", Key.Left => "back", Key.Right => "forward", _ => null };
            if (action is null || Keyboard.Modifiers != ModifierKeys.None)
                return;
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or ComboBox or ComboBoxItem)
                return;
            if (action != "toggle" && !_settings.Audio.ArrowKeysEverywhere && !_audioView.IsKeyboardFocusWithin)
                return;
            _audio.HandleMediaKey(action);
            e.Handled = true;
        };

        ApplyArrowKeys();
        // 번역(에디터) 화면 ↔ 교정 화면: Ctrl+W w
        editor.SwitchPaneRequested += () => ActivatePane("feedback", feedback);
        feedback.SwitchPaneRequested += () => ActivatePane("editor", editor);

        viewModel.CloseRequested += () => Dispatcher.BeginInvoke(Close);
        viewModel.LayoutResetRequested += ResetLayout;
        viewModel.PanesMenuRequested += ShowPanesMenu;
        viewModel.MainMenuRequested += ShowMainMenu;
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

            // 떠 있는 창으로 빼면 창의 DataContext 를 못 물려받으므로 직접 넣어 둔다(자기 것이 있는 화면은 그대로).
            if (anchorable.Content is FrameworkElement element and not Microsoft.Web.WebView2.Wpf.WebView2
                && element.ReadLocalValue(DataContextProperty) == DependencyProperty.UnsetValue)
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
        var ids = _dock!.Layout.Descendents().OfType<LayoutAnchorable>().Concat(_dock.Layout.Hidden)
            .Select(a => a.ContentId).ToHashSet();
        if (!_contents.Keys.All(ids.Contains) && _defaultLayout is not null && xml != _defaultLayout)
            Deserialize(_defaultLayout);
    }

    private void ShowMainMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        var settings = new MenuItem { Header = "설정…" };
        settings.Click += (_, _) =>
        {
            if (new SettingsWindow(_audio, _settings) { Owner = this }.ShowDialog() == true)
                ApplyArrowKeys();
        };
        menu.Items.Add(settings);

        menu.Items.Add(new MenuItem { Header = "설정 폴더 열기", Command = _viewModel.OpenDataFolderCommand });
        menu.Items.Add(new MenuItem { Header = "배치 초기화", Command = _viewModel.ResetLayoutCommand });
        menu.IsOpen = true;
    }

    private void ApplyArrowKeys()
    {
        foreach (var pane in _webPanes)
            pane.SetArrowKeys(_settings.Audio.ArrowKeysEverywhere);
    }

    /// <summary>칸을 (숨겨져 있으면 다시 보이고) 앞으로 꺼낸 뒤 그 화면에 키보드 초점을 준다.</summary>
    private void ActivatePane(string contentId, WebPane pane)
    {
        var anchorable = _dock?.Layout.Descendents().OfType<LayoutAnchorable>()
            .Concat(_dock.Layout.Hidden)
            .FirstOrDefault(a => a.ContentId == contentId);
        if (anchorable is not null)
        {
            if (anchorable.IsHidden)
                anchorable.Show();
            anchorable.IsActive = true;
        }
        // 도킹이 초점을 옮긴 뒤에 준다. 칸을 따로 띄워 뒀으면 그 창부터 앞으로.
        Dispatcher.BeginInvoke(() =>
        {
            GetWindow(pane.View)?.Activate();
            pane.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>메뉴에 보일 칸 순서.</summary>
    private static readonly string[] PaneOrder = ["audio", "pdf", "editor", "source", "feedback", "history"];

    /// <summary>칸마다 체크 표시가 붙은 메뉴. 누르면 그 칸을 숨기거나 다시 보인다(숨긴 칸은 배치와 함께 저장된다).</summary>
    private void ShowPanesMenu(FrameworkElement anchor)
    {
        if (_dock is null)
            return;

        var panes = _dock.Layout.Descendents().OfType<LayoutAnchorable>()
            .Concat(_dock.Layout.Hidden)
            .Distinct()
            .OrderBy(a => Array.IndexOf(PaneOrder, a.ContentId) is var i and >= 0 ? i : int.MaxValue)
            .ToList();

        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var pane in panes)
        {
            var item = new MenuItem { Header = pane.Title, IsCheckable = true, IsChecked = !pane.IsHidden };
            item.Click += (_, _) =>
            {
                if (pane.IsHidden)
                {
                    pane.Show();
                    pane.IsActive = true;
                }
                else
                {
                    pane.Hide();
                }
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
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
            _audio.Shutdown(); // 들은 위치를 남긴다(아래 SaveBounds 가 설정을 저장한다).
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
