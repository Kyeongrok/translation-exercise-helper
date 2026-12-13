using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TranslationHelper.Support.UI.Units;

namespace TranslationHelper;

/// <summary>시작할 때 무엇을 띄울지 고르는 창. 1/2 키로도 고른다.</summary>
public sealed class ModeWindow : HelperWindow
{
    public const string Translation = "translation";
    public const string Lego = "lego";

    public ModeWindow(string lastMode)
    {
        Title = "무엇을 할까요?";
        Width = 560;
        Height = 300;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var translation = Card("1", "번역 연습", "영어 책 PDF를 보며 번역하고\nClaude에게 교정받기", Translation);
        var lego = Card("2", "레고 추천", "가진 부품으로 만들 수 있는 모델을\nClaude가 설계하고 3D로 보기", Lego);
        panel.Children.Add(translation);
        panel.Children.Add(lego);
        Content = panel;

        Loaded += (_, _) => (lastMode == Lego ? lego : translation).Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.D1 or Key.NumPad1) Choose(Translation);
            else if (e.Key is Key.D2 or Key.NumPad2) Choose(Lego);
            else if (e.Key == Key.Escape) Close();
        };
    }

    /// <summary>고른 화면. 고르지 않고 닫으면 null.</summary>
    public string? Choice { get; private set; }

    private void Choose(string mode)
    {
        Choice = mode;
        Close();
    }

    private Button Card(string key, string title, string body, string mode)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)),
        });
        text.Children.Add(new TextBlock
        {
            Text = body, FontSize = 12, Margin = new Thickness(0, 10, 0, 0), LineHeight = 19,
            Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)),
        });
        text.Children.Add(new TextBlock
        {
            Text = $"[{key}]", FontSize = 11, Margin = new Thickness(0, 14, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x6A, 0x6A, 0x6A)),
        });

        var button = new Button
        {
            Content = text,
            Width = 230,
            Height = 170,
            Margin = new Thickness(10),
            Padding = new Thickness(18),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
            Template = CardTemplate(),
        };
        button.Click += (_, _) => Choose(mode);
        return button;
    }

    private static ControlTemplate CardTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Bd");
        border.SetValue(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26)));
        border.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(0x3C, 0x3C, 0x3C)));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(content);

        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var accent = new SolidColorBrush(Color.FromRgb(0x0E, 0x63, 0x9C));
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, accent, "Bd"));
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, accent, "Bd"));
        focus.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(0x2A, 0x2D, 0x2E)), "Bd"));
        template.Triggers.Add(hover);
        template.Triggers.Add(focus);
        return template;
    }
}
