using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace TranslationHelper.Forms.ViewModels;

/// <summary>곡이 끝났을 때 다음에 할 일. 반복 버튼을 누를 때마다 이 순서로 돈다.</summary>
public enum RepeatMode
{
    /// <summary>목록을 끝까지 듣고 멈춘다(오디오북 기본값).</summary>
    StopAfterList,

    /// <summary>목록 끝에서 처음으로 돌아간다.</summary>
    RepeatAll,

    /// <summary>지금 곡만 되풀이한다.</summary>
    RepeatOne,
}

/// <summary>재생목록 한 곡.</summary>
public partial class PlaylistItem(string path) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);

    /// <summary>지금 재생(또는 이어 듣기로 골라 둔) 곡이면 true. 목록에서 ▶ 와 강조색으로 보인다.</summary>
    [ObservableProperty]
    private bool _isCurrent;
}

/// <summary>
/// 번역하면서 오디오북을 듣는 플레이어. WPF MediaPlayer 로 재생한다.
/// 오디오북이라서 곡마다 들은 위치를 기억하고, 다시 틀면 거기서 이어 듣는다.
/// </summary>
public partial class AudioPlayerViewModel : ObservableObject
{
    public static readonly string[] Extensions = [".mp3", ".m4a", ".m4b", ".aac", ".wav", ".wma", ".flac", ".ogg"];
    private static readonly double[] Speeds = [0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0];

    private readonly AppSettings _settings;
    private readonly MediaPlayer _player = new();
    private readonly DispatcherTimer _timer;

    private PlaylistItem? _current;
    private bool _opened;          // _current 가 MediaPlayer 에 열려 있다.
    private double? _pendingSeek;  // 열리고 나면 옮길 위치(이어 듣기).
    private bool _suppressSeek;
    private DateTime _lastSave = DateTime.MinValue;

    public AudioPlayerViewModel(AppSettings settings)
    {
        _settings = settings;
        var audio = settings.Audio;

        _player.MediaOpened += OnMediaOpened;
        _player.MediaEnded += (_, _) => OnMediaEnded();
        _player.MediaFailed += (_, e) =>
        {
            IsPlaying = false;
            _opened = false;
            Status = $"재생 실패: {e.ErrorException?.Message}";
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += OnTick;
        _timer.Start();

        foreach (var path in audio.Playlist.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            Playlist.Add(new PlaylistItem(path));

        _volume = Math.Clamp(audio.Volume, 0, 100);
        _isMuted = audio.Muted;
        _speed = Speeds.Contains(audio.Speed) ? audio.Speed : 1.0;
        _skipSeconds = Math.Clamp(audio.SkipSeconds, 1, 600);
        _repeatMode = Enum.TryParse<RepeatMode>(audio.RepeatMode, out var mode) ? mode : RepeatMode.StopAfterList;
        ApplyVolume();

        // 지난번에 듣던 곡을 골라 두고 위치만 보여 준다(자동 재생은 하지 않는다).
        var last = Playlist.FirstOrDefault(i => SamePath(i.Path, audio.CurrentPath));
        if (last is not null)
        {
            // 열어만 두면 길이와 들은 위치가 진행바에 바로 보인다.
            Load(last, play: false);
            Status = "▶ 를 누르면 지난번 위치부터 이어서 듣습니다";
        }
        else if (Playlist.Count == 0)
        {
            Status = "오디오 파일을 여기로 끌어 놓거나 + 로 추가하세요";
        }
    }

    public ObservableCollection<PlaylistItem> Playlist { get; } = [];

    /// <summary>사용자가 진행바를 잡고 있는 동안엔 타이머가 위치를 덮어쓰지 않는다.</summary>
    public bool IsSeeking { get; set; }

    [ObservableProperty]
    private PlaylistItem? _selectedItem;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private double _positionSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    private double _durationSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeIcon))]
    private double _volume;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeIcon))]
    private bool _isMuted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedLabel))]
    private double _speed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkipBackLabel))]
    [NotifyPropertyChangedFor(nameof(SkipForwardLabel))]
    [NotifyPropertyChangedFor(nameof(SkipTip))]
    private int _skipSeconds;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepeatLabel))]
    private RepeatMode _repeatMode;

    public string PositionText => FormatTime(PositionSeconds);
    public string DurationText => FormatTime(DurationSeconds);
    public string VolumeIcon => IsMuted || Volume <= 0 ? "🔇" : Volume < 50 ? "🔉" : "🔊";
    public string SpeedLabel => $"{Speed:0.##}×";
    public string SkipBackLabel => $"↺{SkipSeconds}";
    public string SkipForwardLabel => $"{SkipSeconds}↻";
    public string SkipTip => $"{SkipSeconds}초씩 이동 (키보드 ←/→). 오른쪽 클릭으로 몇 초씩 옮길지 고릅니다";

    public string RepeatLabel => RepeatMode switch
    {
        RepeatMode.RepeatAll => "🔁 전체 반복",
        RepeatMode.RepeatOne => "🔂 한 곡 반복",
        _ => "➡ 끝나면 정지",
    };

    // ── 설정 반영 ──────────────────────────────────────────

    partial void OnVolumeChanged(double value)
    {
        if (IsMuted && value > 0)
            IsMuted = false;
        ApplyVolume();
        _settings.Audio.Volume = Math.Round(value);
        SaveSoon();
    }

    partial void OnIsMutedChanged(bool value)
    {
        ApplyVolume();
        _settings.Audio.Muted = value;
        SaveSoon();
    }

    partial void OnSpeedChanged(double value)
    {
        _player.SpeedRatio = value;
        _settings.Audio.Speed = value;
        SaveSoon();
    }

    partial void OnSkipSecondsChanged(int value)
    {
        _settings.Audio.SkipSeconds = value;
        SaveSoon();
    }

    [RelayCommand]
    private void SetSkipSeconds(string? seconds) // XAML 의 CommandParameter 는 글자로 온다.
    {
        if (!int.TryParse(seconds, out var value))
            return;
        SkipSeconds = Math.Clamp(value, 1, 600);
        Status = $"←/→ 로 {SkipSeconds}초씩 이동합니다";
    }

    partial void OnRepeatModeChanged(RepeatMode value)
    {
        _settings.Audio.RepeatMode = value.ToString();
        SaveSoon();
    }

    private void ApplyVolume() => _player.Volume = IsMuted ? 0 : Volume / 100.0;

    public void ChangeVolumeBy(double delta) => Volume = Math.Clamp(Volume + delta, 0, 100);

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    /// <summary>속도를 한 칸 올린다(끝에서는 처음으로). "down" 은 한 칸 내린다.</summary>
    [RelayCommand]
    private void CycleSpeed(string? direction)
    {
        var index = Array.IndexOf(Speeds, Speed);
        if (index < 0)
            index = Array.IndexOf(Speeds, 1.0);
        index = direction switch
        {
            "down" => Math.Max(0, index - 1),
            "up-clamp" => Math.Min(Speeds.Length - 1, index + 1), // 휠: 끝에서 넘어가지 않는다.
            _ => (index + 1) % Speeds.Length,
        };
        Speed = Speeds[index];
    }

    [RelayCommand]
    private void CycleRepeat() => RepeatMode = RepeatMode switch
    {
        RepeatMode.StopAfterList => RepeatMode.RepeatAll,
        RepeatMode.RepeatAll => RepeatMode.RepeatOne,
        _ => RepeatMode.StopAfterList,
    };

    // ── 재생목록 ──────────────────────────────────────────

    [RelayCommand]
    private void AddFilesDialog()
    {
        var patterns = string.Join(";", Extensions.Select(e => "*" + e));
        var dialog = new OpenFileDialog
        {
            Title = "오디오 파일 추가",
            Filter = $"오디오 ({patterns})|{patterns}|모든 파일 (*.*)|*.*",
            Multiselect = true,
        };
        if (_current is not null)
            dialog.InitialDirectory = Path.GetDirectoryName(_current.Path);
        if (dialog.ShowDialog() == true)
            AddFiles(dialog.FileNames);
    }

    /// <summary>파일·폴더를 재생목록에 넣는다. 폴더는 안쪽까지 훑고, 이름순으로 넣는다(챕터 순서).</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                try
                {
                    files.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                        .Order(StringComparer.CurrentCultureIgnoreCase));
                }
                catch
                {
                    // 못 읽는 폴더는 건너뛴다.
                }
            }
            else
            {
                files.Add(path);
            }
        }

        var added = 0;
        foreach (var file in files)
        {
            if (!File.Exists(file) || !Extensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                continue;
            if (Playlist.Any(i => SamePath(i.Path, file)))
                continue;
            Playlist.Add(new PlaylistItem(file));
            added++;
        }

        if (added == 0)
            return;
        SavePlaylist();
        Status = $"{added}개 추가 · 모두 {Playlist.Count}개";
        if (_current is null)
            SetCurrent(Playlist[0]);
    }

    public void MoveItem(PlaylistItem source, PlaylistItem? target)
    {
        var from = Playlist.IndexOf(source);
        var to = target is null ? Playlist.Count - 1 : Playlist.IndexOf(target);
        if (from < 0 || to < 0 || from == to)
            return;
        Playlist.Move(from, to);
        SavePlaylist();
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        if (SelectedItem is not { } item)
            return;
        if (ReferenceEquals(item, _current))
        {
            CloseMedia();
            _current = null;
            DurationSeconds = 0;
            SetPositionQuietly(0);
        }
        var index = Playlist.IndexOf(item);
        Playlist.Remove(item);
        _settings.Audio.Positions.Remove(item.Path);
        SelectedItem = Playlist.Count == 0 ? null : Playlist[Math.Min(index, Playlist.Count - 1)];
        SavePlaylist();
    }

    [RelayCommand]
    private void ClearPlaylist()
    {
        CloseMedia();
        _current = null;
        Playlist.Clear();
        _settings.Audio.Positions.Clear();
        DurationSeconds = 0;
        SetPositionQuietly(0);
        SavePlaylist();
        Status = "재생목록을 비웠습니다";
    }

    [RelayCommand]
    private void OpenFileLocation()
    {
        if (SelectedItem is { } item && File.Exists(item.Path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Path}\"") { UseShellExecute = true });
    }

    /// <summary>고른 곡의 들은 위치를 지우고 처음부터 듣게 한다.</summary>
    [RelayCommand]
    private void RestartSelected()
    {
        if (SelectedItem is not { } item)
            return;
        _settings.Audio.Positions.Remove(item.Path);
        PlayItem(item);
    }

    // ── 재생 ──────────────────────────────────────────────

    /// <summary>곡을 열어 재생한다. 들은 위치가 있으면 거기서부터(끝 무렵이면 처음부터).</summary>
    [RelayCommand]
    private void PlayItem(PlaylistItem? item)
    {
        item ??= SelectedItem ?? _current ?? Playlist.FirstOrDefault();
        if (item is not null)
            Load(item, play: true);
    }

    private void Load(PlaylistItem item, bool play)
    {
        if (!File.Exists(item.Path))
        {
            Status = "파일이 없습니다";
            return;
        }

        RememberPosition();
        SetCurrent(item);
        _pendingSeek = _settings.Audio.Positions.GetValueOrDefault(item.Path);
        DurationSeconds = 0;
        SetPositionQuietly(_pendingSeek ?? 0);
        try
        {
            _player.Open(new Uri(item.Path, UriKind.Absolute));
            _opened = true;
            if (play)
                StartPlayback();
            else
            {
                _player.Pause();
                IsPlaying = false;
            }
        }
        catch (Exception ex)
        {
            IsPlaying = false;
            Status = $"재생 실패: {ex.Message}";
        }
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (_current is null || !_opened)
        {
            PlayItem(_current);
            return;
        }

        if (IsPlaying)
        {
            _player.Pause();
            IsPlaying = false;
            Status = "일시정지";
            RememberPosition();
            _settings.Save();
        }
        else
        {
            StartPlayback();
        }
    }

    [RelayCommand]
    private void Stop()
    {
        if (_current is null)
            return;
        RememberPosition();
        _player.Stop();
        IsPlaying = false;
        Status = "정지 (▶ 를 누르면 이어서 듣습니다)";
        _settings.Save();
    }

    [RelayCommand]
    private void Next() => PlayAt(+1, wrap: RepeatMode == RepeatMode.RepeatAll);

    [RelayCommand]
    private void Previous()
    {
        // 곡 앞부분을 지났으면 이 곡의 처음으로, 아니면 앞 곡으로.
        if (_opened && _player.Position.TotalSeconds > 5)
        {
            SeekTo(0);
            return;
        }
        PlayAt(-1, wrap: RepeatMode == RepeatMode.RepeatAll);
    }

    /// <summary>오디오 칸이 활성화돼 있을 때 누른 글자 키. 설정한 단축키면 처리하고 true.</summary>
    public bool HandlePaneKey(System.Windows.Input.Key key)
    {
        var name = key.ToString();
        var audio = _settings.Audio;
        string? action = name == audio.KeyBack ? "back"
            : name == audio.KeyForward ? "forward"
            : name == audio.KeyFineBack ? "fine-back"
            : name == audio.KeyFineForward ? "fine-forward"
            : null;
        if (action is null)
            return false;
        HandleMediaKey(action);
        return true;
    }

    /// <summary>설정 창에서 고친 단축키와 이동 초를 넣는다.</summary>
    public void ApplyShortcuts(int skip, int fineSkip, string back, string forward, string fineBack, string fineForward,
        bool arrowKeysEverywhere)
    {
        var audio = _settings.Audio;
        audio.ArrowKeysEverywhere = arrowKeysEverywhere;
        audio.FineSkipSeconds = Math.Clamp(fineSkip, 1, 600);
        audio.KeyBack = back;
        audio.KeyForward = forward;
        audio.KeyFineBack = fineBack;
        audio.KeyFineForward = fineForward;
        SkipSeconds = Math.Clamp(skip, 1, 600); // 저장도 여기서 된다.
        _settings.Save();
    }

    /// <summary>키보드: "toggle"(Space), "back"/"forward"(←/→, 기본 이동), "fine-back"/"fine-forward"(조금 이동).</summary>
    public void HandleMediaKey(string action)
    {
        switch (action)
        {
            case "fine-back":
                SeekBy(-_settings.Audio.FineSkipSeconds);
                break;
            case "fine-forward":
                SeekBy(_settings.Audio.FineSkipSeconds);
                break;
            case "toggle":
                PlayPause();
                break;
            case "back":
                SkipBack();
                break;
            case "forward":
                SkipForward();
                break;
        }
    }

    [RelayCommand]
    private void SkipBack() => SeekBy(-SkipSeconds);

    [RelayCommand]
    private void SkipForward() => SeekBy(SkipSeconds);

    public void SeekBy(double delta)
    {
        if (!_opened)
            return;
        SeekTo(_player.Position.TotalSeconds + delta);
    }

    private void SeekTo(double seconds)
    {
        if (DurationSeconds > 0)
            seconds = Math.Min(seconds, DurationSeconds);
        seconds = Math.Max(0, seconds);
        _player.Position = TimeSpan.FromSeconds(seconds);
        SetPositionQuietly(seconds);
    }

    private void StartPlayback()
    {
        _player.Play();
        // MediaPlayer 는 열거나 멈췄다 다시 틀면 속도가 1로 돌아가므로 매번 다시 넣는다.
        _player.SpeedRatio = Speed;
        IsPlaying = true;
        Status = "";
    }

    private void PlayAt(int step, bool wrap)
    {
        if (Playlist.Count == 0)
            return;
        var index = (_current is null ? -1 : Playlist.IndexOf(_current)) + step;
        if (index < 0 || index >= Playlist.Count)
        {
            if (!wrap)
            {
                if (index >= Playlist.Count)
                {
                    _player.Stop();
                    IsPlaying = false;
                    Status = "목록을 다 들었습니다";
                }
                return;
            }
            index = (index % Playlist.Count + Playlist.Count) % Playlist.Count;
        }
        // 다른 곡으로 넘어갈 때는 그 곡의 들은 위치부터.
        PlayItem(Playlist[index]);
    }

    private void OnMediaEnded()
    {
        if (_current is not null)
            _settings.Audio.Positions.Remove(_current.Path); // 다 들은 곡은 다음에 처음부터.

        if (RepeatMode == RepeatMode.RepeatOne && _current is not null)
            PlayItem(_current);
        else
            PlayAt(+1, wrap: RepeatMode == RepeatMode.RepeatAll);
        _settings.Save();
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (_player.NaturalDuration.HasTimeSpan)
            DurationSeconds = _player.NaturalDuration.TimeSpan.TotalSeconds;

        if (_pendingSeek is { } seek)
        {
            _pendingSeek = null;
            // 거의 끝난 곳이면 처음부터 듣는다.
            if (seek > 0 && (DurationSeconds <= 0 || seek < DurationSeconds - 5))
                SeekTo(Math.Max(0, IsPlaying ? seek - 2 : seek)); // 바로 틀 때는 끊긴 문장을 다시 듣게 2초 앞에서.
        }
        _player.SpeedRatio = Speed;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_opened || _pendingSeek is not null)
            return;
        if (_player.NaturalDuration.HasTimeSpan)
            DurationSeconds = _player.NaturalDuration.TimeSpan.TotalSeconds;
        if (!IsSeeking)
            SetPositionQuietly(_player.Position.TotalSeconds);

        // 들은 위치는 재생 중에 가끔 저장해 둔다(앱이 갑자기 꺼져도 이어 듣게).
        if (IsPlaying && DateTime.UtcNow - _lastSave > TimeSpan.FromSeconds(15))
        {
            RememberPosition();
            _settings.Save();
            _lastSave = DateTime.UtcNow;
        }
    }

    /// <summary>진행바를 사용자가 움직이면 그 위치로 간다.</summary>
    partial void OnPositionSecondsChanged(double value)
    {
        if (_suppressSeek || _current is null)
            return;
        if (_opened)
            _player.Position = TimeSpan.FromSeconds(value);
        else
            _settings.Audio.Positions[_current.Path] = value; // 아직 안 열었으면 거기서부터 틀게 한다.
    }

    private void SetPositionQuietly(double seconds)
    {
        _suppressSeek = true;
        PositionSeconds = seconds;
        _suppressSeek = false;
    }

    private void SetCurrent(PlaylistItem item)
    {
        if (_current is not null)
            _current.IsCurrent = false;
        _current = item;
        item.IsCurrent = true;
        SelectedItem = item;
        _settings.Audio.CurrentPath = item.Path;
    }

    private void CloseMedia()
    {
        RememberPosition();
        _player.Close();
        _opened = false;
        IsPlaying = false;
        if (_current is not null)
            _current.IsCurrent = false;
    }

    private void RememberPosition()
    {
        if (_current is null || !_opened || _pendingSeek is not null)
            return;
        var position = _player.Position.TotalSeconds;
        if (position > 1)
            _settings.Audio.Positions[_current.Path] = Math.Round(position, 1);
    }

    private void SavePlaylist()
    {
        _settings.Audio.Playlist = Playlist.Select(i => i.Path).ToList();
        // 목록에서 빠진 파일의 위치는 버린다.
        foreach (var path in _settings.Audio.Positions.Keys.Where(p => !Playlist.Any(i => SamePath(i.Path, p))).ToList())
            _settings.Audio.Positions.Remove(path);
        if (_current is null)
            _settings.Audio.CurrentPath = "";
        _settings.Save();
    }

    /// <summary>슬라이더를 끌 때마다 파일을 쓰지 않게 조금 모았다가 저장한다.</summary>
    private DispatcherTimer? _saveTimer;

    private void SaveSoon()
    {
        _saveTimer ??= CreateSaveTimer();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private DispatcherTimer CreateSaveTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _settings.Save();
        };
        return timer;
    }

    /// <summary>창을 닫을 때: 들은 위치를 남긴다(저장은 창이 설정을 저장할 때 같이 된다).</summary>
    public void Shutdown()
    {
        RememberPosition();
        _player.Close();
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0)
            seconds = 0;
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");
    }
}
