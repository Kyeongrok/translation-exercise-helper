using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using TranslationHelper.Main;
using TranslationHelper.Main.History;
using TranslationHelper.Main.Input;
using TranslationHelper.Main.Panes;
using TranslationHelper.Main.Tutor;

namespace TranslationHelper.Forms.ViewModels;

/// <summary>
/// 화면 셋(PDF·에디터·교정)을 잇는다.
/// PDF 에서 드래그 → 원문 칸, 에디터에서 :check → 원문 + 커서 문단을 claude 로 보내 교정 화면에 흘려 보낸다.
/// </summary>
public partial class MainWindowViewModel : ObservableObject
{
    public static readonly string[] Models = ["opus", "sonnet", "haiku"];

    /// <summary>타이틀바에 보이는 앱 버전(릴리즈 태그에서 온다). 예: v0.1.1</summary>
    public static string AppVersion { get; } =
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version is { } v ? $"v{v.ToString(3)}" : "";

    private readonly AppSettings _settings;
    private readonly PdfPane _pdf;
    private readonly EditorPane _editor;
    private readonly FeedbackPane _feedback;
    private readonly ClaudeTutor _tutor;
    private readonly HistoryStore _store;

    private CancellationTokenSource? _cts;
    private bool _suppressShow;

    // 번역 파일 상태
    private string? _markdownPath;
    private DateTime _markdownStamp;
    private bool _markdownCrlf;
    private bool _markdownBom;
    private bool _closeAfterSave;

    // Vim 모드와 한/영
    private string _vimMode = "normal";
    private int? _insertIme;

    public MainWindowViewModel(
        AppSettings settings, PdfPane pdf, EditorPane editor, FeedbackPane feedback, ClaudeTutor tutor, HistoryStore store,
        AudioPlayerViewModel audio)
    {
        _settings = settings;
        _pdf = pdf;
        _editor = editor;
        _feedback = feedback;
        _tutor = tutor;
        _store = store;

        History = new ObservableCollection<HistoryEntry>(store.Load());
        _model = settings.Tutor.Model;

        _pdf.SelectionChanged += (text, page) =>
        {
            SourceText = text;
            SourcePage = page ?? _currentPage;
        };
        _pdf.PageChanged += page => CurrentPage = page;
        _pdf.DocumentLoaded += (_, title) => PdfTitle = string.IsNullOrWhiteSpace(title) || title == "PDF.js viewer"
            ? Path.GetFileNameWithoutExtension(_pdf.CurrentPath ?? "")
            : title;
        _pdf.CheckRequested += () => _editor.RequestCheck();

        _editor.SaveRequested += SaveMarkdown;
        _editor.CheckRequested += (text, section, line) => _ = CheckAsync(text, section, line);
        _editor.DirtyChanged += dirty => IsDirty = dirty;
        _editor.ModeChanged += OnVimMode;
        _editor.ImeOffRequested += () => ImeSwitcher.SwitchToEnglish();
        _editor.OpenFileRequested += OpenMarkdown;
        _editor.NewFileRequested += NewMarkdown;

        _feedback.AskRequested += question => _ = AskAsync(question);
        _feedback.CancelRequested += Cancel;

        // 어느 화면에서든 Space 로 오디오 재생/일시정지, ←/→ 로 앞뒤 이동.
        foreach (var pane in new WebPane[] { _pdf, _editor, _feedback })
            pane.MediaKeyPressed += audio.HandleMediaKey;
    }

    /// <summary>창이 저장을 마치고 닫혀도 될 때.</summary>
    public event Action? CloseRequested;

    public ObservableCollection<HistoryEntry> History { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceHeader))]
    private string _sourceText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceHeader))]
    private int? _sourcePage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PdfInfo))]
    private int? _currentPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PdfInfo))]
    private string _pdfTitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MarkdownInfo))]
    private string _markdownName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MarkdownInfo))]
    private bool _isDirty;

    [ObservableProperty]
    private string _editorMode = "NORMAL";

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private HistoryEntry? _selectedEntry;

    [ObservableProperty]
    private string _model;

    public string SourceHeader => string.IsNullOrWhiteSpace(SourceText)
        ? "원문 — PDF에서 드래그하세요"
        : SourcePage is { } p ? $"원문 · p.{p}" : "원문";

    public string PdfInfo => string.IsNullOrEmpty(PdfTitle)
        ? ""
        : CurrentPage is { } p ? $"{PdfTitle} · p.{p}" : PdfTitle;

    public string MarkdownInfo => string.IsNullOrEmpty(MarkdownName) ? "" : IsDirty ? $"{MarkdownName} ●" : MarkdownName;

    partial void OnModelChanged(string value)
    {
        _settings.Tutor.Model = value;
        _settings.Save();
    }

    partial void OnSelectedEntryChanged(HistoryEntry? value)
    {
        if (value is not null && !_suppressShow)
            _feedback.Show(value);
    }

    // ── 시작 ────────────────────────────────────────────

    /// <summary>창이 뜬 뒤(컨트롤이 화면 트리에 붙은 뒤) 부른다.</summary>
    public void Start()
    {
        if (File.Exists(_settings.LastPdfPath))
            _pdf.Open(_settings.LastPdfPath);
        if (File.Exists(_settings.LastMarkdownPath))
            LoadMarkdown(_settings.LastMarkdownPath);

        // 탭 뒤에 숨은 화면은 보일 때 초기화가 끝나므로 서로 기다리지 않게 따로 띄운다.
        foreach (var pane in new WebPane[] { _pdf, _editor, _feedback })
            _ = InitPaneAsync(pane);

        if (History.Count > 0)
            SelectedEntry = History[0];
    }

    private async Task InitPaneAsync(WebPane pane)
    {
        try
        {
            await pane.InitializeAsync();
        }
        catch (Exception ex)
        {
            Status = $"화면 초기화 실패: {ex.Message}";
        }
    }

    // ── 파일 ────────────────────────────────────────────

    [RelayCommand]
    private void OpenPdf()
    {
        var dialog = new OpenFileDialog { Filter = "PDF (*.pdf)|*.pdf", Title = "책 PDF 열기" };
        if (File.Exists(_settings.LastPdfPath))
            dialog.InitialDirectory = Path.GetDirectoryName(_settings.LastPdfPath);
        if (dialog.ShowDialog() != true)
            return;

        _settings.LastPdfPath = dialog.FileName;
        _settings.Save();
        PdfTitle = Path.GetFileNameWithoutExtension(dialog.FileName);
        _pdf.Open(dialog.FileName);
    }

    [RelayCommand]
    private void OpenMarkdown()
    {
        if (IsDirty && MessageBox.Show("저장하지 않은 번역이 있습니다. 버리고 다른 파일을 열까요?", "번역 파일",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var dialog = new OpenFileDialog
        {
            Filter = "마크다운 (*.md;*.markdown;*.txt)|*.md;*.markdown;*.txt|모든 파일 (*.*)|*.*",
            Title = "번역 파일 열기 (없으면 새 이름을 입력)",
            CheckFileExists = false,
        };
        if (File.Exists(_settings.LastMarkdownPath))
            dialog.InitialDirectory = Path.GetDirectoryName(_settings.LastMarkdownPath);
        if (dialog.ShowDialog() != true)
            return;

        if (!File.Exists(dialog.FileName))
            File.WriteAllText(dialog.FileName, "", new UTF8Encoding(false));
        LoadMarkdown(dialog.FileName);
    }

    /// <summary>새 마크다운 파일을 만들어 연다. 기본 이름은 지금 연 책 제목.</summary>
    private void NewMarkdown()
    {
        if (IsDirty && MessageBox.Show("저장하지 않은 번역이 있습니다. 버리고 새 파일을 만들까요?", "번역 파일",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var dialog = new SaveFileDialog
        {
            Filter = "마크다운 (*.md)|*.md|모든 파일 (*.*)|*.*",
            Title = "새 번역 파일 만들기",
            DefaultExt = ".md",
            OverwritePrompt = false, // 이미 있는 파일을 고르면 지우지 않고 그대로 연다.
            FileName = string.IsNullOrWhiteSpace(PdfTitle) ? "번역.md" : $"{PdfTitle} 번역.md",
        };
        if (File.Exists(_settings.LastMarkdownPath))
            dialog.InitialDirectory = Path.GetDirectoryName(_settings.LastMarkdownPath);
        else if (File.Exists(_settings.LastPdfPath))
            dialog.InitialDirectory = Path.GetDirectoryName(_settings.LastPdfPath);
        if (dialog.ShowDialog() != true)
            return;

        if (File.Exists(dialog.FileName))
        {
            LoadMarkdown(dialog.FileName, "이미 있는 파일이라 그대로 열었습니다");
            return;
        }
        File.WriteAllText(dialog.FileName, "", new UTF8Encoding(false));
        LoadMarkdown(dialog.FileName, "새 번역 파일을 만들었습니다");
    }

    private void LoadMarkdown(string path, string? toast = null)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            _markdownBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var raw = new UTF8Encoding(false).GetString(bytes, _markdownBom ? 3 : 0, bytes.Length - (_markdownBom ? 3 : 0));
            _markdownCrlf = raw.Contains("\r\n");
            _markdownPath = path;
            _markdownStamp = File.GetLastWriteTimeUtc(path);
            MarkdownName = Path.GetFileName(path);
            IsDirty = false;

            _settings.LastMarkdownPath = path;
            _settings.Save();
            _editor.Load(raw.Replace("\r\n", "\n"), _settings.MarkdownLines.GetValueOrDefault(path, 1));
            if (toast is not null)
                _editor.Toast(toast);
        }
        catch (Exception ex)
        {
            Status = $"번역 파일을 못 열었습니다: {ex.Message}";
        }
    }

    private void SaveMarkdown(string text, int line)
    {
        if (_markdownPath is null)
            return;
        try
        {
            var content = _markdownCrlf ? text.Replace("\n", "\r\n") : text;
            File.WriteAllText(_markdownPath, content, new UTF8Encoding(_markdownBom));
            _markdownStamp = File.GetLastWriteTimeUtc(_markdownPath);
            _settings.MarkdownLines[_markdownPath] = line;
            _settings.Save();
            IsDirty = false;
            _editor.NotifySaved();
            Status = "";
        }
        catch (Exception ex)
        {
            Status = $"저장 실패: {ex.Message}";
            _closeAfterSave = false;
            return;
        }

        if (_closeAfterSave)
            CloseRequested?.Invoke();
    }

    /// <summary>창이 다시 활성화될 때: 다른 편집기(Zed 등)에서 파일을 고쳤으면 다시 불러온다.</summary>
    public void OnActivated()
    {
        if (_markdownPath is null || !File.Exists(_markdownPath))
            return;
        if (File.GetLastWriteTimeUtc(_markdownPath) == _markdownStamp)
            return;

        if (IsDirty)
            Status = "번역 파일이 다른 곳에서 바뀌었습니다. 여기서 저장하면 덮어씁니다.";
        else
            LoadMarkdown(_markdownPath, "다른 곳에서 바뀐 내용을 다시 불러왔습니다");
    }

    /// <summary>닫아도 되면 true. 저장 안 한 번역이 있으면 물어보고, 저장하기로 하면 저장이 끝난 뒤 CloseRequested 를 낸다.</summary>
    public bool CanClose()
    {
        if (!IsDirty || _closeAfterSave)
            return true;

        var answer = MessageBox.Show("저장하지 않은 번역이 있습니다. 저장할까요?", "번역 도우미",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.No)
            return true;
        if (answer == MessageBoxResult.Yes)
        {
            _closeAfterSave = true;
            _editor.RequestSave();
        }
        return false;
    }

    /// <summary>창 배치를 처음 모양으로(도킹은 뷰가 맡는다).</summary>
    public event Action? LayoutResetRequested;

    [RelayCommand]
    private void ResetLayout() => LayoutResetRequested?.Invoke();

    /// <summary>왼쪽 위 ☰ 메뉴를 띄워 달라(메뉴와 설정 창은 뷰가 맡는다). 인자는 메뉴를 붙일 버튼.</summary>
    public event Action<FrameworkElement>? MainMenuRequested;

    [RelayCommand]
    private void ShowMainMenu(FrameworkElement? anchor)
    {
        if (anchor is not null)
            MainMenuRequested?.Invoke(anchor);
    }

    /// <summary>칸 숨기기/보이기 메뉴를 띄워 달라(도킹은 뷰가 맡는다). 인자는 메뉴를 붙일 버튼.</summary>
    public event Action<FrameworkElement>? PanesMenuRequested;

    [RelayCommand]
    private void ShowPanesMenu(FrameworkElement? anchor)
    {
        if (anchor is not null)
            PanesMenuRequested?.Invoke(anchor);
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        TutorPrompt.EnsureFile();
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Data}\"") { UseShellExecute = true });
    }

    // ── 원문 ────────────────────────────────────────────

    [RelayCommand]
    private void ClearSource()
    {
        SourceText = "";
        SourcePage = null;
    }

    // ── 교정 ────────────────────────────────────────────

    /// <summary>버튼·Ctrl+Enter(에디터 밖): 에디터에게 커서 문단을 달라고 한다.</summary>
    [RelayCommand]
    private void Check() => _editor.RequestCheck();

    private async Task CheckAsync(string translation, string section, int line)
    {
        if (IsBusy)
        {
            _editor.Toast("교정을 받는 중입니다");
            return;
        }

        var entry = new HistoryEntry
        {
            PdfPath = _pdf.CurrentPath ?? "",
            Book = PdfTitle,
            Page = SourcePage ?? CurrentPage,
            MarkdownPath = _markdownPath ?? "",
            Line = line,
            Section = section,
            Source = SourceText.Trim(),
            Translation = translation,
        };
        History.Insert(0, entry);
        _suppressShow = true;
        SelectedEntry = entry;
        _suppressShow = false;
        _feedback.Show(entry);

        var prompt = TutorPrompt.BuildCheck(entry.Source, entry.Translation, entry.Book, entry.Section, entry.Page);
        var reply = await RunAsync(entry, prompt, null, piece => entry.Feedback += piece);
        if (reply is not null)
        {
            entry.SessionId = reply.SessionId;
            if (!reply.Ok && entry.Feedback.Length == 0)
            {
                // 아무 답도 못 받았으면 기록에 남기지 않는다.
                History.Remove(entry);
            }
        }
        _store.Save(History);
    }

    private async Task AskAsync(string question)
    {
        var entry = SelectedEntry;
        if (entry is null || IsBusy || string.IsNullOrWhiteSpace(question))
            return;

        var followUp = new FollowUp { Question = question };
        entry.FollowUps.Add(followUp);
        _feedback.AskStart(question);

        var reply = entry.SessionId is null
            ? null
            : await RunAsync(entry, question, entry.SessionId, piece => followUp.Answer += piece);

        // 세션이 없거나 이어지지 않으면 앞선 교정을 함께 넣어 새로 묻는다.
        if (reply is null || (reply.Error is not null && followUp.Answer.Length == 0))
        {
            var context = TutorPrompt.BuildFollowUpWithContext(
                TutorPrompt.BuildCheck(entry.Source, entry.Translation, entry.Book, entry.Section, entry.Page),
                entry.Feedback, question);
            reply = await RunAsync(entry, context, null, piece => followUp.Answer += piece);
            if (reply?.SessionId is { } sid)
                entry.SessionId = sid;
        }
        _store.Save(History);
    }

    /// <summary>claude 를 부르고 답 조각을 교정 화면과 기록에 동시에 흘린다.</summary>
    private async Task<TutorReply?> RunAsync(HistoryEntry entry, string prompt, string? resume, Action<string> append)
    {
        _cts = new CancellationTokenSource();
        IsBusy = true;
        entry.IsRunning = true;
        _feedback.SetBusy(true);
        Status = "교정 받는 중…";

        // Progress 는 만든 스레드(UI)로 순서대로 넘겨준다.
        var progress = new Progress<string>(piece =>
        {
            append(piece);
            _feedback.Delta(piece);
        });

        TutorReply? reply = null;
        try
        {
            reply = await _tutor.AskAsync(prompt, resume, _settings.Tutor, progress, _cts.Token);
            // Progress 로 보낸 마지막 조각들이 먼저 처리되게 한 번 양보한다.
            await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);

            if (reply.Cancelled)
            {
                Status = "중지했습니다";
                _feedback.Error("중지했습니다.");
            }
            else if (reply.Error is { } error)
            {
                _feedback.Error(error);
                Status = "교정 실패";
            }
            else
                Status = "";
        }
        catch (Exception ex)
        {
            _feedback.Error(ex.Message);
            Status = "교정 실패";
        }
        finally
        {
            entry.IsRunning = false;
            IsBusy = false;
            _feedback.SetBusy(false);
            _cts.Dispose();
            _cts = null;
        }
        return reply;
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void DeleteEntry(HistoryEntry? entry)
    {
        if (entry is null || entry.IsRunning)
            return;
        History.Remove(entry);
        _store.Save(History);
    }

    // ── Vim 모드 → 한/영 ─────────────────────────────────

    private static bool IsTyping(string mode) => mode is "insert" or "replace";

    private void OnVimMode(string mode)
    {
        EditorMode = mode.ToUpperInvariant();
        var wasTyping = IsTyping(_vimMode);
        if (IsTyping(mode))
        {
            // 입력 모드로 들어가면 지난번 입력 모드에서 쓰던 한/영으로 되돌린다.
            if (!wasTyping && _insertIme is { } ime && (ime & ImeSwitcher.NativeBit) != 0)
                ImeSwitcher.SetMode(ime);
        }
        else
        {
            var before = ImeSwitcher.SwitchToEnglish();
            if (wasTyping)
                _insertIme = before;
        }
        _vimMode = mode;
    }
}
