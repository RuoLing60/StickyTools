using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StickyTools.App.Services;

namespace StickyTools.App.Helpers;

/// <summary>
/// 把輸入法的組字視窗／選字視窗釘在游標旁邊。
///
/// 為什麼需要：便利貼是不透明嗎？不是——它是 WindowStyle=None + AllowsTransparency=True
/// 的分層視窗。WPF 在這種視窗上常常沒把「游標在哪」正確交給輸入法，於是微軟注音/拼音
/// 會把組字視窗丟到整個螢幕的左上角 (0,0)，要連按 Enter 才進得去。
///
/// 舊版只在 TextInputStart / TextInputUpdate 之後才補救，等於「先擺錯再修正」，
/// 而且 WPF 之後還會自己再定位一次，把我們的設定蓋掉。這裡改成：
/// 1. 掛在視窗訊息上，WM_IME_STARTCOMPOSITION 一發生就先釘位置；
/// 2. 再用比較低的優先權補一次，蓋掉 WPF 自己排的錯誤位置；
/// 3. 視窗重新啟用時，把上一次卡住的組字狀態取消掉（這是「打字卡住」的來源之一）。
/// </summary>
internal static class ImeHelper
{
    private const int CfsPoint = 0x0002;
    private const int CfsCandidatePos = 0x0040;

    private const int WmImeStartComposition = 0x010D;
    private const int WmImeComposition = 0x010F;
    private const int WmImeNotify = 0x0282;

    private const int ImnOpenCandidate = 0x0005;
    private const int ImnChangeCandidate = 0x0003;
    private const int ImnSetCompositionPos = 0x000C;

    private const int NiCompositionStr = 0x0015;
    private const int CpsCancel = 0x0004;

    private sealed class HookState
    {
        public HwndSource? Source;
        public HwndSourceHook? Hook;
        public bool PinPending;
        public bool Pinning;
        public bool Closed;
        public int LastX = int.MinValue;
        public int LastY = int.MinValue;
    }

    private static readonly ConditionalWeakTable<Window, HookState> States = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm
    {
        public int Style;
        public NativePoint CurrentPos;
        public NativeRect Area;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CandidateForm
    {
        public int Index;
        public int Style;
        public NativePoint CurrentPos;
        public NativeRect Area;
    }

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hImc);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ImmSetCompositionWindow(IntPtr hImc, ref CompositionForm form);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ImmSetCandidateWindow(IntPtr hImc, ref CandidateForm form);

    [DllImport("imm32.dll")]
    private static extern bool ImmNotifyIME(IntPtr hImc, int action, int index, int value);

    /// <summary>
    /// 安裝在便利貼視窗上。可以重複呼叫；同一條視窗只會掛一次。
    /// </summary>
    public static void Attach(Window owner)
    {
        if (owner is null) return;

        try
        {
            var handle = new WindowInteropHelper(owner).Handle;
            if (handle != IntPtr.Zero)
            {
                Hook(owner, handle);
                return;
            }

            // 視窗還沒拿到 HWND 時，等它建立好再掛。
            owner.SourceInitialized += (_, _) =>
            {
                try
                {
                    Hook(owner, new WindowInteropHelper(owner).Handle);
                }
                catch
                {
                    // 掛不上就算了，不要影響打字。
                }
            };
        }
        catch
        {
            // 同上。
        }
    }

    private static void Hook(Window owner, IntPtr handle)
    {
        if (handle == IntPtr.Zero) return;

        var state = States.GetOrCreateValue(owner);
        if (state.Hook is not null || state.Closed) return;

        var source = HwndSource.FromHwnd(handle);
        if (source is null) return;

        HwndSourceHook hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (state.Closed || state.Pinning) return IntPtr.Zero;

            switch (msg)
            {
                case WmImeStartComposition:
                    Diagnostics.ImeHook++;
                    // 輸入法剛要開組字視窗：先立刻釘一次，搶在 WPF 定位之前。
                    PinToFocused(owner);
                    PostPin(owner, state);
                    break;

                case WmImeComposition:
                    Diagnostics.ImeHook++;
                    PostPin(owner, state);
                    break;

                case WmImeNotify:
                {
                    var command = (int)wParam.ToInt64();
                    // 只回應候選字窗開啟／變動或組字位置查詢。
                    // 忽略 IMN_SETCANDIDATEPOS 等由我們自己呼叫 ImmSet* 觸發的訊息，
                    // 避免形成 WM_IME_NOTIFY 自我回授的無限迴圈。
                    if (command is ImnOpenCandidate or ImnChangeCandidate or ImnSetCompositionPos)
                    {
                        Diagnostics.ImeHook++;
                        PostPin(owner, state);
                    }
                    break;
                }
            }

            return IntPtr.Zero;
        };

        state.Source = source;
        state.Hook = hook;
        source.AddHook(hook);

        owner.Closed += (_, _) =>
        {
            state.Closed = true;
            state.PinPending = false;
            try
            {
                if (state.Source is not null && state.Hook is not null)
                    state.Source.RemoveHook(state.Hook);
            }
            catch
            {
                // 關閉時忽略移除失敗。
            }
            state.Source = null;
            state.Hook = null;
        };
    }

    /// <summary>
    /// 以較低的優先權再釘一次，並用旗標合併重複排程，避免塞爆 Dispatcher。
    /// WPF 的文字編輯器會在訊息處理過程中自己設定組字視窗位置（而且常常是錯的），
    /// 所以要排在它後面才不會被蓋掉。
    /// </summary>
    private static void PostPin(Window owner, HookState state)
    {
        if (state.Closed || state.PinPending) return;
        state.PinPending = true;

        try
        {
            owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                state.PinPending = false;
                if (state.Closed) return;
                PinToFocused(owner);
            }), DispatcherPriority.Background);
        }
        catch
        {
            state.PinPending = false;
            // 視窗關閉中就忽略。
        }
    }

    /// <summary>把組字視窗釘到目前有焦點的那個輸入框（內文或標題列都適用）。</summary>
    public static void PinToFocused(Window? owner)
    {
        if (owner is null) return;

        var state = States.GetOrCreateValue(owner);
        if (state.Closed || state.Pinning) return;

        try
        {
            var target = FindFocusedTextBox(owner);
            if (target is null || !target.IsKeyboardFocusWithin) return;
            Pin(owner, target, state);
        }
        catch
        {
            // 不要讓輸入法的外觀問題影響打字。
        }
    }

    /// <summary>相容舊呼叫點：指定 RichTextBox 直接釘位置。</summary>
    public static void PinToCaret(Window? owner, RichTextBox? editor)
    {
        if (owner is null || editor is null || !editor.IsKeyboardFocusWithin) return;

        var state = States.GetOrCreateValue(owner);
        if (state.Closed || state.Pinning) return;

        try
        {
            Pin(owner, editor, state);
        }
        catch
        {
            // 同上。
        }
    }

    /// <summary>
    /// 視窗重新啟用時，取消上一次沒結束的組字。輸入法狀態卡住時，
    /// 之後打的字會一直進不了編輯區，這裡是讓它自己恢復的最後一道保險。
    /// </summary>
    public static void ResetStaleComposition(Window? owner)
    {
        if (owner is null) return;

        try
        {
            var handle = new WindowInteropHelper(owner).Handle;
            if (handle == IntPtr.Zero) return;

            var himc = ImmGetContext(handle);
            if (himc == IntPtr.Zero) return;

            try
            {
                ImmNotifyIME(himc, NiCompositionStr, CpsCancel, 0);
            }
            finally
            {
                ImmReleaseContext(handle, himc);
            }
        }
        catch
        {
            // 同上。
        }
    }

    private static TextBoxBase? FindFocusedTextBox(Window owner)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        while (focused is not null)
        {
            if (focused is TextBoxBase box) return box;

            focused = focused is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(focused)
                : LogicalTreeHelper.GetParent(focused);

            if (ReferenceEquals(focused, owner)) break;
        }

        return null;
    }

    private static void Pin(Window owner, TextBoxBase editor, HookState state)
    {
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero) return;

        var rect = CaretRect(editor);
        if (rect.IsEmpty) return;

        var screen = editor.PointToScreen(new Point(rect.Left, rect.Bottom));
        var point = new NativePoint
        {
            X = (int)Math.Round(screen.X),
            Y = (int)Math.Round(screen.Y)
        };

        // 游標座標沒變就不要重複呼叫 ImmSet*，降低輸入法重新排版與訊息回授。
        if (point.X == state.LastX && point.Y == state.LastY) return;

        var himc = ImmGetContext(handle);
        if (himc == IntPtr.Zero) return;

        state.Pinning = true;
        try
        {
            Diagnostics.ImePin++;
            var composition = new CompositionForm
            {
                Style = CfsPoint,
                CurrentPos = point
            };
            ImmSetCompositionWindow(himc, ref composition);

            var candidate = new CandidateForm
            {
                Style = CfsCandidatePos,
                CurrentPos = point
            };
            ImmSetCandidateWindow(himc, ref candidate);

            state.LastX = point.X;
            state.LastY = point.Y;
        }
        finally
        {
            state.Pinning = false;
            ImmReleaseContext(handle, himc);
        }
    }

    private static Rect CaretRect(TextBoxBase editor)
    {
        switch (editor)
        {
            case RichTextBox rich:
            {
                var caret = rich.CaretPosition;
                return caret?.GetCharacterRect(LogicalDirection.Forward) ?? Rect.Empty;
            }

            case TextBox box:
            {
                var index = Math.Min(box.CaretIndex, box.Text?.Length ?? 0);
                try
                {
                    return box.GetRectFromCharacterIndex(index, true);
                }
                catch
                {
                    return Rect.Empty;
                }
            }

            default:
                return Rect.Empty;
        }
    }
}
