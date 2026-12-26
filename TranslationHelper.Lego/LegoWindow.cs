using System.ComponentModel;
using System.Windows;
using TranslationHelper.Main.Tutor;
using TranslationHelper.Support.UI.Units;

namespace TranslationHelper.Lego;

/// <summary>
/// 레고 추천 창. 가진 부품(번호·색·개수)을 적어 두면 Claude 가 만들 수 있는 모델을 추천·설계하고, 3D 로 그려 본다.
/// 화면은 WebView2 하나(LegoPane)이고, 이 창은 저장과 Claude 호출을 맡는다.
/// </summary>
public sealed class LegoWindow : HelperWindow
{
    private readonly LegoPane _pane;
    private readonly LegoStore _store;
    private readonly LDrawLibrary _library;
    private readonly ClaudeTutor _claude;
    private CancellationTokenSource? _ask;
    private CancellationTokenSource? _download;
    private readonly LegoPhoneServer _phone;
    private readonly Dictionary<string, TaskCompletionSource<string?>> _packing = [];

    public LegoWindow(LegoPane pane, LegoStore store, LDrawLibrary library, ClaudeTutor claude)
    {
        _pane = pane;
        _store = store;
        _library = library;
        _claude = claude;
        _phone = new LegoPhoneServer(store, PackAsync);
        _phone.DesignServed += title => Dispatcher.BeginInvoke(() =>
            pane.Phone(_phone.IsRunning, LegoPhoneServer.LocalAddresses(), sent: title));
        _phone.InventoryReceived += (from, items) => Dispatcher.BeginInvoke(() => pane.PhoneInventory(from, items));
        _phone.AskReceived += ask => Dispatcher.BeginInvoke(() => pane.PhoneAsk(ask));
        _phone.AskCancelled += id => Dispatcher.BeginInvoke(() => pane.PhoneCancel(id));
        pane.PhoneAsked += _phone.FinishAsk;
        pane.Packed += (requestId, content) =>
        {
            if (_packing.Remove(requestId, out var waiting))
                waiting.TrySetResult(content);
        };

        var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
        Title = version is null ? "레고 추천" : $"레고 추천 v{version.ToString(3)}";
        MinWidth = 900;
        MinHeight = 560;
        Content = pane.View;
        ApplySavedBounds();

        pane.Ready += () => pane.Init(store, library.IsReady ? "ready" : "missing");
        pane.InventoryChanged += items =>
        {
            store.Inventory = items;
            store.Save();
        };
        pane.DesignsChanged += designs =>
        {
            store.Designs = designs;
            store.Save();
        };
        pane.GroupsChanged += groups =>
        {
            store.Groups = groups;
            store.Save();
        };
        pane.PhoneRequested += on =>
        {
            if (!on)
            {
                _phone.Stop();
                pane.Phone(false, []);
                return;
            }
            try
            {
                _phone.Start();
                pane.Phone(true, LegoPhoneServer.LocalAddresses());
            }
            catch (Exception ex)
            {
                pane.Phone(false, [], ex is System.Net.Sockets.SocketException
                    ? $"포트 {LegoPhoneServer.HttpPort}/{LegoPhoneServer.DiscoveryPort}를 열지 못했습니다(다른 프로그램이 쓰는 중?): {ex.Message}"
                    : ex.Message);
            }
        };
        pane.DownloadRequested += () => _ = DownloadAsync();
        pane.AskRequested += ask => _ = AskAsync(ask);
        pane.CancelRequested += () => _ask?.Cancel();
        pane.ExportRequested += (fileName, content) =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "휴대폰용 도면 저장",
                FileName = fileName,
                DefaultExt = ".mpd",
                Filter = "LDraw 도면, 부품 포함 (*.mpd)|*.mpd",
            };
            if (dialog.ShowDialog(this) == true)
                System.IO.File.WriteAllText(dialog.FileName, content, new System.Text.UTF8Encoding(false));
        };
        pane.SavePdfRequested += async fileName =>
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "조립 설명서 저장",
                FileName = fileName,
                DefaultExt = ".pdf",
                Filter = "PDF (*.pdf)|*.pdf",
            };
            if (dialog.ShowDialog(this) != true)
            {
                pane.PdfDone(null, null);
                return;
            }
            try
            {
                var ok = await pane.PrintToPdfAsync(dialog.FileName);
                pane.PdfDone(ok ? dialog.FileName : null, ok ? null : "PDF를 만들지 못했습니다.");
            }
            catch (Exception ex)
            {
                pane.PdfDone(null, ex.Message);
            }
        };
        pane.CatalogRequested += async () =>
        {
            try
            {
                var path = await Task.Run(library.EnsureCatalog);
                pane.CatalogReady(path is null ? "부품 라이브러리가 없습니다." : null);
            }
            catch (Exception ex)
            {
                pane.CatalogReady(ex.Message);
            }
        };

        Loaded += async (_, _) => await pane.InitializeAsync();
    }

    /// <summary>휴대폰이 설계를 달라고 할 때: 화면에 도면을 만들어 달라고 하고 답을 기다린다(서버 스레드에서 불린다).</summary>
    private async Task<string?> PackAsync(string id)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var waiting = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(() =>
        {
            _packing[requestId] = waiting;
            _pane.Pack(requestId, id);
        });
        var done = await Task.WhenAny(waiting.Task, Task.Delay(TimeSpan.FromSeconds(45)));
        if (done != waiting.Task)
        {
            await Dispatcher.InvokeAsync(() => _packing.Remove(requestId));
            return null;
        }
        return await waiting.Task;
    }

    private async Task DownloadAsync()
    {
        if (_download is not null)
            return;
        _download = new CancellationTokenSource();
        var last = -1;
        var progress = new Progress<double>(p =>
        {
            var percent = (int)(p * 100);
            if (percent == last)
                return;
            last = percent;
            _pane.Library("downloading", p);
        });
        try
        {
            _pane.Library("downloading");
            await Task.Run(() => _library.DownloadAsync(progress, _download.Token));
            _pane.Library("ready", 1);
        }
        catch (Exception ex)
        {
            _pane.Library("missing", 0, _download.IsCancellationRequested ? "취소했습니다." : ex.Message);
        }
        finally
        {
            _download.Dispose();
            _download = null;
        }
    }

    private async Task AskAsync(LegoAsk ask)
    {
        if (_ask is not null)
            return;
        _ask = new CancellationTokenSource();

        var prompt = ask.Kind switch
        {
            "ideas" => LegoPrompt.Ideas(ask.Parts, ask.Request),
            "fix" => LegoPrompt.Fix(ask.Problems, ask.Request),
            _ => LegoPrompt.Design(ask.Parts, ask.Title, ask.Request),
        };
        var resume = ask.Kind == "fix" && ask.SessionId.Length > 0 ? ask.SessionId : null;

        _pane.ClaudeStart(ask.Kind);
        try
        {
            var reply = await _claude.AskAsync(prompt, resume, _store.Claude,
                new Progress<string>(_pane.Delta), _ask.Token, LegoPrompt.EnsureFile());
            _pane.ClaudeDone(ask.Kind, reply.Text, reply.SessionId, reply.Error, reply.Cancelled);
        }
        catch (Exception ex)
        {
            _pane.ClaudeDone(ask.Kind, "", null, ex.Message, false);
        }
        finally
        {
            _ask.Dispose();
            _ask = null;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _ask?.Cancel();
        _download?.Cancel();
        _phone.Dispose();
        _store.WindowMaximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            _store.WindowLeft = bounds.Left;
            _store.WindowTop = bounds.Top;
            _store.WindowWidth = bounds.Width;
            _store.WindowHeight = bounds.Height;
        }
        _store.Save();
        base.OnClosing(e);
    }

    private void ApplySavedBounds()
    {
        Width = Math.Max(_store.WindowWidth, MinWidth);
        Height = Math.Max(_store.WindowHeight, MinHeight);
        var visible = !double.IsNaN(_store.WindowLeft) && !double.IsNaN(_store.WindowTop)
                      && _store.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
                      && _store.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100
                      && _store.WindowLeft + Width > SystemParameters.VirtualScreenLeft + 100
                      && _store.WindowTop > SystemParameters.VirtualScreenTop - 10;
        if (visible)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _store.WindowLeft;
            Top = _store.WindowTop;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (_store.WindowMaximized)
            WindowState = WindowState.Maximized;
    }
}
