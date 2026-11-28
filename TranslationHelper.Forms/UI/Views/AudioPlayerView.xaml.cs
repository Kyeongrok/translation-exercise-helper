using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TranslationHelper.Forms.ViewModels;

namespace TranslationHelper.Forms.UI.Views;

/// <summary>오디오북 플레이어 칸. 파일 끌어 놓기, 목록 순서 바꾸기, 진행바 끌기를 맡는다.</summary>
public partial class AudioPlayerView : UserControl
{
    private Point _dragStart;
    private PlaylistItem? _dragItem;

    public AudioPlayerView()
    {
        InitializeComponent();
    }

    private AudioPlayerViewModel? ViewModel => DataContext as AudioPlayerViewModel;

    // ── 칸이 활성화돼 있을 때의 글자 단축키(기본 a/d 기본 이동, q/w 조금 이동) ──

    /// <summary>버튼 같은 곳을 눌러도 이 칸이 키를 받게 포커스를 가져온다.</summary>
    private void OnPaneMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocusWithin)
            Focus();
    }

    private void OnPaneKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || ViewModel is not { } vm)
            return;
        if (vm.HandlePaneKey(e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key))
            e.Handled = true;
    }

    // ── 끌어 놓기: 탐색기에서 파일 추가 / 목록 안에서 순서 바꾸기 ──

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
            : e.Data.GetDataPresent(typeof(PlaylistItem)) ? DragDropEffects.Move
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            vm.AddFiles(paths);
        else if (e.Data.GetData(typeof(PlaylistItem)) is PlaylistItem dragged)
            vm.MoveItem(dragged, ItemFrom(PlaylistBox.InputHitTest(e.GetPosition(PlaylistBox)) as DependencyObject));
    }

    private void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragItem = ItemFrom(e.OriginalSource as DependencyObject);
    }

    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != MouseButtonState.Pressed)
            return;
        var delta = e.GetPosition(null) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        var item = _dragItem;
        _dragItem = null;
        DragDrop.DoDragDrop(PlaylistBox, new DataObject(typeof(PlaylistItem), item), DragDropEffects.Move);
    }

    private static PlaylistItem? ItemFrom(DependencyObject? element)
    {
        while (element is not null and not ListBoxItem)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return (element as ListBoxItem)?.DataContext as PlaylistItem;
    }

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemFrom(e.OriginalSource as DependencyObject) is { } item)
            ViewModel?.PlayItemCommand.Execute(item);
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;
        switch (e.Key)
        {
            case Key.Delete:
                vm.RemoveSelectedCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter:
                vm.PlayItemCommand.Execute(vm.SelectedItem);
                e.Handled = true;
                break;
            // 칸을 따로 띄웠을 때(주 창이 키를 못 받을 때)
            case Key.Space:
                vm.HandleMediaKey("toggle");
                e.Handled = true;
                break;
            case Key.Left or Key.Right:
                vm.HandleMediaKey(e.Key == Key.Right ? "forward" : "back");
                e.Handled = true;
                break;
        }
    }

    // ── 진행바: 잡고 있는 동안은 타이머가 위치를 덮어쓰지 않게 ──

    private void OnSeekStart(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } vm)
            vm.IsSeeking = true;
    }

    private void OnSeekEnd(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } vm)
            vm.IsSeeking = false;
    }

    // ── 음량·속도: 휠 ──

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        ViewModel?.ChangeVolumeBy(e.Delta > 0 ? 5 : -5);
        e.Handled = true;
    }

    private void OnSpeedWheel(object sender, MouseWheelEventArgs e)
    {
        ViewModel?.CycleSpeedCommand.Execute(e.Delta > 0 ? "up-clamp" : "down");
        e.Handled = true;
    }

    private void OnSpeedRightClick(object sender, MouseButtonEventArgs e)
    {
        ViewModel?.CycleSpeedCommand.Execute("down");
        e.Handled = true;
    }
}
