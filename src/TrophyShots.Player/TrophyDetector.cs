using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace TrophyShots.Player;

/// <summary>
/// 跳奖杯检测：靠平台固定文案（`赢得奖杯` / `トロフィー` / `Trophy`）认横幅，与游戏内容无关。
/// 两遍法——关键帧粗扫全片，命中点附近再按 10fps 精定位，最后按文案变化切段。
/// </summary>
public sealed class TrophyDetector
{
    private const string CropFilter = "crop=iw*0.52:ih*0.20:iw*0.48:0,scale=iw*0.5:-2";
    private const string VisualFilter = "crop=iw:ih*0.25:0:0,scale=960:136:flags=bilinear";
    private const double VisualThreshold = 0.75;
    private const double FineWindowSeconds = 5;
    private const double FineFps = 5;
    private const double CoarseClusterGapSeconds = 8;
    private const double SegmentGapSeconds = 1.0;

    private static readonly Lazy<OcrEngine[]> Engines = new(CreateEngines);
    private static readonly Lazy<InferenceSession?> VisualSession = new(CreateVisualSession);

    private readonly string _ffmpegPath;
    private readonly string _ffprobePath;

    public TrophyDetector(string ffmpegPath, string ffprobePath)
    {
        _ffmpegPath = ffmpegPath;
        _ffprobePath = ffprobePath;
    }

    public static bool IsSupported => Engines.Value.Length > 0 || VisualSession.Value is not null;

    /// <summary>检测一条录像，返回按时间正序的奖杯片段（可能为空）。</summary>
    public async Task<IReadOnlyList<TrophySegment>> DetectAsync(
        string videoPath,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        OcrEngine[] engines = Engines.Value;
        if (engines.Length == 0 && VisualSession.Value is null)
        {
            return Array.Empty<TrophySegment>();
        }

        string tempDirectory = Directory.CreateTempSubdirectory("trophyshots-trophy-").FullName;
        try
        {
            if (engines.Length > 0)
            {
                IReadOnlyList<TrophySegment> ocr = await DetectByOcrAsync(
                    videoPath, tempDirectory, engines, progress, cancellationToken).ConfigureAwait(false);
                if (ocr.Count > 0)
                {
                    return ocr;
                }
            }

            return await DetectByVisualAsync(videoPath, tempDirectory, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(tempDirectory);
        }
    }

    private async Task<IReadOnlyList<TrophySegment>> DetectByOcrAsync(
        string videoPath,
        string tempDirectory,
        OcrEngine[] engines,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        // 用户习惯：跳完奖杯立刻保存，奖杯基本都在最后 30 秒里。
        // 先只扫这一段，命中就不再解全片——单条从 8~10 秒降到 2~4 秒。
        progress?.Invoke("扫描片尾 30 秒");
        IReadOnlyList<TrophySegment> tail = await ScanTailAsync(videoPath, tempDirectory, engines, cancellationToken, 30)
            .ConfigureAwait(false);
        if (tail.Count > 0)
        {
            return KeepLastTrophy(tail);
        }

        progress?.Invoke("片尾没有，扫描全片关键帧");
        string coarseDirectory = Path.Combine(tempDirectory, "coarse");
        Directory.CreateDirectory(coarseDirectory);
        List<double> coarseTimes = await ExtractFramesAsync(
            videoPath, coarseDirectory, from: null, duration: null, fps: null,
            cancellationToken, hardwareDecode: true).ConfigureAwait(false);

        string[] coarseFrames = Directory.GetFiles(coarseDirectory, "*.png");
        Array.Sort(coarseFrames, StringComparer.Ordinal);

        var coarseHits = new List<(double Time, string Text)>();
        for (int i = 0; i < coarseFrames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (bool hit, string text) = await RecognizeAsync(coarseFrames[i], engines, cancellationToken).ConfigureAwait(false);
            if (hit)
            {
                coarseHits.Add((i < coarseTimes.Count ? coarseTimes[i] : -1, text));
            }
        }

        foreach (var hit in coarseHits)
        {
            progress?.Invoke($"粗扫命中 {hit.Time:0.00}s");
        }

        if (coarseHits.Count == 0)
        {
            progress?.Invoke("关键帧没命中，逐帧补扫片尾");
            IReadOnlyList<TrophySegment> rescue = await ScanTailAsync(
                videoPath, tempDirectory, engines, cancellationToken, 60, dense: true).ConfigureAwait(false);
            return KeepLastTrophy(rescue);
        }

        progress?.Invoke($"正在定位 {coarseHits.Count} 处候选");
        var segments = new List<TrophySegment>();
        foreach (List<double> cluster in Cluster(coarseHits.Select(h => h.Time)))
        {
            double from = Math.Max(0, cluster[0] - FineWindowSeconds);
            double to = cluster[^1] + FineWindowSeconds;
            string fineDirectory = Path.Combine(tempDirectory, "fine-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(fineDirectory);
            List<double> fineTimes = await ExtractFramesAsync(
                videoPath, fineDirectory, from, to - from, FineFps, cancellationToken).ConfigureAwait(false);

            string[] fineFrames = Directory.GetFiles(fineDirectory, "*.png");
            Array.Sort(fineFrames, StringComparer.Ordinal);

            var hits = new List<(double Time, string Text)>();
            for (int i = 0; i < fineFrames.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (bool hit, string text) = await RecognizeAsync(fineFrames[i], engines, cancellationToken).ConfigureAwait(false);
                if (hit)
                {
                    double at = i < fineTimes.Count ? fineTimes[i] : from + i / FineFps;
                    hits.Add((at, text));
                }
            }

            progress?.Invoke($"精定位 {from:0.00}s 起 {fineFrames.Length} 帧，命中 {hits.Count} 帧");
            segments.AddRange(SplitByText(hits));
        }

        return KeepLastTrophy(segments);
    }

    /// <summary>只用视觉小模型检一次（不跑 OCR）。</summary>
    public async Task<IReadOnlyList<TrophySegment>> DetectVisualAsync(
        string videoPath,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        if (VisualSession.Value is null)
        {
            return Array.Empty<TrophySegment>();
        }

        string tempDirectory = Directory.CreateTempSubdirectory("trophyshots-visual-").FullName;
        try
        {
            return await DetectByVisualAsync(videoPath, tempDirectory, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(tempDirectory);
        }
    }

    /// <summary>
    /// 视觉兜底：OCR 没命中时，对顶部横条跑小模型。
    /// 关键帧先粗扫，没命中再逐帧扫片尾 60 秒，然后到候选附近 5fps 精定位。
    /// </summary>
    private async Task<IReadOnlyList<TrophySegment>> DetectByVisualAsync(
        string videoPath,
        string tempDirectory,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        InferenceSession? session = VisualSession.Value;
        if (session is null)
        {
            return Array.Empty<TrophySegment>();
        }

        progress?.Invoke("文案没命中，视觉补扫关键帧");
        List<double> coarse = await ScanVisualFramesAsync(
            videoPath, Path.Combine(tempDirectory, "visual-coarse"), session,
            null, null, null, null, true, cancellationToken).ConfigureAwait(false);
        if (coarse.Count == 0)
        {
            progress?.Invoke("视觉关键帧没命中，逐帧补扫片尾");
            coarse = await ScanVisualFramesAsync(
                videoPath, Path.Combine(tempDirectory, "visual-tail"), session,
                null, null, 2, 60, false, cancellationToken).ConfigureAwait(false);
        }

        if (coarse.Count == 0)
        {
            return Array.Empty<TrophySegment>();
        }

        List<double> last = Cluster(coarse).Last();
        double from = Math.Max(0, last[0] - FineWindowSeconds);
        double to = last[^1] + FineWindowSeconds;
        progress?.Invoke($"视觉候选 {last[0]:0.00}s，精定位 {from:0.00}s 起");
        List<double> fine = await ScanVisualFramesAsync(
            videoPath, Path.Combine(tempDirectory, "visual-fine"), session,
            from, to - from, FineFps, null, false, cancellationToken).ConfigureAwait(false);

        List<double> hits = fine.Count > 0 ? fine : coarse;
        progress?.Invoke($"视觉精定位命中 {hits.Count} 帧");
        return KeepLastTrophy(BuildVisualSegments(hits));
    }

    private async Task<List<double>> ScanVisualFramesAsync(
        string videoPath,
        string directory,
        InferenceSession session,
        double? from,
        double? duration,
        double? fps,
        double? tailSeconds,
        bool hardwareDecode,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        List<double> times = await ExtractFramesAsync(
            videoPath, directory, from, duration, fps, cancellationToken,
            tailSeconds: tailSeconds, hardwareDecode: hardwareDecode, filter: VisualFilter).ConfigureAwait(false);

        string[] frames = Directory.GetFiles(directory, "*.png");
        Array.Sort(frames, StringComparer.Ordinal);
        var hits = new List<double>();
        for (int i = 0; i < frames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            float score = await ScoreVisualAsync(frames[i], session, cancellationToken).ConfigureAwait(false);
            if (score >= VisualThreshold)
            {
                hits.Add(i < times.Count ? times[i] : -1);
            }
        }

        return hits;
    }

    /// <summary>把连续命中的帧时间拼成片段（按 SegmentGapSeconds 分群）。</summary>
    internal static List<TrophySegment> BuildVisualSegments(IEnumerable<double> hitTimes)
    {
        var segments = new List<TrophySegment>();
        List<double> times = hitTimes.Where(t => t >= 0).Order().ToList();
        if (times.Count == 0)
        {
            return segments;
        }

        double start = times[0];
        double end = times[0];
        for (int i = 1; i < times.Count; i++)
        {
            if (times[i] - end <= SegmentGapSeconds)
            {
                end = times[i];
            }
            else
            {
                segments.Add(new TrophySegment(start, end, "视觉"));
                start = end = times[i];
            }
        }

        segments.Add(new TrophySegment(start, end, "视觉"));
        return segments;
    }

    /// <summary>
    /// 去重：同一枚奖杯被切成多段（标题几乎一样、或时间有重叠）就并成一段。
    /// 用户反馈过"跳来跳去还是同一枚"，所以宁可并，不留重复。
    /// </summary>
    /// <summary>
    /// 收口：同一枚奖杯被切开的段先合并，然后只保留最后一枚。
    /// 连跳时前面的段各自独立，不能按“离最后一段 ≤1.5 秒”并进来，否则起点会被拖到第一枚之前。
    /// </summary>
    internal static List<TrophySegment> KeepLastTrophy(IEnumerable<TrophySegment> segments)
    {
        List<TrophySegment> merged = MergeDuplicates(segments);
        return merged.Count == 0 ? merged : new List<TrophySegment> { merged[^1] };
    }

    internal static List<TrophySegment> MergeDuplicates(IEnumerable<TrophySegment> segments)
    {
        var ordered = segments.OrderBy(s => s.StartSeconds).ToList();
        var merged = new List<TrophySegment>();

        foreach (TrophySegment segment in ordered)
        {
            if (merged.Count > 0)
            {
                TrophySegment previous = merged[^1];
                double gap = segment.StartSeconds - previous.EndSeconds;
                bool overlapping = gap < 0;
                bool sameContent = SameTrophy(previous.Text, segment.Text);

                if (overlapping || (sameContent && gap <= SegmentGapSeconds))
                {
                    merged[^1] = previous with
                    {
                        EndSeconds = Math.Max(previous.EndSeconds, segment.EndSeconds),
                        Text = previous.Text.Length >= segment.Text.Length ? previous.Text : segment.Text,
                    };
                    continue;
                }
            }

            merged.Add(segment);
        }

        return merged;
    }

    /// <summary>片尾补扫：按 2fps 解最后 60 秒，命中则同样进精定位。</summary>
    private async Task<IReadOnlyList<TrophySegment>> ScanTailAsync(
        string videoPath,
        string tempDirectory,
        OcrEngine[] engines,
        CancellationToken cancellationToken,
        double tailSeconds,
        bool dense = false)
    {
        double TailSeconds = tailSeconds;
        const double TailFps = 2;   // 关键帧间隔约 4 秒，只作粗扫定位用

        string directory = Path.Combine(tempDirectory, "tail");
        Directory.CreateDirectory(directory);
        // 关键帧间隔约 4 秒，结尾最后几秒的奖杯可能整个落在最后一个 GOP 里（一个关键帧都没有），
        // 所以关键帧之外再补一段"最后 10 秒逐帧抽样"，堵住这个漏洞。
        List<double> tailTimes;
        if (dense)
        {
            tailTimes = await ExtractFramesAsync(
                videoPath, directory, null, null, TailFps, cancellationToken,
                tailSeconds: TailSeconds).ConfigureAwait(false);
        }
        else
        {
            tailTimes = await ExtractFramesAsync(
                videoPath, directory, null, null, null, cancellationToken,
                tailSeconds: TailSeconds).ConfigureAwait(false);

            string denseDirectory = Path.Combine(directory, "dense");
            Directory.CreateDirectory(denseDirectory);
            List<double> denseTimes = await ExtractFramesAsync(
                videoPath, denseDirectory, null, null, TailFps, cancellationToken,
                tailSeconds: 10).ConfigureAwait(false);

            string[] denseFrames = Directory.GetFiles(denseDirectory, "*.png");
            Array.Sort(denseFrames, StringComparer.Ordinal);
            var denseHits = new List<(double Time, string Text)>();
            for (int i = 0; i < denseFrames.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (bool hit, string text) = await RecognizeAsync(denseFrames[i], engines, cancellationToken).ConfigureAwait(false);
                if (hit)
                {
                    denseHits.Add((i < denseTimes.Count ? denseTimes[i] : 0, text));
                }
            }

            string[] tailFrames = Directory.GetFiles(directory, "*.png");
            Array.Sort(tailFrames, StringComparer.Ordinal);
            var tailHits = new List<(double Time, string Text)>();
            for (int i = 0; i < tailFrames.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (bool hit, string text) = await RecognizeAsync(tailFrames[i], engines, cancellationToken).ConfigureAwait(false);
                if (hit)
                {
                    tailHits.Add((i < tailTimes.Count ? tailTimes[i] : 0, text));
                }
            }

            var allHits = tailHits.Concat(denseHits).OrderBy(h => h.Time).ToList();
            return SplitByText(allHits);
        }

        string[] frames = Directory.GetFiles(directory, "*.png");
        Array.Sort(frames, StringComparer.Ordinal);

        var hits = new List<(double Time, string Text)>();
        for (int i = 0; i < frames.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (bool hit, string text) = await RecognizeAsync(frames[i], engines, cancellationToken).ConfigureAwait(false);
            if (hit)
            {
                double at = i < tailTimes.Count ? tailTimes[i] : 0;
                hits.Add((at, text));
            }
        }

        if (hits.Count == 0)
        {
            return Array.Empty<TrophySegment>();
        }

        return SplitByText(hits);
    }

    /// <summary>
    /// 连续命中里切段。两步走：
    /// 1) 按文案分组，相邻同文案的帧归一组；
    /// 2) 持续时间太短的组并到邻居——横幅滑入的那几百毫秒 OCR 只能读到半截文字，
    ///    这些碎片不是新奖杯，真正的另一枚奖杯会稳定显示好几秒。
    /// </summary>
    internal static List<TrophySegment> SplitByText(List<(double Time, string Text)> hits)
    {
        var segments = new List<TrophySegment>();
        if (hits.Count == 0)
        {
            return segments;
        }

        var groups = new List<(double Start, double End, string Title, int Frames)>();
        foreach ((double time, string text) in hits)
        {
            string title = Title(text);
            if (groups.Count > 0
                && time - groups[^1].End <= SegmentGapSeconds
                && SameTrophy(groups[^1].Title, title))
            {
                groups[^1] = groups[^1] with { End = time, Frames = groups[^1].Frames + 1 };
            }
            else
            {
                groups.Add((time, time, title, 1));
            }
        }

        const double MinSeconds = 1.5;
        const double ShortFragmentGapSeconds = 0.6;
        bool mergedAny = true;
        while (mergedAny && groups.Count > 1)
        {
            mergedAny = false;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].End - groups[i].Start >= MinSeconds)
                {
                    continue;
                }

                int target = i + 1 < groups.Count ? i + 1 : i - 1;
                double gap = target > i
                    ? groups[target].Start - groups[i].End
                    : groups[i].Start - groups[target].End;
                if (gap > ShortFragmentGapSeconds)
                {
                    // 滑入/滑出的半截文字紧贴同一枚横幅；离得远的短命中是另一枚奖杯的稀疏采样。
                    continue;
                }

                (double Start, double End, string Title, int Frames) keep = groups[target];
                (double Start, double End, string Title, int Frames) drop = groups[i];
                groups[target] = (
                    Math.Min(keep.Start, drop.Start),
                    Math.Max(keep.End, drop.End),
                    keep.Frames >= drop.Frames ? keep.Title : drop.Title,
                    keep.Frames + drop.Frames);
                groups.RemoveAt(i);
                mergedAny = true;
                break;
            }
        }

        var merged = groups.Select(g => new TrophySegment(g.Start, g.End, g.Title)).ToList();

        // 同一个横幅被切开的最后一道闸：标题一字不差、间隔不到 0.6 秒 → 并回一段。
        for (int i = merged.Count - 1; i > 0; i--)
        {
            if (merged[i].Text == merged[i - 1].Text
                && merged[i].StartSeconds - merged[i - 1].EndSeconds <= 0.6)
            {
                merged[i - 1] = merged[i - 1] with { EndSeconds = merged[i].EndSeconds };
                merged.RemoveAt(i);
            }
        }

        return merged;
    }

    /// <summary>取奖杯名：`得奖杯` 之前的部分。保留拉丁字符（纯英文奖杯名），标点与空格已由 Normalize 去掉。</summary>
    private static string Title(string text)
    {
        string flat = Normalize(text);
        int cut = FindTrophyMarker(flat);
        if (cut < 0)
        {
            cut = flat.IndexOf("トロフィー", StringComparison.Ordinal);
        }

        if (cut > 0)
        {
            flat = flat[..cut];
        }

        return flat.TrimEnd('赢', '贏', '羸', '嬴', '得', '奖', '杯', '獎', '盃', '獲');
    }

    private static bool SameTrophy(string previous, string current)
    {
        // 两帧都没认出头名时无法区分，按同一枚处理；只有一边为空说明另一帧多读了字，不能算同一枚。
        if (previous.Length == 0 || current.Length == 0)
        {
            return previous.Length == 0 && current.Length == 0;
        }

        if (previous.Equals(current, StringComparison.Ordinal))
        {
            return true;
        }

        return EditSimilarity(previous, current) >= 0.72;
    }

    /// <summary>归一化编辑相似度；共享前缀的英文头名（NextRelation）会把字符集 Jaccard 抬得过高。</summary>
    internal static double EditSimilarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        int[] previous = new int[b.Length + 1];
        int[] current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return 1.0 - (double)previous[b.Length] / Math.Max(a.Length, b.Length);
    }

    private static string Normalize(string text) =>
        new(text.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)).ToArray());

    /// <summary>按时间间隔把命中点分簇，间隔过大说明是两处不同的奖杯。</summary>
    private static IEnumerable<List<double>> Cluster(IEnumerable<double> times)
    {
        List<double>? current = null;
        foreach (double time in times.Order())
        {
            if (current is not null && time - current[^1] <= CoarseClusterGapSeconds)
            {
                current.Add(time);
                continue;
            }

            if (current is not null)
            {
                yield return current;
            }

            current = new List<double> { time };
        }

        if (current is not null)
        {
            yield return current;
        }
    }

    /// <summary>抽帧到目录：skipNonKey 时只解关键帧（全片几秒钟），否则按 fps 在区间内抽。</summary>
    private async Task<List<double>> ExtractFramesAsync(
        string videoPath,
        string directory,
        double? from,
        double? duration,
        double? fps,
        CancellationToken cancellationToken,
        double? tailSeconds = null,
        bool hardwareDecode = false,
        string? filter = null)
    {
        var startInfo = new ProcessStartInfo(_ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (hardwareDecode)
        {
            // 只解关键帧时帧数少，硬件解码净赚（93 帧全片 7.8s → 3.5s）；
            // 逐帧抽样的场景反而更慢（每帧都要回读到内存做裁剪），所以按用途开关。
            startInfo.ArgumentList.Add("-hwaccel");
            startInfo.ArgumentList.Add("auto");
        }

        if (fps is null)
        {
            startInfo.ArgumentList.Add("-skip_frame");
            startInfo.ArgumentList.Add("nokey");
        }

        if (tailSeconds is not null || from is not null)
        {
            startInfo.ArgumentList.Add("-copyts");
        }

        if (tailSeconds is not null)
        {
            startInfo.ArgumentList.Add("-sseof");
            startInfo.ArgumentList.Add($"-{tailSeconds.Value.ToString("0.###", CultureInfo.InvariantCulture)}");
        }

        if (from is not null)
        {
            startInfo.ArgumentList.Add("-ss");
            startInfo.ArgumentList.Add(from.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }

        if (duration is not null)
        {
            startInfo.ArgumentList.Add("-t");
            startInfo.ArgumentList.Add(duration.Value.ToString("0.###", CultureInfo.InvariantCulture));
        }

        string baseFilter = filter ?? CropFilter;
        string filters = fps is null
            ? $"{baseFilter},showinfo"
            : $"{baseFilter},fps={fps.Value.ToString(CultureInfo.InvariantCulture)},showinfo";
        foreach (string argument in new[]
        {
            "-v", "info", "-i", videoPath,
            "-vf", filters,
            "-vsync", "0",
            Path.Combine(directory, "f%05d.png"),
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)!;
        string stderr = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

        // showinfo 每输出一帧打一行，行里的 pts_time 就是这一帧的真实时间，
        // 不再靠"关键帧序号 ↔ 另一份时间表"对齐（两者条数可能不一致，会错位）。
        var times = new List<double>();
        foreach (string line in stderr.Split('\n'))
        {
            int index = line.IndexOf("pts_time:", StringComparison.Ordinal);
            if (index < 0)
            {
                continue;
            }

            string tail = line[(index + "pts_time:".Length)..].TrimStart();
            int end = 0;
            while (end < tail.Length && (char.IsAsciiDigit(tail[end]) || tail[end] == '.'))
            {
                end++;
            }

            if (end > 0 && double.TryParse(tail[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out double time))
            {
                times.Add(time);
            }
        }

        return times;
    }

    private static async Task<(bool Hit, string Text)> RecognizeAsync(
        string imagePath,
        OcrEngine[] engines,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using FileStream stream = File.OpenRead(imagePath);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream()).AsTask(cancellationToken)
            .ConfigureAwait(false);
        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync().AsTask(cancellationToken).ConfigureAwait(false);

        string fallback = "";
        foreach (OcrEngine engine in engines)
        {
            OcrResult result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
            string text = string.Join(" ", result.Lines.Select(line => line.Text));
            if (fallback.Length == 0 && text.Length > 0)
            {
                fallback = text;
            }

            if (IsTrophyText(text))
            {
                return (true, text);
            }
        }

        return (false, fallback);
    }

    /// <summary>
    /// PS 横幅的固定文案。OCR 会把「奖」认成 奬/奨/浆、「杯」认成 盂/否/歪，
    /// 还会漏掉中间一个字，所以不按完整子串匹配，而是找「得 + 奖类 + 杯类」这个骨架。
    /// </summary>
    internal static bool IsTrophyText(string text)
    {
        string flat = Normalize(text);
        return flat.Contains("トロフィー", StringComparison.Ordinal)
               || text.Contains("Trophy", StringComparison.OrdinalIgnoreCase)
               || FindTrophyMarker(flat) >= 0;
    }

    private const string PrizeChars = "奖獎奬奨浆漿";
    private const string CupChars = "杯盃盂否歪";
    private const string WinChars = "獲赢贏獵猎";

    /// <summary>返回「得」在归一化文本里的下标；找不到返回 -1。</summary>
    private static int FindTrophyMarker(string flat)
    {
        for (int i = 0; i + 1 < flat.Length; i++)
        {
            if (flat[i] != '得')
            {
                continue;
            }

            bool hasPrize = i + 1 < flat.Length && PrizeChars.Contains(flat[i + 1]);
            int cup = hasPrize ? i + 2 : i + 1;
            if (cup >= flat.Length || !CupChars.Contains(flat[cup]))
            {
                continue;
            }

            // 缺掉「奖」字的裸「得杯」只认前面挂着 獲/贏 的（OCR 常见的漏字），
            // 避免把孤立的两字组合当成奖品文案。
            if (hasPrize || (i > 0 && WinChars.Contains(flat[i - 1])))
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task<float> ScoreVisualAsync(
        string imagePath,
        InferenceSession session,
        CancellationToken cancellationToken)
    {
        using FileStream stream = File.OpenRead(imagePath);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream())
            .AsTask(cancellationToken).ConfigureAwait(false);
        using SoftwareBitmap bitmap = await decoder
            .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
            .AsTask(cancellationToken).ConfigureAwait(false);

        int width = bitmap.PixelWidth;
        int height = bitmap.PixelHeight;
        byte[] pixels = new byte[width * height * 4];
        bitmap.CopyToBuffer(pixels.AsBuffer());

        var tensor = new DenseTensor<float>(new[] { 1, 3, height, width });
        float[] mean = [0.485f, 0.456f, 0.406f];
        float[] std = [0.229f, 0.224f, 0.225f];
        for (int i = 0; i < width * height; i++)
        {
            int offset = i * 4;
            int y = i / width;
            int x = i % width;
            tensor[0, 0, y, x] = (pixels[offset + 2] / 255f - mean[0]) / std[0];
            tensor[0, 1, y, x] = (pixels[offset + 1] / 255f - mean[1]) / std[1];
            tensor[0, 2, y, x] = (pixels[offset] / 255f - mean[2]) / std[2];
        }

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = session.Run(
            [NamedOnnxValue.CreateFromTensor("input", tensor)]);
        float logit = results[0].AsEnumerable<float>().First();
        return 1f / (1f + MathF.Exp(-logit));
    }

    private static InferenceSession? CreateVisualSession()
    {
        try
        {
            using Stream? stream = typeof(TrophyDetector).Assembly
                .GetManifestResourceStream("TrophyShots.Player.trophy_visual.onnx");
            if (stream is null)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return new InferenceSession(buffer.ToArray());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static OcrEngine[] CreateEngines()
    {
        var engines = new List<OcrEngine>();
        foreach (string tag in new[] { "zh-Hans-CN", "ja", "en-US" })
        {
            OcrEngine? engine = OcrEngine.TryCreateFromLanguage(new Language(tag));
            if (engine is not null)
            {
                engines.Add(engine);
            }
        }

        return engines.ToArray();
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
