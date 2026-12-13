using System.Windows;
using System.Windows.Controls;

namespace TranslationHelper.Support.UI.Units;

public class HelperWindow : Window
{
    static HelperWindow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(HelperWindow),
            new FrameworkPropertyMetadata(typeof(HelperWindow)));
    }

    public HelperWindow()
    {
        // youtube-mp3는 둥근 모서리를 위해 AllowsTransparency=true를 쓰지만,
        // 투명(layered) 창에서는 WebView2(HwndHost)가 그려지지 않아 여기서는 끈다. 모서리는 각지게 나온다.
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1E, 0x1E, 0x1E));
    }

    /// <summary>타이틀바 가운데에 표시할 앱별 콘텐츠(예: 화면 전환 버튼).</summary>
    public static readonly DependencyProperty TitleBarContentProperty =
        DependencyProperty.Register(
            nameof(TitleBarContent), typeof(object), typeof(HelperWindow),
            new PropertyMetadata(null));

    public object? TitleBarContent
    {
        get => GetValue(TitleBarContentProperty);
        set => SetValue(TitleBarContentProperty, value);
    }

    /// <summary>타이틀바에 창 제목을 표시할지 여부. 제목을 다른 곳(메뉴 등)에 두는 창은 끈다.</summary>
    public static readonly DependencyProperty ShowTitleTextProperty =
        DependencyProperty.Register(
            nameof(ShowTitleText), typeof(bool), typeof(HelperWindow),
            new PropertyMetadata(true));

    public bool ShowTitleText
    {
        get => (bool)GetValue(ShowTitleTextProperty);
        set => SetValue(ShowTitleTextProperty, value);
    }

    /// <summary>타이틀바 맨 왼쪽(제목 앞)에 표시할 앱별 콘텐츠(예: 설정 버튼).</summary>
    public static readonly DependencyProperty TitleBarLeftContentProperty =
        DependencyProperty.Register(
            nameof(TitleBarLeftContent), typeof(object), typeof(HelperWindow),
            new PropertyMetadata(null));

    public object? TitleBarLeftContent
    {
        get => GetValue(TitleBarLeftContentProperty);
        set => SetValue(TitleBarLeftContentProperty, value);
    }

    /// <summary>타이틀바의 최소화·최대화·닫기 버튼. 이 창을 쓰는 모든 창(번역, 레고, 시작 창)에 공통이다.</summary>
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (GetTemplateChild("PART_MinimizeButton") is Button minimizeButton)
            minimizeButton.Click += (_, _) => WindowState = WindowState.Minimized;

        if (GetTemplateChild("PART_MaximizeButton") is Button maximizeButton)
        {
            // 크기를 못 바꾸는 창(시작 창)은 최대화 버튼을 숨긴다.
            if (ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize)
                maximizeButton.Visibility = Visibility.Collapsed;
            maximizeButton.Click += (_, _) =>
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        if (GetTemplateChild("PART_CloseButton") is Button closeButton)
            closeButton.Click += (_, _) => Close();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Maximized)
            MaxHeight = SystemParameters.WorkArea.Height;
        else
            MaxHeight = double.PositiveInfinity;
    }
}
