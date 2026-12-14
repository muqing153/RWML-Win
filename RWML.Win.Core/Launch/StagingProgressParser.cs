// ============================================================
// 文件：RWML.Win.Core/Launch/StagingProgressParser.cs
// 职责：解析游戏控制台中的暂存进度行与失败行，
//       把多种输出格式统一为进度对象与错误描述。
// ============================================================
using System.Globalization;
using System.Text.RegularExpressions;

namespace Rwml.Win.Core.Launch;

/// <summary>RWML 在暂存扩展期间发出的一次粗粒度进度更新。</summary>
public readonly record struct StagingProgress(int Percent, string Message, string Stage = "");

/// <summary>
/// 解析游戏的控制台输出。RWML 会从 <c>LauncherWindow.launch</c> 打印
/// <c>[rwml] 34% Loading ...</c>，内置接口则打印 <c>[builtin] [ 34%] ...</c>。
/// 该类型无状态，所有方法均为纯函数。
/// </summary>
public static partial class StagingProgressParser
{
    /// <summary>匹配 RWML 启动器输出的 <c>[rwml] 34% 说明</c> 形式进度行。</summary>
    [GeneratedRegex(@"^\[rwml\]\s+(\d{1,3})%\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex RwmlProgress();

    /// <summary>匹配内置接口输出的 <c>[builtin] [ 34%] 说明</c> 形式进度行。</summary>
    [GeneratedRegex(@"^\[builtin\]\s+\[\s*(\d{1,3})%\]\s+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BuiltinProgress();

    /// <summary>匹配 <c>Skipped &lt;id&gt;: 说明</c> 形式的跳过行。</summary>
    [GeneratedRegex(@"^Skipped\s+(\S+):\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Skipped();

    /// <summary>匹配扩展准备失败行。</summary>
    [GeneratedRegex(@"Extension preparation failed:\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex PreparationFailed();

    /// <summary>匹配 <c>[rwml] ! 说明</c> 形式的显式失败行。</summary>
    [GeneratedRegex(@"^\[rwml\]\s+!\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ReportedFailure();

    /// <summary>尝试把一行输出解析为暂存进度。</summary>
    /// <param name="line">待解析的控制台行。</param>
    /// <param name="progress">解析成功时返回进度；失败时为默认值。</param>
    /// <returns>该行是进度行时为 <c>true</c>。</returns>
    public static bool TryParse(string line, out StagingProgress progress)
    {
        var match = RwmlProgress().Match(line);
        if (!match.Success)
        {
            // 两种进度格式互斥，先试 RWML 启动器再试内置接口。
            match = BuiltinProgress().Match(line);
        }

        if (!match.Success
            || !int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var percent))
        {
            progress = default;
            return false;
        }

        // 百分比统一夹到 0-100，避免异常输出把进度推进到范围之外。
        progress = new StagingProgress(Math.Clamp(percent, 0, 100), match.Groups[2].Value);
        return true;
    }

    /// <summary>识别 RWML 写入标准输出或标准错误的失败行。</summary>
    /// <param name="line">待解析的控制台行。</param>
    /// <param name="detail">识别成功时返回用于展示的错误细节。</param>
    /// <returns>该行表示失败时为 <c>true</c>。</returns>
    public static bool TryFailure(string line, out string detail)
    {
        const string prefix = "[rwml] error:";
        if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            detail = line[prefix.Length..].Trim();
            return detail.Length > 0;
        }

        // 跳过的资源包在监视器层还会再判定一次是否可忽略，这里只负责提取细节。
        var skipped = Skipped().Match(line);
        if (skipped.Success)
        {
            detail = skipped.Groups[1].Value + ": " + skipped.Groups[2].Value;
            return true;
        }

        var preparation = PreparationFailed().Match(line);
        if (preparation.Success)
        {
            detail = "extension preparation failed: " + preparation.Groups[1].Value.Trim();
            return true;
        }

        var reported = ReportedFailure().Match(line);
        if (reported.Success)
        {
            detail = reported.Groups[1].Value.Trim();
            return detail.Length > 0;
        }

        detail = string.Empty;
        return false;
    }
}