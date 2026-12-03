using System;

namespace StickyTools.App.Services;

/// <summary>
/// 極輕量的計數器：只為了回答「開久了之後，到底是哪個環節在一直跑」。
/// 每個欄位都是每分鐘歸零一次，由 HealthMonitor 寫進健康記錄。
/// 不影響任何行為，成本是每個熱點多一次 int++。
/// </summary>
public static class Diagnostics
{
    /// <summary>畫布卡片重建預覽（解析 XamlPackage）。</summary>
    public static int PreviewBuild;

    /// <summary>卡片重新定位浮動物件預覽（表格）。</summary>
    public static int PreviewLayout;

    /// <summary>卡片尺寸變更次數。</summary>
    public static int CardSize;

    /// <summary>控制台重算畫布大小。</summary>
    public static int CanvasExtent;

    /// <summary>控制台重建畫布上的卡片。</summary>
    public static int CanvasSync;

    /// <summary>漸層紙文字對比計算次數。</summary>
    public static int GradientContrast;

    public static void Reset()
    {
        PreviewBuild = 0;
        PreviewLayout = 0;
        CardSize = 0;
        CanvasExtent = 0;
        CanvasSync = 0;
        GradientContrast = 0;
    }

    /// <summary>回傳一行「有名稱的計數」，只列出非零的項目。</summary>
    public static string Snapshot()
    {
        var text = string.Empty;

        if (PreviewBuild > 0) text += $" 預覽重建={PreviewBuild}";
        if (PreviewLayout > 0) text += $" 預覽排版={PreviewLayout}";
        if (CardSize > 0) text += $" 卡片尺寸={CardSize}";
        if (CanvasExtent > 0) text += $" 畫布尺寸={CanvasExtent}";
        if (CanvasSync > 0) text += $" 卡片重建={CanvasSync}";
        if (GradientContrast > 0) text += $" 漸層對比={GradientContrast}";

        return text.Trim();
    }
}
