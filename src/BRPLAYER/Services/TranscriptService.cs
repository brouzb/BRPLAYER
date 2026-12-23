using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using BRPLAYER.Helpers;
using BRPLAYER.Models;

namespace BRPLAYER.Services;

public sealed class TranscriptService : IDisposable
{
    private readonly TranscriptStore _store;
    private readonly object _procLock = new();
    private CancellationTokenSource? _activeCts;
    private Process? _activeFfmpeg;
    private Process? _activeWorker;
    private bool _disposed;

    public event Action<TranscriptLiveUpdate>? LiveUpdate;
    public event Action<string, double, int, int>? ProgressChanged;
    public event Action<string>? StatusChanged;
    public event Action<bool>? BusyStateChanged;
    public event Action? AllItemsAlreadyReady;

    public bool IsBusy { get; private set; }

    public TranscriptService(TranscriptStore store) => _store = store;

    public static string? ResolveWorkerPath()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (string c in new[]
        {
            Path.Combine(baseDir, "Native", "tinyasr-worker.exe"),
            Path.Combine(baseDir, "tinyasr-worker.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Native", "tinyasr-worker.exe"))
        })
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    public static string? ResolveModelFile(string fileName) =>
        AsrModelCatalog.FindModelFileByName(fileName);

    public static string? ResolveFfmpegExecutable()
    {
        string? fromExport = HighlightExportService.ResolveFfmpegPath();
        if (!string.IsNullOrWhiteSpace(fromExport) && File.Exists(fromExport)) return fromExport;

        string rootNative = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Native", "ffmpeg.exe"));
        if (File.Exists(rootNative)) return rootNative;

        try
        {
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrWhiteSpace(pathEnv))
            {
                foreach (string dir in pathEnv.Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    string cand = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(cand)) return cand;
                }
            }
        }
        catch { }
        return null;
    }

    public static bool IsLanguageAvailable(string lang)
    {
        return ResolveWorkerPath() is not null &&
               AsrModelCatalog.ResolveModelForLanguage(lang) is not null &&
               ResolveModelFile("silero_vad.onnx") is not null &&
               ResolveFfmpegExecutable() is not null;
    }

    public void CancelCurrent()
    {
        CancellationTokenSource? cts;
        lock (_procLock) { cts = _activeCts; _activeCts = null; }
        try { cts?.Cancel(); } catch { }
        KillActiveProcesses();
        try { cts?.Dispose(); } catch { }
    }

    public Task StartBatchAsync(IReadOnlyList<MediaItem> items, string lang, bool forceRegenerate = false, bool useNoiseReduction = false)
    {
        if (_disposed || items.Count == 0) return Task.CompletedTask;
        CancelCurrent();
        var cts = new CancellationTokenSource();
        lock (_procLock) { _activeCts = cts; }
        string norm = AsrModelCatalog.NormalizeLangCode(lang);
        return Task.Run(() => RunBatchWorkerAsync(items.ToList(), norm, forceRegenerate, useNoiseReduction, cts.Token), cts.Token);
    }

    private async Task RunBatchWorkerAsync(List<MediaItem> items, string lang, bool forceRegenerate, bool useNoiseReduction, CancellationToken ct)
    {
        string? workerExe = ResolveWorkerPath();
        string? ffmpegExe = ResolveFfmpegExecutable();
        string modelFile = $"{lang}.tzf (download via Languages)";
        string? modelPath = AsrModelCatalog.ResolveModelForLanguage(lang);
        string? vadPath = ResolveModelFile("silero_vad.onnx");

        if (workerExe is null || ffmpegExe is null || modelPath is null || vadPath is null)
        {
            var missing = new List<string>();
            if (workerExe is null) missing.Add("tinyasr-worker.exe");
            if (ffmpegExe is null) missing.Add("ffmpeg.exe");
            if (modelPath is null) missing.Add(modelFile);
            if (vadPath is null) missing.Add("silero_vad.onnx");
            StatusChanged?.Invoke($"Missing ASR components: {string.Join(", ", missing)}");
            return;
        }

        // Reuse ANY already-complete transcript (cached in any language or sibling .srt) unless forced
        var queue = new List<MediaItem>();
        int validTotal = 0;
        int skippedReady = 0;

        foreach (var it in items)
        {
            if (string.IsNullOrWhiteSpace(it.FilePath) || !File.Exists(it.FilePath)) continue;
            validTotal++;
            if (!forceRegenerate && _store.HasCompleteTranscript(it.FilePath, lang))
            {
                skippedReady++;
                continue;
            }
            queue.Add(it);
        }

        if (queue.Count == 0)
        {
            StatusChanged?.Invoke($"All {validTotal} lessons already transcribed");
            AllItemsAlreadyReady?.Invoke();
            return;
        }

        SetBusy(true);
        int threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);
        int overallTotal = Math.Max(validTotal, queue.Count);

        try
        {
            string skipTag = skippedReady > 0 ? $" ({skippedReady} already ready, skipped)" : string.Empty;
            StatusChanged?.Invoke($"Loading {lang.ToUpperInvariant()} offline model{skipTag}...");
            var worker = StartBatchWorkerProcess(workerExe, modelPath, vadPath, lang, threads);
            lock (_procLock) { _activeWorker = worker; }

            string? readyLine = await worker.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(readyLine) || !readyLine.Contains("\"ready\""))
            {
                StatusChanged?.Invoke($"ASR engine failed to start: {readyLine}");
                return;
            }

            for (int idx = 0; idx < queue.Count; idx++)
            {
                ct.ThrowIfCancellationRequested();
                var item = queue[idx];
                int overallNum = skippedReady + idx + 1;
                string prefix = overallTotal > 1 ? $"[{overallNum}/{overallTotal}] {item.Title}" : item.Title;
                string extractLabel = useNoiseReduction ? "Extracting denoised audio" : "Extracting audio";
                StatusChanged?.Invoke($"{extractLabel}: {prefix}{skipTag}");
                ProgressChanged?.Invoke(item.FilePath, 2.0, overallNum, overallTotal);

                string tmpPcm = Path.Combine(Path.GetTempPath(), $"brp_asr_{Guid.NewGuid():N}.pcm");
                try
                {
                    long fileSize = 0;
                    try { fileSize = new FileInfo(item.FilePath).Length; } catch { }

                    bool ok = await ExtractAudioPcmAsync(ffmpegExe, item.FilePath, tmpPcm, useNoiseReduction, ct).ConfigureAwait(false);
                    if (!ok || !File.Exists(tmpPcm) || new FileInfo(tmpPcm).Length < 3200)
                    {
                        // Mark silent/no-audio lesson complete so it won't be re-processed on future course copies
                        var emptyData = new VideoTranscriptData
                        {
                            MediaFileName = Path.GetFileName(item.FilePath),
                            MediaTitle = item.Title,
                            Language = lang,
                            FileSizeBytes = fileSize,
                            IsComplete = true,
                            Cues = new List<TranscriptCue>()
                        };
                        string srtPathEmpty = _store.SaveTranscriptAndSrt(emptyData, item.FilePath);
                        ProgressChanged?.Invoke(item.FilePath, 100.0, overallNum, overallTotal);
                        LiveUpdate?.Invoke(new TranscriptLiveUpdate(
                            item.FilePath, lang, srtPathEmpty, Array.Empty<TranscriptCue>(), 100.0, true, overallNum, overallTotal,
                            $"No speech detected · {prefix}"));
                        continue;
                    }

                    await worker.StandardInput.WriteLineAsync($"JOB\t{tmpPcm}\t{lang}\t1\t20").ConfigureAwait(false);
                    await worker.StandardInput.FlushAsync(ct).ConfigureAwait(false);

                    var allWords = new List<TranscriptWord>(512);
                    int totalSegments = 1;
                    bool isRtl = AsrModelCatalog.IsRtlLanguage(lang);

                    while (!ct.IsCancellationRequested)
                    {
                        string? line = await worker.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                        if (line is null) break;
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        string ev = root.TryGetProperty("event", out var evEl) ? (evEl.GetString() ?? "") : "";

                        if (ev == "start")
                        {
                            totalSegments = Math.Max(1, root.TryGetProperty("segments", out var sEl) ? sEl.GetInt32() : 1);
                            StatusChanged?.Invoke($"Transcribing {prefix} (0%)...");
                            ProgressChanged?.Invoke(item.FilePath, 5.0, overallNum, overallTotal);
                        }
                        else if (ev == "piece")
                        {
                            double offset = root.TryGetProperty("offset", out var offEl) ? offEl.GetDouble() : 0.0;
                            int segNum = root.TryGetProperty("seg", out var segEl) ? segEl.GetInt32() : 1;
                            if (root.TryGetProperty("words", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var wEl in wArr.EnumerateArray())
                                {
                                    string txt = wEl.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? "") : "";
                                    if (string.IsNullOrWhiteSpace(txt)) continue;
                                    double st = offset + (wEl.TryGetProperty("start", out var stEl) ? stEl.GetDouble() : 0.0);
                                    double en = offset + (wEl.TryGetProperty("end", out var enEl) ? enEl.GetDouble() : st + 0.08);
                                    bool join = wEl.TryGetProperty("join", out var jEl) && jEl.ValueKind == JsonValueKind.True;
                                    allWords.Add(new TranscriptWord(txt, st, en, join));
                                }
                            }

                            var cues = BuildCues(allWords, isRtl);
                            var data = new VideoTranscriptData
                            {
                                MediaFileName = Path.GetFileName(item.FilePath),
                                MediaTitle = item.Title,
                                Language = lang,
                                FileSizeBytes = fileSize,
                                IsComplete = false,
                                Cues = cues
                            };

                            string srtPath = _store.SaveTranscriptAndSrt(data, item.FilePath);
                            double pct = Math.Clamp((double)segNum / totalSegments * 100.0, 1.0, 99.0);
                            string stage = overallTotal > 1
                                ? $"Transcribing [{overallNum}/{overallTotal}] {pct:0}% · {item.Title}"
                                : $"Transcribing {pct:0}% · {item.Title}";
                            ProgressChanged?.Invoke(item.FilePath, pct, overallNum, overallTotal);
                            LiveUpdate?.Invoke(new TranscriptLiveUpdate(item.FilePath, lang, srtPath, cues, pct, false, overallNum, overallTotal, stage));
                        }
                        else if (ev == "progress")
                        {
                            int segNum = root.TryGetProperty("seg", out var segEl) ? segEl.GetInt32() : 1;
                            int tot = Math.Max(1, root.TryGetProperty("total", out var tEl) ? tEl.GetInt32() : totalSegments);
                            double pct = Math.Clamp((double)segNum / tot * 100.0, 0.0, 99.0);
                            ProgressChanged?.Invoke(item.FilePath, pct, overallNum, overallTotal);
                            StatusChanged?.Invoke(overallTotal > 1
                                ? $"Transcribing [{overallNum}/{overallTotal}] {pct:0}% · {item.Title}"
                                : $"Transcribing {pct:0}% · {item.Title}");
                        }
                        else if (ev == "job_done")
                        {
                            var cues = BuildCues(allWords, isRtl);
                            var data = new VideoTranscriptData
                            {
                                MediaFileName = Path.GetFileName(item.FilePath),
                                MediaTitle = item.Title,
                                Language = lang,
                                FileSizeBytes = fileSize,
                                IsComplete = true,
                                Cues = cues
                            };
                            string srtPath = _store.SaveTranscriptAndSrt(data, item.FilePath);
                            string doneStage = overallTotal > 1
                                ? $"Done [{overallNum}/{overallTotal}] · {item.Title}"
                                : $"Transcript & .srt ready ({cues.Count} lines)";
                            ProgressChanged?.Invoke(item.FilePath, 100.0, overallNum, overallTotal);
                            LiveUpdate?.Invoke(new TranscriptLiveUpdate(item.FilePath, lang, srtPath, cues, 100.0, true, overallNum, overallTotal, doneStage));
                            break;
                        }
                        else if (ev == "error")
                        {
                            string msg = root.TryGetProperty("message", out var mEl) ? (mEl.GetString() ?? "Unknown ASR error") : "Unknown ASR error";
                            StatusChanged?.Invoke($"ASR error: {msg}");
                            break;
                        }
                    }
                }
                finally
                {
                    try { if (File.Exists(tmpPcm)) File.Delete(tmpPcm); } catch { }
                }
            }

            try
            {
                await worker.StandardInput.WriteLineAsync("QUIT").ConfigureAwait(false);
                await worker.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
            catch { }

            StatusChanged?.Invoke(overallTotal > 1
                ? $"Course transcription complete ({overallTotal}/{overallTotal} lessons ready)"
                : "Transcript & subtitles ready");
        }
        catch (OperationCanceledException) { StatusChanged?.Invoke("Transcription stopped"); }
        catch (Exception ex)
        {
            CrashLogger.LogError("TranscriptService.RunBatchWorker", ex);
            StatusChanged?.Invoke($"Transcription error: {ex.Message}");
        }
        finally
        {
            KillActiveProcesses();
            SetBusy(false);
        }
    }

    private static Process StartBatchWorkerProcess(string workerExe, string modelPath, string vadPath, string lang, int threads)
    {
        var psi = new ProcessStartInfo
        {
            FileName = workerExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in new[] { "--model", modelPath, "--vad", vadPath, "--batch", "--lang", lang, "--beam", "1", "--threads", threads.ToString(CultureInfo.InvariantCulture), "--window-sec", "20" })
            psi.ArgumentList.Add(arg);

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start tinyasr-worker.exe");
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        return proc;
    }

    private async Task<bool> ExtractAudioPcmAsync(string ffmpegExe, string mediaPath, string outputPcmPath, bool useNoiseReduction, CancellationToken ct)
    {
        if (useNoiseReduction)
        {
            string? rnnoiseModel = AudioEnhancerProfile.ResolveRnnoiseModelPath();
            if (!string.IsNullOrWhiteSpace(rnnoiseModel))
            {
                string escaped = AudioEnhancerProfile.EscapeFilterPathForWindows(rnnoiseModel);
                string rnnoiseFilter = $"aresample=48000,arnndn=m='{escaped}'";
                if (await RunFfmpegExtractPcmAsync(ffmpegExe, mediaPath, outputPcmPath, rnnoiseFilter, ct).ConfigureAwait(false) &&
                    File.Exists(outputPcmPath) && new FileInfo(outputPcmPath).Length >= 3200)
                {
                    return true;
                }
            }

            // Graceful fallback to FFT denoiser if arnndn is unavailable or failed
            if (await RunFfmpegExtractPcmAsync(ffmpegExe, mediaPath, outputPcmPath, "afftdn=nf=-25", ct).ConfigureAwait(false) &&
                File.Exists(outputPcmPath) && new FileInfo(outputPcmPath).Length >= 3200)
            {
                return true;
            }
        }

        return await RunFfmpegExtractPcmAsync(ffmpegExe, mediaPath, outputPcmPath, audioFilter: null, ct).ConfigureAwait(false);
    }

    private async Task<bool> RunFfmpegExtractPcmAsync(string ffmpegExe, string mediaPath, string outputPcmPath, string? audioFilter, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(mediaPath);
        psi.ArgumentList.Add("-vn");
        if (!string.IsNullOrWhiteSpace(audioFilter))
        {
            psi.ArgumentList.Add("-af");
            psi.ArgumentList.Add(audioFilter);
        }
        foreach (string arg in new[] { "-ac", "1", "-ar", "16000", "-f", "s16le", outputPcmPath })
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi);
        if (proc is null) return false;
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        lock (_procLock) { _activeFfmpeg = proc; }

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        finally
        {
            lock (_procLock) { if (ReferenceEquals(_activeFfmpeg, proc)) _activeFfmpeg = null; }
        }
    }

    public static List<TranscriptCue> BuildCues(IReadOnlyList<TranscriptWord> words, bool defaultRtl)
    {
        var cues = new List<TranscriptCue>();
        if (words.Count == 0) return cues;

        var sb = new StringBuilder(96);
        double cueStart = -1, cueEnd = 0;
        int cueIdx = 0;

        void Flush()
        {
            string text = sb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(text) && cueStart >= 0)
            {
                cues.Add(new TranscriptCue
                {
                    Index = cueIdx++,
                    StartSeconds = cueStart,
                    EndSeconds = Math.Max(cueStart + 0.35, cueEnd),
                    Text = text,
                    IsRtl = defaultRtl || TranscriptStore.ContainsPersianOrArabic(text)
                });
            }
            sb.Clear();
            cueStart = -1;
            cueEnd = 0;
        }

        foreach (var w in words)
        {
            if (string.IsNullOrWhiteSpace(w.Text)) continue;
            if (cueStart >= 0 && (w.Start - cueEnd > 0.72 || w.End - cueStart > 5.4 || sb.Length + w.Text.Length + 1 > 74))
                Flush();

            if (cueStart < 0) cueStart = Math.Max(0.0, w.Start);
            else if (!w.Join) sb.Append(' ');

            sb.Append(w.Text);
            cueEnd = Math.Max(cueEnd, w.End);

            char last = w.Text[^1];
            if ((last is '.' or '?' or '!' or '؟' or '؛') && sb.Length >= 26)
                Flush();
        }
        Flush();
        return cues;
    }

    private void SetBusy(bool busy) { IsBusy = busy; BusyStateChanged?.Invoke(busy); }

    private void KillActiveProcesses()
    {
        Process? ff; Process? wk;
        lock (_procLock) { ff = _activeFfmpeg; wk = _activeWorker; _activeFfmpeg = null; _activeWorker = null; }
        try { if (ff is not null && !ff.HasExited) ff.Kill(entireProcessTree: true); } catch { }
        try { ff?.Dispose(); } catch { }
        try { if (wk is not null && !wk.HasExited) wk.Kill(entireProcessTree: true); } catch { }
        try { wk?.Dispose(); } catch { }
    }

    public void Dispose() { if (_disposed) return; _disposed = true; CancelCurrent(); }
}
