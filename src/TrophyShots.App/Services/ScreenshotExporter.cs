using System.Diagnostics;
using System.IO;

namespace TrophyShots.App.Services;

public sealed record ExportOutcome(int Converted, int Failed, string OutputDirectory);

/// <summary>把截图按目标分辨率另存一份到 <c>screenshots\&lt;宽&gt;x&lt;高&gt;\</c>，不碰原图。</summary>
public sealed class ScreenshotExporter
{
    private readonly string _ffmpegPath;
    private readonly AppLogger _log;

    public ScreenshotExporter(string ffmpegPath, AppLogger log)
    {
        _ffmpegPath = ffmpegPath;
        _log = log;
    }

    public async Task<ExportOutcome> ExportAsync(
        string screenshotDirectory,
        int width,
        int height,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "分辨率宽高需要在 1 到 16384 之间。");
        }

        string outputDirectory = Path.Combine(screenshotDirectory, $"{width}x{height}");
        if (!Directory.Exists(screenshotDirectory))
        {
            return new ExportOutcome(0, 0, outputDirectory);
        }

        string[] files = Directory.GetFiles(screenshotDirectory, "*.png", SearchOption.TopDirectoryOnly);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        if (files.Length == 0)
        {
            return new ExportOutcome(0, 0, outputDirectory);
        }

        Directory.CreateDirectory(outputDirectory);
        int converted = 0;
        int failed = 0;
        for (int i = 0; i < files.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(files[i]);
            progress?.Report($"正在导出 {i + 1} / {files.Length}：{name}");
            if (await ConvertAsync(files[i], Path.Combine(outputDirectory, name), width, height, cancellationToken))
            {
                converted++;
            }
            else
            {
                failed++;
            }
        }

        _log.Info($"分辨率导出 {width}x{height}：成功 {converted} 张，失败 {failed} 张 → {outputDirectory}");
        progress?.Report(failed == 0
            ? $"已导出 {converted} 张 → screenshots\\{width}x{height}"
            : $"已导出 {converted} 张，失败 {failed} 张 → screenshots\\{width}x{height}");
        return new ExportOutcome(converted, failed, outputDirectory);
    }

    private async Task<bool> ConvertAsync(
        string input,
        string output,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("-hide_banner");
        start.ArgumentList.Add("-loglevel");
        start.ArgumentList.Add("error");
        start.ArgumentList.Add("-y");
        start.ArgumentList.Add("-i");
        start.ArgumentList.Add(input);
        start.ArgumentList.Add("-vf");
        start.ArgumentList.Add($"scale={width}:{height}:flags=lanczos");
        start.ArgumentList.Add("-frames:v");
        start.ArgumentList.Add("1");
        start.ArgumentList.Add(output);

        try
        {
            using var process = new Process { StartInfo = start };
            if (!process.Start())
            {
                _log.Info($"ffmpeg 未启动：{Path.GetFileName(input)}");
                return false;
            }

            using CancellationTokenRegistration registration = cancellationToken.Register(() =>
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }
            });

            string error = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode == 0)
            {
                return true;
            }

            _log.Info($"ffmpeg 缩放失败 {Path.GetFileName(input)} code={process.ExitCode} {error.Trim()}");
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Info($"ffmpeg 缩放异常 {Path.GetFileName(input)} {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }
}
