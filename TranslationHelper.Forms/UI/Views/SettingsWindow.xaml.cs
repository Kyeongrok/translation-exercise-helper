using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TranslationHelper.Forms.ViewModels;

namespace TranslationHelper.Forms.UI.Views;

/// <summary>☰ 메뉴의 설정 창. 시작 화면과 오디오 단축키(키와 이동 초)를 고친다.</summary>
public partial class SettingsWindow : Window
{
    private readonly AudioPlayerViewModel _audio;
    private readonly AppSettings _settings;

    public SettingsWindow(AudioPlayerViewModel audio, AppSettings settings)
    {
        InitializeComponent();
        _audio = audio;
        _settings = settings;
        (settings.StartMode switch
        {
            "translation" => StartTranslation,
            "lego" => StartLego,
            _ => StartAsk,
        }).IsChecked = true;
        var a = settings.Audio;
        Fill(a.KeyBack, a.KeyForward, a.KeyFineBack, a.KeyFineForward, a.SkipSeconds, a.FineSkipSeconds);
        ArrowKeysEverywhere.IsChecked = a.ArrowKeysEverywhere;
    }

    private void Fill(string back, string forward, string fineBack, string fineForward, int skip, int fineSkip)
    {
        BackKey.Text = back;
        ForwardKey.Text = forward;
        FineBackKey.Text = fineBack;
        FineForwardKey.Text = fineForward;
        SkipSeconds.Text = skip.ToString();
        FineSkipSeconds.Text = fineSkip.ToString();
    }

    /// <summary>키 칸에서 누른 키를 그대로 적는다(한글 입력 상태여도 실제 키로).</summary>
    private void OnKeyBoxKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.System => e.SystemKey,
            _ => e.Key,
        };
        // Tab 은 칸 옮기기, Esc 는 창 닫기로 둔다.
        if (key is Key.Tab or Key.Escape)
            return;
        e.Handled = true;
        if (key is Key.Space or Key.Left or Key.Right or Key.Enter or Key.Back or Key.Delete
            or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin)
        {
            ShowError(key is Key.Space or Key.Left or Key.Right
                ? "Space, ←/→ 는 이미 쓰고 있는 키라서 고를 수 없습니다."
                : $"{key} 키는 쓸 수 없습니다.");
            return;
        }
        ((TextBox)sender).Text = key.ToString();
        ShowError(null);
    }

    private void OnDefaults(object sender, RoutedEventArgs e)
    {
        var d = new AudioSettings();
        Fill(d.KeyBack, d.KeyForward, d.KeyFineBack, d.KeyFineForward, d.SkipSeconds, d.FineSkipSeconds);
        ArrowKeysEverywhere.IsChecked = d.ArrowKeysEverywhere;
        ShowError(null);
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SkipSeconds.Text.Trim(), out var skip) || skip is < 1 or > 600
            || !int.TryParse(FineSkipSeconds.Text.Trim(), out var fineSkip) || fineSkip is < 1 or > 600)
        {
            ShowError("이동 초는 1부터 600 사이의 숫자로 적어 주세요.");
            return;
        }

        var keys = new[] { BackKey.Text, ForwardKey.Text, FineBackKey.Text, FineForwardKey.Text };
        if (keys.Distinct().Count() != keys.Length)
        {
            ShowError("같은 키를 두 동작에 쓸 수 없습니다.");
            return;
        }

        // 시작 화면은 아래 ApplyShortcuts 가 설정을 저장할 때 같이 저장된다.
        _settings.StartMode = StartTranslation.IsChecked == true ? "translation" : StartLego.IsChecked == true ? "lego" : "ask";
        _audio.ApplyShortcuts(skip, fineSkip, keys[0], keys[1], keys[2], keys[3],
            ArrowKeysEverywhere.IsChecked == true);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string? message)
    {
        Error.Text = message ?? "";
        Error.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
