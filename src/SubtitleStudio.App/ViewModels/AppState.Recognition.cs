using Avalonia.Threading;
using SubtitleStudio.App.Services;
using SubtitleStudio.Core.Asr;
using SubtitleStudio.Core.Media;
using SubtitleStudio.Core.Models;
using SubtitleStudio.Core.Projects;
using SubtitleStudio.Core.Subtitles;

namespace SubtitleStudio.App.ViewModels;

/// <summary>识别流程：逐条音轨抽音轨 → 识别 → 断句 → 填入该轨；识别中边出字幕，断点续跑。</summary>
public sealed partial class AppState
{
    private CancellationTokenSource? _recognitionCts;
    private volatile bool _stopRequested;

    /// <summary>
    /// 请求停止识别。识别跑在 CLI 子进程里，所以这里可以直接杀掉进程立即停止，
    /// 不必等当前音轨跑完。
    /// </summary>
    public void CancelRecognition()
    {
        if (!IsBusy)
            return;

        _stopRequested = true;
        BusyText = Loc.T("Status.Stopping");
        Status = Loc.T("Status.Stopping");
        _recognitionCts?.Cancel();
    }

    /// <summary>逐条识别勾选的音轨（没勾选的跳过，原有字幕保留），每条音轨各自得到一组字幕。</summary>
    public async Task RunRecognitionAsync()
    {
        if (Media is null || IsBusy)
            return;

        if (!File.Exists(Media.Path))
        {
            Status = Loc.T("Status.NoPlayableMedia");
            return;
        }

        // 只跑勾选的音轨：多轨素材里经常有背景音乐轨，识别它们纯属浪费时间
        var tracks = Tracks.Where(t => t.ExportEnabled).ToList();
        if (tracks.Count == 0)
        {
            Status = Loc.T("Status.RecognitionNoTracks");
            return;
        }

        // 空壳音轨（Index < 0：素材没音轨或素材丢了）没有音频可抽，跳过；一条能跑的都不剩就直说
        tracks = tracks.Where(t => t.Info.Index >= 0).ToList();
        if (tracks.Count == 0)
        {
            Status = Loc.T("Status.RecognitionNoAudio");
            return;
        }

        var isLocal = Backend == AsrBackend.Local;
        var modelPath = isLocal ? LocalModelPath() : null;

        if (isLocal && modelPath is null)
        {
            Status = Loc.T("Status.NoModel");
            AudioInfo = Loc.T("AudioInfo.LocalMissing");
            return;
        }

        if (!isLocal && !Settings.IsReady(Backend))
        {
            // 没填凭证：先问一次要不要去设置（用户可能当场就填好）
            if (RequestCredentialAsync is not null && await RequestCredentialAsync(Backend))
            {
                isLocal = Backend == AsrBackend.Local;
                modelPath = isLocal ? LocalModelPath() : null;
            }
            else
            {
                Status = Loc.T("Status.NeedCredential", MissingHintText(Backend));
                return;
            }
        }

        var modelKey = ModelKeyFor(isLocal, modelPath);
        var checkpointKey = CheckpointKey();
        var mediaKey = MediaKeyFor(Media);
        var savedCheckpoints = RecognitionCheckpointStore.Load(checkpointKey);
        // 选中的音轨里还有「同模型、同素材、上次没跑完」的断点，才算续跑；
        // 全都跑完再点「重新识别」则从头开始，不跳过任何轨。
        var resumingRun = tracks.Any(track =>
            savedCheckpoints.TryGetValue(track.Number, out var saved) &&
            saved is { Complete: false } &&
            saved.ModelKey == modelKey &&
            saved.MediaKey == mediaKey);

        bool IsCompleted(TrackItem track) =>
            savedCheckpoints.TryGetValue(track.Number, out var saved) &&
            saved is { Complete: true } &&
            saved.ModelKey == modelKey &&
            saved.MediaKey == mediaKey;

        try
        {
            IsBusy = true;
            Progress = 0;
            _stopRequested = false;
            _recognitionCts?.Dispose();
            _recognitionCts = new CancellationTokenSource();
            var token = _recognitionCts.Token;

            AudioInfo = isLocal
                ? Loc.T("AudioInfo.LocalWhisper", ModelCatalog.DisplayName(modelPath!))
                : ModelLabel;

            // 重新识别前清掉上一轮的进度和「完成」：没跑到的轨道不该显示完成
            foreach (var track in tracks)
            {
                if (resumingRun && IsCompleted(track))
                    continue;

                track.Progress = 0;
                track.Status = Loc.T("Track.Waiting");
            }

            for (var i = 0; i < tracks.Count; i++)
            {
                if (_stopRequested)
                    break;

                var current = tracks[i];
                if (resumingRun && IsCompleted(current) && savedCheckpoints[current.Number] is { } done)
                {
                    // 续跑时上次已经识别完的轨道直接保留，不再重跑
                    RestoreCompletedTrack(current, done);
                    continue;
                }

                await RecognizeTrackAsync(current, i, tracks.Count, isLocal, modelPath, modelKey, token);
            }

            if (_stopRequested)
            {
                Progress = 0;
                Status = Loc.T("Status.RecognitionStopped");
                // 中途停下不算「识别过」：按钮回到「开始识别」，下次从勾选的轨继续
                HasRecognized = false;
                Summarize(tracks, quiet: true);
                return;
            }

            Progress = 1;
            HasRecognized = true;
            Summarize(tracks);
        }
        catch (OperationCanceledException)
        {
            Status = Loc.T("Status.RecognitionStopped");
            HasRecognized = false;
            Summarize(tracks, quiet: true);
        }
        catch (Exception ex)
        {
            Status = Loc.T("Status.RecognitionFailed", ex.Message);
            ReportError(Loc.T("Status.RecognitionFailed", TlsDiagnostics.Describe(ex)));
        }
        finally
        {
            IsBusy = false;
            BusyText = string.Empty;
        }
    }

    /// <summary>当前识别模型的身份串：换了模型（或模型文件变了）断点就作废，得从头来。</summary>
    private string ModelKeyFor(bool isLocal, string? modelPath)
    {
        if (isLocal && modelPath is not null)
        {
            var size = File.Exists(modelPath) ? new FileInfo(modelPath).Length : 0;
            return $"local:{Path.GetFileName(modelPath)}:{size}";
        }

        if (Backend == AsrBackend.Custom)
        {
            var provider = Settings.ActiveCustomProvider();
            return provider is null
                ? "custom:none"
                : $"custom:{provider.Id}:{provider.BaseUrl}:{provider.Model}";
        }

        return Backend switch
        {
            AsrBackend.SiliconFlow => $"siliconflow:{Settings.SiliconFlowBaseUrl}:{Settings.SiliconFlowModel}",
            AsrBackend.TeleAi => $"teleai:{Settings.TeleAiBaseUrl}",
            _ => Backend.ToString()
        };
    }

    /// <summary>素材指纹：同一个工程里换了素材（或素材被替换）时，旧断点不再作数。</summary>
    private static string MediaKeyFor(MediaInfo media)
    {
        long length = 0;
        long ticks = 0;
        try
        {
            if (File.Exists(media.Path))
            {
                var info = new FileInfo(media.Path);
                length = info.Length;
                ticks = info.LastWriteTimeUtc.Ticks;
            }
        }
        catch
        {
            // 拿不到指纹就只靠路径
        }

        return $"{media.Path}|{length}|{ticks}";
    }

    /// <summary>断点文件标识：有工程用工程 id，命令行直接开文件时用素材路径的哈希。</summary>
    private string CheckpointKey()
    {
        if (!string.IsNullOrWhiteSpace(ProjectId))
        {
            var safe = new string(ProjectId.Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_').ToArray());
            if (safe.Length > 0)
                return "project-" + safe;
        }

        if (Media is not null)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var hash = Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Media.Path.ToLowerInvariant())));
            return "media-" + hash[..24];
        }

        return "unknown";
    }

    /// <summary>把当前工程的断点读回来挂到各轨上（不改变字幕）。</summary>
    private void LoadTrackCheckpoints()
    {
        if (Tracks.Count == 0)
            return;

        var map = RecognitionCheckpointStore.Load(CheckpointKey());
        foreach (var track in Tracks)
            track.Checkpoint = map.TryGetValue(track.Number, out var checkpoint) ? checkpoint : null;
    }

    private static void SaveCheckpointMap(string key, Dictionary<int, RecognitionCheckpoint> map)
    {
        try
        {
            RecognitionCheckpointStore.Save(key, map);
        }
        catch
        {
            // 断点写不进去（磁盘/权限）不能把识别带崩；下次最多从头来
        }
    }

    private static List<AsrSegment> RawSegments(RecognitionCheckpoint checkpoint)
        => checkpoint.Segments.Select(s => new AsrSegment(s.Text, s.Start, s.End)).ToList();

    /// <summary>原始识别段 → 字幕：先过滤幻觉，再补标点，最后断句。</summary>
    private (List<SubtitleCue> Cues, int Dropped) BuildCuesFromRaw(IReadOnlyList<AsrSegment> segments)
    {
        var cleaned = HallucinationFilter.Apply(segments);
        var punctuated = PunctuationRestorer.Restore(cleaned);
        var cues = CueSegmenter.Segment(punctuated, Style.MaxCharsPerLine).ToList();
        return (cues, segments.Count - cleaned.Count);
    }

    /// <summary>单条音轨的完整识别流程；失败只影响这一条。</summary>
    private async Task RecognizeTrackAsync(TrackItem track, int index, int total,
        bool isLocal, string? modelPath, string modelKey, CancellationToken token)
    {
        var media = Media!;
        var slice = 1.0 / total;
        var baseProgress = index * slice;

        // 导入时已经预抽过音轨的话，等它收尾后直接拿现成的，省掉一次整片解码
        await WaitAudioPreparationAsync(track);

        var checkpointKey = CheckpointKey();
        var mediaKey = MediaKeyFor(media);
        var checkpointMap = RecognitionCheckpointStore.Load(checkpointKey);
        if (!checkpointMap.TryGetValue(track.Number, out var checkpoint) || checkpoint is null)
            checkpoint = null;

        // 只有「同模型、同素材、上次没跑完」才从断点续；换模型/已完成都从头来
        var resumed = checkpoint is { Complete: false }
                      && checkpoint.ModelKey == modelKey
                      && checkpoint.MediaKey == mediaKey
                      && checkpoint.Segments.Count > 0;
        var cp = resumed
            ? checkpoint!
            : new RecognitionCheckpoint { ModelKey = modelKey, MediaKey = mediaKey };
        var priorSegments = resumed ? RawSegments(cp) : new List<AsrSegment>();
        var duration = media.DurationSeconds > 0
            ? media.DurationSeconds
            : Math.Max(cp.ResumeSeconds, priorSegments.Count > 0 ? priorSegments.Max(s => s.End) : 0);
        var resumeAt = resumed ? Math.Max(0, cp.ResumeSeconds) : 0;
        if (duration > 0)
            resumeAt = Math.Min(resumeAt, Math.Max(0, duration - 0.05));
        if (resumeAt < 0.05)
            resumeAt = 0;
        var prefix = duration > 0 ? Math.Clamp(resumeAt / duration, 0, 1) : 0;

        var temp = TempWorkspace.CreateFilePath(media.Path, ".wav");
        var ownsTemp = true;
        string? slicePath = null;
        var liveOpen = true;

        var liveGate = new object();
        var pendingLive = new List<AsrSegment>();
        var liveRaw = new List<AsrSegment>(priorSegments);
        var liveSignal = new SemaphoreSlim(0);
        var liveStopping = 0;
        var liveStopped = false;
        var liveLanguage = cp.Language ?? track.Language;
        Task? liveWorker = null;

        async Task StopLiveAsync()
        {
            if (liveStopped)
                return;
            liveStopped = true;
            liveOpen = false;
            lock (liveGate)
                Volatile.Write(ref liveStopping, 1);
            try
            {
                liveSignal.Release();
            }
            catch (ObjectDisposedException)
            {
            }

            if (liveWorker is not null)
            {
                try
                {
                    await liveWorker;
                }
                catch
                {
                }
            }

            liveSignal.Dispose();
        }

        // 在后台线程收段落：不在 UI 线程写断点或重算整份字幕
        void OnLiveSegment(AsrSegment segment)
        {
            lock (liveGate)
            {
                if (Volatile.Read(ref liveStopping) != 0)
                    return;
                pendingLive.Add(segment);
            }

            try
            {
                liveSignal.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        void ApplyLive(List<SubtitleCue> liveCues, double segmentEnd)
        {
            if (!liveOpen || token.IsCancellationRequested)
                return;

            ApplyLiveTrackCues(track, liveCues);
            if (duration > 0)
            {
                var fraction = Math.Clamp(segmentEnd / duration, 0, 1);
                track.Progress = Math.Max(track.Progress, 0.25 + fraction * 0.75);
                Progress = baseProgress + track.Progress * slice;
            }
        }

        async Task LiveLoopAsync()
        {
            try
            {
                while (true)
                {
                    List<AsrSegment>? batch = null;
                    lock (liveGate)
                    {
                        if (pendingLive.Count > 0)
                        {
                            batch = new List<AsrSegment>(pendingLive);
                            pendingLive.Clear();
                        }
                        else if (Volatile.Read(ref liveStopping) != 0)
                        {
                            break;
                        }
                    }

                    if (batch is null)
                    {
                        await liveSignal.WaitAsync().ConfigureAwait(false);
                        continue;
                    }

                    liveRaw.AddRange(batch);
                    var batchEnd = 0.0;
                    foreach (var segment in batch)
                    {
                        cp.Segments.Add(new RecognitionCheckpointSegment
                        {
                            Text = segment.Text,
                            Start = segment.Start,
                            End = segment.End
                        });
                        cp.ResumeSeconds = Math.Max(cp.ResumeSeconds, segment.End);
                        batchEnd = Math.Max(batchEnd, segment.End);
                    }

                    cp.Language ??= liveLanguage;
                    checkpointMap[track.Number] = cp;
                    SaveCheckpointMap(checkpointKey, checkpointMap);

                    var (liveCues, _) = BuildCuesFromRaw(liveRaw);
                    Dispatcher.UIThread.Post(() => ApplyLive(liveCues, batchEnd));
                }
            }
            catch
            {
                // 流式刷新失败不能影响识别主流程；最终结果还会完整写一次
            }
        }

        try
        {
            track.Status = Loc.T("Track.Extracting");
            track.Progress = 0;

            if (track.AudioPath is { } cached &&
                File.Exists(cached) &&
                track.AudioDenoised == Settings.Denoise)
            {
                TempWorkspace.TryDelete(temp);
                temp = cached;
                ownsTemp = false;
                track.Progress = 0.25;
                Progress = baseProgress + 0.25 * slice;
            }
            else
            {
                BusyText = Loc.T("Busy.ExtractingTrack", track.LabelShort);

                var extractProgress = new Progress<double>(p =>
                {
                    track.Progress = p * 0.25;
                    Progress = baseProgress + p * 0.25 * slice;
                });

                await AudioExtractor.ExtractWavAsync(
                    media.Path, temp, media.DurationSeconds, extractProgress,
                    cancellationToken: token, audioStreamIndex: track.Info.Index,
                    denoise: Settings.Denoise);
            }

            token.ThrowIfCancellationRequested();

            // 音频抽好以后才动字幕和断点：抽音轨失败时不毁掉上一次的进度
            checkpointMap[track.Number] = cp;
            track.Checkpoint = cp;
            SaveCheckpointMap(checkpointKey, checkpointMap);
            if (resumed)
            {
                // 从断点恢复：先把断点里已有的段显示出来，再继续往后识别
                var (restored, _) = BuildCuesFromRaw(priorSegments);
                BeginTrackCues(track, restored);
            }
            else
            {
                // 从头识别：清掉旧字幕，后面边识别边往里填
                BeginTrackCues(track, Array.Empty<SubtitleCue>());
            }

            var workWav = temp;
            if (resumeAt > 0)
            {
                slicePath = CreateRemainderWav(temp, resumeAt);
                if (slicePath is null)
                {
                    // 后面没有音频了：用断点已有的段直接收尾
                    FinishCheckpoint(track, cp, priorSegments, cp.Language, checkpointKey, checkpointMap);
                    return;
                }

                workWav = slicePath;
            }

            track.Status = Loc.T("Track.Recognizing");
            Status = $"{track.LabelShort} · {Loc.T("Track.Recognizing")}";
            BusyText = Loc.T("Busy.RecognizingWith", track.LabelShort,
                isLocal ? Path.GetFileName(modelPath!) : ModelLabel);

            track.Progress = 0.25 + prefix * 0.75;
            Progress = baseProgress + track.Progress * slice;

            var asrProgress = new Progress<AsrProgress>(p =>
            {
                var fraction = prefix + Math.Clamp(p.Fraction, 0, 1) * (1 - prefix);
                track.Progress = 0.25 + fraction * 0.75;
                Progress = baseProgress + track.Progress * slice;
                // 单条轨道报「识别完成」时整个任务可能还没跑完，别把它留在进度条旁边
                if (!string.IsNullOrEmpty(p.Message) && p.Fraction < 1)
                    BusyText = $"{track.LabelShort}: {p.Message}";
            });

            // 本地识别在 CLI 子进程里跑，取消令牌能直接杀掉进程（真停止）；
            // 云端识别本来就是 HTTP 请求，也能被令牌打断。
            liveWorker = Task.Run(LiveLoopAsync);
            var result = await TranscribeAsync(workWav, isLocal, modelPath, asrProgress, token,
                OnLiveSegment, resumeAt);

            // 最终以结果文件为准：把之前断点的段和这次新识别的段拼起来
            liveOpen = false;
            await StopLiveAsync();
            var allSegments = priorSegments.Concat(result.Segments).ToList();
            FinishCheckpoint(track, cp, allSegments, result.Language, checkpointKey, checkpointMap);
        }
        catch (OperationCanceledException)
        {
            liveOpen = false;
            await StopLiveAsync();
            track.Status = Loc.T("Track.Stopped");
            track.Progress = 0;
            throw;
        }
        catch (Exception ex)
        {
            liveOpen = false;
            await StopLiveAsync();
            // 取消时原生库收尾可能抛别的异常，不算失败
            if (token.IsCancellationRequested)
            {
                track.Status = Loc.T("Track.Stopped");
                track.Progress = 0;
                throw new OperationCanceledException(token);
            }

            track.Status = Loc.T("Track.Failed", ex.Message);
            ReportError($"{track.LabelShort}: {TlsDiagnostics.Describe(ex)}");
        }
        finally
        {
            liveOpen = false;
            await StopLiveAsync();
            if (slicePath is not null)
                TempWorkspace.TryDelete(slicePath);
            // 复用导入时抽好的音轨时不能删：后面别的音轨识别还要用
            if (ownsTemp)
                TempWorkspace.TryDelete(temp);
        }
    }

    /// <summary>续跑时跳过上次已经识别完的音轨：保留已有字幕，只恢复完成状态。</summary>
    private void RestoreCompletedTrack(TrackItem track, RecognitionCheckpoint checkpoint)
    {
        track.Checkpoint = checkpoint;
        track.Language = checkpoint.Language;
        track.Progress = 1;

        if (track.Cues.Count == 0)
        {
            var (restored, _) = BuildCuesFromRaw(RawSegments(checkpoint));
            if (restored.Count > 0)
                ReplaceTrackCues(track, restored, selectFirst: false);
        }

        var count = track.Cues.Count;
        track.Status = count == 0
            ? Loc.T("Track.None")
            : Loc.T("Track.Done", count, checkpoint.Language ?? "?");
    }

    /// <summary>把一条音轨的断点收尾（完成）：写入完整段并填字幕。</summary>
    private void FinishCheckpoint(TrackItem track, RecognitionCheckpoint checkpoint,
        List<AsrSegment> allSegments, string? language, string checkpointKey,
        Dictionary<int, RecognitionCheckpoint> checkpointMap)
    {
        checkpoint.Segments = allSegments.Select(segment => new RecognitionCheckpointSegment
        {
            Text = segment.Text,
            Start = segment.Start,
            End = segment.End
        }).ToList();
        checkpoint.Complete = true;
        checkpoint.ResumeSeconds = allSegments.Count > 0 ? allSegments.Max(segment => segment.End) : 0;
        checkpoint.Language = string.IsNullOrWhiteSpace(language) ? checkpoint.Language : language;
        track.Checkpoint = checkpoint;
        checkpointMap[track.Number] = checkpoint;
        SaveCheckpointMap(checkpointKey, checkpointMap);

        var (cues, dropped) = BuildCuesFromRaw(allSegments);
        ReplaceTrackCues(track, cues, selectFirst: true);
        track.Language = checkpoint.Language;
        track.Status = cues.Count == 0
            ? Loc.T("Track.None")
            : dropped > 0
                ? Loc.T("Track.DoneFiltered", cues.Count, checkpoint.Language ?? "?", dropped)
                : Loc.T("Track.Done", cues.Count, checkpoint.Language ?? "?");
        track.Progress = 1;
    }

    /// <summary>切出从 startSeconds 开始到末尾的 16k 单声道 PCM16 wav；不足 0.5 秒返回 null。</summary>
    private static string? CreateRemainderWav(string wavPath, double startSeconds)
    {
        var pcm = WavPcm.ReadPcm16(wavPath);
        var offset = (int)Math.Min(pcm.Length,
            Math.Max(0, Math.Round(startSeconds * AudioExtractor.SampleRate)) * 2);
        var remaining = pcm.Length - offset;
        if (remaining < AudioExtractor.SampleRate * 2 / 2)
            return null;

        var buffer = new byte[remaining];
        Buffer.BlockCopy(pcm, offset, buffer, 0, remaining);
        var slicePath = TempWorkspace.CreateFilePath(wavPath, ".wav");
        WavPcm.WritePcm16(slicePath, buffer, AudioExtractor.SampleRate);
        return slicePath;
    }

    /// <summary>
    /// 识别入口：VAD 开着、而且真能切出多段有声区间时，逐片识别再把时间轴拼回来；
    /// 否则退回整段识别。切不出东西（几乎全静音或纯噪音）就不硬切，交给原流程。
    /// timeOffset 是断点续识别时切片在原音频里的起点；onSegment 收到的是已加偏移的实时段。
    /// </summary>
    private async Task<AsrResult> TranscribeAsync(string wavPath,
        bool isLocal, string? modelPath, IProgress<AsrProgress> progress, CancellationToken token,
        Action<AsrSegment>? onSegment = null, double timeOffset = 0)
    {
        if (!Settings.Vad)
        {
            var single = await TranscribeChunkAsync(wavPath, isLocal, modelPath, progress, token,
                onSegment is null ? null : segment => onSegment(ShiftSegment(segment, timeOffset)));
            return ShiftResult(single, timeOffset);
        }

        // 整段 PCM 只读一次：规划有声区间与切片共用，省掉一遍全文件读取
        var sampleRate = AudioExtractor.SampleRate;
        var pcm = ReadPcmOrEmpty(wavPath);
        var regions = pcm.Length < 2 ? Array.Empty<SpeechRegion>() : VadCutter.Plan(pcm, sampleRate);
        if (regions.Count <= 1)
        {
            var whole = await TranscribeChunkAsync(wavPath, isLocal, modelPath, progress, token,
                onSegment is null ? null : segment => onSegment(ShiftSegment(segment, timeOffset)));
            return ShiftResult(whole, timeOffset);
        }

        var segments = new List<AsrSegment>();
        string? language = null;
        var slice = 1.0 / regions.Count;

        for (var index = 0; index < regions.Count; index++)
        {
            token.ThrowIfCancellationRequested();

            var region = regions[index];
            var from = Math.Clamp((int)Math.Round(region.StartSeconds * sampleRate) * 2, 0, pcm.Length);
            var to = Math.Clamp((int)Math.Round(region.EndSeconds * sampleRate) * 2, from, pcm.Length);
            if (to - from < sampleRate / 4 * 2)
                continue;

            var chunkPath = TempWorkspace.CreateFilePath(wavPath, ".wav");
            try
            {
                var buffer = new byte[to - from];
                Buffer.BlockCopy(pcm, from, buffer, 0, buffer.Length);
                WavPcm.WritePcm16(chunkPath, buffer, sampleRate);

                var baseProgress = index * slice;
                var chunkProgress = new Progress<AsrProgress>(p => progress?.Report(new AsrProgress(
                    baseProgress + Math.Clamp(p.Fraction, 0, 1) * slice, p.Message)));
                var offset = timeOffset + region.StartSeconds;

                // 始终包一层：把这一片的进度摊到整条进度条上（没有回调就静默丢掉）
                var part = await TranscribeChunkAsync(chunkPath, isLocal, modelPath, chunkProgress, token,
                    onSegment is null ? null : segment => onSegment(ShiftSegment(segment, offset)));
                if (string.IsNullOrWhiteSpace(language) && !string.IsNullOrWhiteSpace(part.Language))
                    language = part.Language;

                foreach (var segment in part.Segments)
                    segments.Add(ShiftSegment(segment, offset));
            }
            finally
            {
                TempWorkspace.TryDelete(chunkPath);
            }
        }

        return new AsrResult(language ?? string.Empty, segments);
    }

    private static AsrSegment ShiftSegment(AsrSegment segment, double offset)
    {
        if (offset == 0)
            return segment;

        return segment with
        {
            Start = segment.Start + offset,
            End = segment.End + offset,
            Words = segment.Words?
                .Select(word => word with { Start = word.Start + offset, End = word.End + offset })
                .ToList()
        };
    }

    private static AsrResult ShiftResult(AsrResult result, double offset)
        => offset == 0
            ? result
            : new AsrResult(result.Language, result.Segments.Select(segment => ShiftSegment(segment, offset)).ToList());

    /// <summary>读 wav 的 PCM16；读失败就给空数组（调用方会退回整段识别）。</summary>
    private static byte[] ReadPcmOrEmpty(string wavPath)
    {
        try
        {
            return WavPcm.ReadPcm16(wavPath);
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    private static void EmitSegments(AsrResult result, Action<AsrSegment>? onSegment)
    {
        if (onSegment is null)
            return;

        foreach (var segment in result.Segments)
            onSegment(segment);
    }

    private async Task<AsrResult> TranscribeChunkAsync(string wavPath,
        bool isLocal, string? modelPath, IProgress<AsrProgress> progress, CancellationToken token,
        Action<AsrSegment>? onSegment = null)
    {
        if (Backend == AsrBackend.TeleAi)
        {
            // 短语音识别：HTTPS + Bearer API Key，长音频自动切片
            var tele = await TeleAiClient.TranscribeAsync(
                Settings.TeleAiApiKey,
                wavPath,
                Settings.TeleAiBaseUrl,
                progress,
                token);
            EmitSegments(tele, onSegment);
            return tele;
        }

        if (Backend == AsrBackend.SiliconFlow)
        {
            using var remote = new RemoteAsrProvider(
                Loc.T("Menu.SiliconFlow"),
                Settings.SiliconFlowBaseUrl,
                Settings.SiliconFlowModel,
                Settings.SiliconFlowApiKey);
            var sf = await remote.TranscribeAsync(wavPath, new AsrOptions(), progress, token);
            EmitSegments(sf, onSegment);
            return sf;
        }

        if (Backend == AsrBackend.Custom)
        {
            // 自定义提供商走的也是 OpenAI 兼容的 /audio/transcriptions，与硅基流动同一条通路
            var provider = Settings.ActiveCustomProvider()
                ?? throw new InvalidOperationException(Loc.T("Label.CustomProviderMissing"));
            using var remote = new RemoteAsrProvider(
                provider.Name,
                provider.BaseUrl,
                provider.Model,
                provider.ApiKey);
            var custom = await remote.TranscribeAsync(wavPath, new AsrOptions(), progress, token);
            EmitSegments(custom, onSegment);
            return custom;
        }

        // 走子进程：真能随时杀掉；CLI 每识别出一段就打印一行 SEG，这里实时转给 onSegment
        // 线程数由 Core 自己按一半核心决定；GPU 有原生库且用户没关掉时才尝试
        var result = await CliBridge.TranscribeAsync(wavPath, modelPath!, null, progress, token,
            0, Settings.UseGpu && WhisperRuntimeInfo.GpuAvailable,
            onSegment is null ? null : segment => onSegment(new AsrSegment(segment.Text, segment.Start, segment.End)));
        var segments = result.Segments
            .Select(s => new AsrSegment(s.Text, s.Start, s.End))
            .ToList();
        return new AsrResult(result.Language ?? "auto", segments);
    }

    /// <summary>全部音轨跑完后，选中第一条有字幕的轨道并写一句总结。</summary>
    private void Summarize(List<TrackItem> tracks, bool quiet = false)
    {
        var ok = tracks.Count(t => t.Cues.Count > 0);
        var totalCues = tracks.Sum(t => t.Cues.Count);
        var first = tracks.FirstOrDefault(t => t.Cues.Count > 0) ?? tracks[0];

        SelectedTrack = first;

        if (quiet)
            return;

        Status = Loc.T("Status.TrackSummary", first.LabelShort, first.Cues.Count, first.Language ?? "?");

        if (tracks.Count > 1)
            Status = Loc.T("Status.TrackSummaryMulti", Status, ok, tracks.Count, totalCues);
    }

    /// <summary>新建一条字幕并接上编辑回调（识别结果和手动添加共用）。</summary>
    private CueItem NewCue(SubtitleCue model)
    {
        var item = new CueItem(model);
        // 改字前先留撤销快照：同一条连续输入 2 秒内只记一次
        item.TextEditing += (_, _) => PushUndo(Loc.T("Action.EditCue"), 2.0, item);
        item.Edited += (_, _) =>
        {
            NotifyCuesChanged();
            SchedulePreview();
        };
        return item;
    }

    /// <summary>把断句结果填进指定音轨，并接上编辑回调。</summary>
    private void FillTrack(TrackItem track, IEnumerable<SubtitleCue> cues)
    {
        PushUndo(Loc.T("Action.Recognition"), 0.5);
        ReplaceTrackCues(track, cues, selectFirst: true);
    }

    /// <summary>识别开始时替换该轨字幕并留一次撤销快照（断点恢复时先显示已有部分）。</summary>
    private void BeginTrackCues(TrackItem track, IEnumerable<SubtitleCue> cues)
    {
        PushUndo(Loc.T("Action.Recognition"), 0.5);
        ReplaceTrackCues(track, cues, selectFirst: true);
    }

    /// <summary>
    /// 流式识别时把新算出的字幕合到已有列表：只替换尾部变化的部分，
    /// 避免每收到一段就把整张字幕列表清空重加（长音频段数多时会让 UI 线程越来越卡）。
    /// </summary>
    private void ApplyLiveTrackCues(TrackItem track, IReadOnlyList<SubtitleCue> cues)
    {
        var existing = track.Cues;
        var common = 0;
        while (common < existing.Count && common < cues.Count &&
               existing[common].Start == cues[common].Start &&
               existing[common].End == cues[common].End &&
               existing[common].Text == cues[common].Text)
        {
            common++;
        }

        if (common == existing.Count && common == cues.Count)
            return;

        var selectedIndex = ReferenceEquals(track, SelectedTrack) && SelectedCue is not null
            ? existing.IndexOf(SelectedCue)
            : -1;

        for (var i = existing.Count - 1; i >= common; i--)
            existing.RemoveAt(i);
        for (var i = common; i < cues.Count; i++)
            existing.Add(NewCue(cues[i]));

        if (ReferenceEquals(track, SelectedTrack))
        {
            if (SelectedCue is null || !existing.Contains(SelectedCue))
            {
                SelectedCue = selectedIndex >= 0 && selectedIndex < existing.Count
                    ? existing[selectedIndex]
                    : existing.FirstOrDefault();
            }

            NotifyCuesChanged();
            SchedulePreview();
        }

        // 非选中轨道的字幕也要让时间轴重画
        OnPropertyChanged(nameof(Tracks));
    }

    /// <summary>替换一条轨道的字幕项，并通知时间轴/字幕列表刷新（不碰撤销和脏标记）。</summary>
    private void ReplaceTrackCues(TrackItem track, IEnumerable<SubtitleCue> cues, bool selectFirst)
    {
        track.Cues.Clear();
        foreach (var cue in cues)
            track.Cues.Add(NewCue(cue));

        if (ReferenceEquals(track, SelectedTrack))
        {
            if (selectFirst || SelectedCue is null || !track.Cues.Contains(SelectedCue))
                SelectedCue = track.Cues.FirstOrDefault();
            NotifyCuesChanged();
            SchedulePreview();
        }

        // 非选中轨道的字幕也要让时间轴重画
        OnPropertyChanged(nameof(Tracks));
    }

    /// <summary>
    /// 在时间轴的空白处新增一条字幕：从点击位置开始，默认 2 秒；
    /// 后面紧挨着字幕就截到它的开始处，不覆盖已有的块。
    /// </summary>
    public CueItem? AddCueAt(double time)
    {
        var track = SelectedTrack;
        if (track is null)
            return null;

        var limit = Duration > 0 ? Duration : double.MaxValue;
        var start = Math.Clamp(time, 0, Math.Max(0, limit - 0.1));

        // 点击附近可能紧贴前后字幕：退到前一条结束处，不压到已有的块
        var previousEnd = track.Cues.Where(c => c.Start < start)
            .Select(c => c.End)
            .DefaultIfEmpty(0)
            .Max();
        start = Math.Max(start, previousEnd);

        var nextStart = track.Cues.Where(c => c.Start >= start)
            .Select(c => (double?)c.Start)
            .Min();

        // 前后只隔了不到 0.1 秒，塞不下最短字幕，放弃这次新增
        var maxEnd = nextStart ?? limit;
        if (maxEnd - start < 0.1)
            return null;

        var end = Math.Max(start + 0.1, Math.Min(start + 2, maxEnd));

        PushUndo(Loc.T("Action.AddCue"));
        var item = NewCue(new SubtitleCue { Start = start, End = end });

        // 列表和导出都按时间顺序读 Cues，插入时保持有序
        var index = 0;
        while (index < track.Cues.Count && track.Cues[index].Start <= start)
            index++;
        track.Cues.Insert(index, item);

        SelectedCue = item;
        NotifyCuesChanged();
        SchedulePreview();
        return item;
    }

    /// <summary>删掉一条字幕（时间轴右键菜单），返回是否真的删掉了。</summary>
    public bool RemoveCue(CueItem cue)
    {
        foreach (var track in Tracks)
        {
            if (!track.Cues.Contains(cue))
                continue;

            PushUndo(Loc.T("Action.DeleteCue"));
            track.Cues.Remove(cue);

            if (ReferenceEquals(SelectedCue, cue))
                SelectedCue = track.Cues.FirstOrDefault(c => c.Start >= cue.Start) ?? track.Cues.LastOrDefault();

            NotifyCuesChanged();
            SchedulePreview();
            return true;
        }

        return false;
    }

    /// <summary>覆盖当前选中音轨的字幕。</summary>
    public void ReplaceCues(IEnumerable<SubtitleCue> cues)
    {
        if (SelectedTrack is not null)
            FillTrack(SelectedTrack, cues);
    }

    public void ClearCues()
    {
        if (SelectedTrack is null)
            return;

        PushUndo(Loc.T("Action.ClearCues"));
        SelectedTrack.Cues.Clear();
        SelectedCue = null;
        SelectedTrack.Status = Loc.T("Track.Cleared");
        NotifyCuesChanged();
        Status = Loc.T("Status.Cleared", SelectedTrack.LabelShort);
        SchedulePreview();
    }

    /// <summary>选中某条音轨（时间轴上点击轨道时调用）。</summary>
    public void SelectTrack(TrackItem track)
    {
        if (!ReferenceEquals(SelectedTrack, track))
            SelectedTrack = track;
    }

    /// <summary>从时间轴上删掉整条音轨（连同它的字幕），返回剩余轨道数。</summary>
    public int RemoveTrack(TrackItem track)
    {
        if (!Tracks.Remove(track))
            return Tracks.Count;

        MarkDirty();
        if (ReferenceEquals(SelectedTrack, track))
        {
            SelectedTrack = Tracks.FirstOrDefault();
            SelectedCue = SelectedTrack?.Cues.FirstOrDefault();
        }

        // 刚删掉的音轨可能已经混进播放缓存里
        InvalidatePlaybackMix();
        NotifyCuesChanged();
        SchedulePreview();
        return Tracks.Count;
    }

    /// <summary>当前音轨的字幕模型视图，预览与导出共用。</summary>
    public IReadOnlyList<SubtitleCue> CueModels() => Cues.Select(c => c.Model).ToList();

    /// <summary>多音轨时给导出文件名加上轨号后缀。</summary>
    private string TrackSuffix() =>
        Tracks.Count > 1 && SelectedTrack is { } track ? $"-t{track.Number}" : string.Empty;
}
