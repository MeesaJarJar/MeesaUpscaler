using System.Diagnostics;

namespace FolderUpscaler.Core.Engine;

/// <summary>
/// Builds thread-safe, throttled <see cref="BatchProgress"/> snapshots for concurrent workers.
/// </summary>
internal sealed class BatchProgressReporter
{
    private const int ReportIntervalMs = 250;

    private readonly object _sync = new();
    private readonly IProgress<BatchProgress>? _progress;
    private readonly int _totalFiles;
    private readonly int _skippedFiles;
    private readonly Stopwatch _runWatch;
    private readonly Dictionary<string, ActiveFile> _active =
        new(StringComparer.Ordinal);

    private int _completedFiles;
    private int _failedFiles;
    private long _lastReportMs = -ReportIntervalMs;
    private double _lastOverall;
    private string _lastFile = string.Empty;

    public BatchProgressReporter(
        IProgress<BatchProgress>? progress,
        int totalFiles,
        int skippedFiles,
        Stopwatch runWatch)
    {
        _progress = progress;
        _totalFiles = totalFiles;
        _skippedFiles = skippedFiles;
        _runWatch = runWatch;
    }

    public int CompletedFiles
    {
        get
        {
            lock (_sync)
            {
                return _completedFiles;
            }
        }
    }

    public int FailedFiles
    {
        get
        {
            lock (_sync)
            {
                return _failedFiles;
            }
        }
    }

    public void ReportInitial()
    {
        lock (_sync)
        {
            ReportLocked(force: true, final: false);
        }
    }

    public void FileStarted(string relativePath)
    {
        lock (_sync)
        {
            _active[relativePath] = new ActiveFile();
            _lastFile = relativePath;
            ReportLocked(force: true, final: false);
        }
    }

    public void FileProgress(string relativePath, int done, int totalStages)
    {
        if (totalStages <= 0)
        {
            return;
        }

        lock (_sync)
        {
            if (!_active.TryGetValue(relativePath, out ActiveFile? file))
            {
                return;
            }

            file.Done = done;
            file.Total = totalStages;
            _lastFile = relativePath;

            // File boundaries and the last stage are useful UI events; everything else is
            // throttled to roughly four updates per second.
            ReportLocked(force: done >= totalStages, final: false);
        }
    }

    public void FileFinished(string relativePath, bool success)
    {
        lock (_sync)
        {
            _active.Remove(relativePath);
            if (success)
            {
                _completedFiles++;
            }
            else
            {
                _failedFiles++;
            }

            _lastFile = relativePath;
            ReportLocked(force: true, final: false);
        }
    }

    public void FileAbandoned(string relativePath)
    {
        lock (_sync)
        {
            if (_active.Remove(relativePath))
            {
                ReportLocked(force: false, final: false);
            }
        }
    }

    public void ReportFinal()
    {
        lock (_sync)
        {
            ReportLocked(force: true, final: true);
        }
    }

    private void ReportLocked(bool force, bool final)
    {
        if (_progress is null)
        {
            return;
        }

        long now = _runWatch.ElapsedMilliseconds;
        if (!force && !final && now - _lastReportMs < ReportIntervalMs)
        {
            return;
        }

        _lastReportMs = now;

        double activeFraction = 0;
        foreach (ActiveFile file in _active.Values)
        {
            activeFraction += file.Fraction;
        }

        bool allAccounted =
            _skippedFiles + _completedFiles + _failedFiles >= _totalFiles;

        double overall = _totalFiles <= 0
            ? 1d
            : (_skippedFiles + _completedFiles + _failedFiles + activeFraction) / _totalFiles;

        overall = Math.Clamp(overall, 0d, 1d);
        if (final && allAccounted)
        {
            overall = 1d;
        }
        else
        {
            overall = Math.Min(overall, 0.99d);
        }

        // Concurrent finalization can only remove in-progress fractions while adding completed
        // files, but keep an explicit floor so a progress bar never moves backwards.
        overall = Math.Max(overall, _lastOverall);
        _lastOverall = overall;

        int activeFiles = _active.Count;
        double currentFraction = activeFiles == 0
            ? (allAccounted ? 1d : 0d)
            : _active.Values.Max(static file => file.Fraction);

        _progress.Report(new BatchProgress
        {
            TotalFiles = _totalFiles,
            CompletedFiles = _completedFiles,
            SkippedFiles = _skippedFiles,
            FailedFiles = _failedFiles,
            CurrentFile = BuildCurrentFile(activeFiles),
            CurrentFileFraction = currentFraction,
            ActiveFiles = activeFiles,
            OverallFraction = overall,
            Elapsed = _runWatch.Elapsed,
        });
    }

    private string BuildCurrentFile(int activeFiles)
    {
        if (activeFiles == 0)
        {
            return _lastFile;
        }

        if (activeFiles == 1)
        {
            return _active.Keys.First();
        }

        return $"{activeFiles} files in parallel";
    }

    private sealed class ActiveFile
    {
        public int Done { get; set; }

        public int Total { get; set; }

        public double Fraction =>
            Total <= 0 ? 0d : Math.Min(Math.Clamp(Done / (double)Total, 0d, 1d), 0.99d);
    }
}
