using System.Net;
using System.Text.Json;
using SkiaSharp;
using SubtitleStudio.Core.Asr;
using SubtitleStudio.Core.Export;
using SubtitleStudio.Core.Media;
using SubtitleStudio.Core.Models;
using SubtitleStudio.Core.Projects;
using SubtitleStudio.Core.Subtitles;

namespace SubtitleStudio.Tests;

internal static class CoreTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("SubtitleCue.JsonIgnoresDuration", () =>
        {
            var cue = new SubtitleCue { Start = 1.0, End = 3.5, Text = "hello" };
            var json = JsonSerializer.Serialize(cue);
            Assert.DoesNotContain("\"Duration\"", json);
            Assert.Contains("\"Text\":\"hello\"", json);
        });

        runner.Add("ProjectStore.SaveLoadAndPathValidation", () =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "ss-test-proj-" + Guid.NewGuid().ToString("N"));
            var prev = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_PROJECTS");
            try
            {
                // 仅测试直接文件与路径校验；ProjectStore.Root 为进程级静态只读属性
                Directory.CreateDirectory(tempDir);
                var doc = new ProjectDocument
                {
                    Name = "TestProj",
                    MediaPath = "demo.mp4",
                    DurationSeconds = 12,
                    Tracks =
                    [
                        new ProjectTrack
                        {
                            Ordinal = 1,
                            Cues = [new SubtitleCue { Start = 0, End = 2, Text = "Hi" }]
                        }
                    ]
                };

                var id = "test-" + Guid.NewGuid().ToString("N");
                try
                {
                    var savedId = ProjectStore.Save(id, doc);
                    Assert.Equal(id, savedId);

                    var loaded = ProjectStore.Load(id);
                    Assert.NotNull(loaded);
                    Assert.Equal("TestProj", loaded!.Name);
                    Assert.NotNull(loaded.Style);
                    Assert.Equal(1, loaded.Tracks.Count);
                    Assert.Equal("Hi", loaded.Tracks[0].Cues[0].Text);

                    // 手写缺少 Style / Tracks 的损坏 JSON 也能安全补全
                    var file = Path.Combine(ProjectStore.Root, id + ".ssproj");
                    File.WriteAllText(file, """{"Name":"Minimal","Style":null,"Tracks":null}""");
                    var minimal = ProjectStore.Load(id);
                    Assert.NotNull(minimal);
                    Assert.NotNull(minimal!.Style);
                    Assert.NotNull(minimal.Tracks);
                }
                finally
                {
                    ProjectStore.Delete(id);
                }

                // 路径穿越 ID 必须被拒绝
                Assert.Throws<ArgumentException>(() => ProjectStore.Save("../escape", doc));
                Assert.Throws<ArgumentException>(() => ProjectStore.Save("sub/dir", doc));
                Assert.Null(ProjectStore.Load("../escape"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("SUBTITLESTUDIO_PROJECTS", prev);
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        });

        runner.Add("CueSegmenter.SegmentsAndNoOverlap", () =>
        {
            var segments = new[]
            {
                new AsrSegment("你好世界，今天天气真不错！", 0.0, 4.0),
                new AsrSegment("This is an English subtitle line for wrapping test.", 3.9, 8.0),
                new AsrSegment("。", 8.0, 8.2)
            };

            var cues = CueSegmenter.Segment(segments, maxChars: 16, maxDuration: 5.0, minDuration: 0.9);
            Assert.True(cues.Count >= 2, "Expected multiple cues.");

            for (var i = 0; i < cues.Count; i++)
            {
                Assert.True(cues[i].End > cues[i].Start, $"Cue {i} duration must be positive.");
                if (i > 0)
                    Assert.True(cues[i].Start >= cues[i - 1].End, $"Cue {i} overlaps previous.");
            }
        });

        runner.Add("PunctuationRestorer.WordGapsAndBrackets", () =>
        {
            var segs = new[]
            {
                new AsrSegment("[Bell]", 0, 1),
                new AsrSegment("hello world", 1, 4, new[]
                {
                    new AsrWord("hello", 1.0, 1.4),
                    new AsrWord("world", 2.3, 2.8)
                })
            };

            var restored = PunctuationRestorer.Restore(segs);
            Assert.Equal("[Bell]", restored[0].Text);
            Assert.Equal("hello。world。", restored[1].Text);
        });

        runner.Add("HallucinationFilter.FiltersSpamSilentAndRepeats", () =>
        {
            var segs = new[]
            {
                new AsrSegment("[Music]", 0, 2),
                new AsrSegment("谢谢大家观看", 2, 4),
                new AsrSegment("啊啊啊啊啊啊啊啊啊啊", 4, 6),
                new AsrSegment("同一句", 6, 7),
                new AsrSegment("同一句", 7, 8),
                new AsrSegment("同一句", 8, 9),
                new AsrSegment("正常台词", 9, 11)
            };

            var kept = HallucinationFilter.Apply(segs);
            Assert.Equal(3, kept.Count);
            Assert.Equal("同一句", kept[0].Text);
            Assert.Equal("同一句", kept[1].Text);
            Assert.Equal("正常台词", kept[2].Text);
        });

        runner.Add("SubtitleWriters.FormatsAndAssEscaping", () =>
        {
            var cues = new[]
            {
                new SubtitleCue { Start = 1.25, End = 3.5, Text = "Line1\\{x}\nLine2" }
            };
            var srt = SubtitleWriters.WriteSrt(cues);
            Assert.Contains("00:00:01,250 --> 00:00:03,500", srt);

            var vtt = SubtitleWriters.WriteVtt(cues);
            Assert.Contains("WEBVTT", vtt);
            Assert.Contains("00:00:01.250 --> 00:00:03.500", vtt);

            var ass = SubtitleWriters.WriteAss(cues, CueStyle.Default);
            Assert.Contains(@"Line1\\\{x\}\NLine2", ass);
            Assert.Equal("&HFF0000FF", SubtitleWriters.ToAssColor("#FFFF0000"));
        });

        runner.Add("WavPcm.AudioChunkerAndVadCutter", () =>
        {
            const int sampleRate = 16000;
            var totalSamples = sampleRate * 12;
            var pcm = new byte[totalSamples * 2];

            // 第 1~4 秒有声，5~7 秒静音，7~11 秒有声
            for (var s = sampleRate * 1; s < sampleRate * 4; s++)
            {
                var val = (short)4000;
                pcm[s * 2] = (byte)(val & 0xFF);
                pcm[s * 2 + 1] = (byte)((val >> 8) & 0xFF);
            }
            for (var s = sampleRate * 7; s < sampleRate * 11; s++)
            {
                var val = (short)-4000;
                pcm[s * 2] = (byte)(val & 0xFF);
                pcm[s * 2 + 1] = (byte)((val >> 8) & 0xFF);
            }

            var wavPath = Path.Combine(Path.GetTempPath(), $"ss-wav-{Guid.NewGuid():N}.wav");
            try
            {
                WavPcm.WritePcm16(wavPath, pcm, sampleRate);
                var readBack = WavPcm.ReadPcm16(wavPath);
                Assert.Equal(pcm.Length, readBack.Length);
            }
            finally
            {
                if (File.Exists(wavPath))
                    File.Delete(wavPath);
            }

            var chunks = AudioChunker.Plan(pcm, maxChunkSeconds: 8, overlapSeconds: 1.0, sampleRate: sampleRate);
            Assert.True(chunks.Count >= 2, "Expected long PCM to split into chunks.");
            Assert.True(chunks[0].EndSeconds > chunks[1].StartSeconds, "Expected overlap between adjacent chunks.");

            var regions = VadCutter.Plan(pcm, sampleRate);
            Assert.Equal(2, regions.Count);
            Assert.True(regions[0].StartSeconds <= 1.05 && regions[0].EndSeconds >= 3.95);
            Assert.True(regions[1].StartSeconds <= 7.05 && regions[1].EndSeconds >= 10.95);
        });

        runner.Add("OverlayLayoutAndRenderer.ConsistencyAndBoundary", () =>
        {
            var cues = new[]
            {
                new SubtitleCue { Start = 0.0, End = 2.0, Text = "Hello world from SubtitleStudio" },
                new SubtitleCue { Start = 2.0, End = 4.0, Text = "Second cue" }
            };
            var style = new CueStyle { Bold = true, Italic = true, MaxCharsPerLine = 14 };
            var layout = OverlayLayout.Measure(cues, style, OverlayQuality.Hd);
            Assert.True(layout.Width >= 160 && layout.Width % 2 == 0);
            Assert.True(layout.Height >= 72 && layout.Height % 2 == 0);

            using var renderer = new SubtitleLayerRenderer(layout.Width, layout.Height, layout.Scale, centerVertically: true);
            var pngAtBoundary = renderer.RenderToPng(cues, style, 2.0);
            var pngOnlySecond = renderer.RenderToPng(new[] { cues[1] }, style, 2.0);
            // 边界 t=2.0 只画第二条，不与第一条叠画
            Assert.True(pngAtBoundary.AsSpan().SequenceEqual(pngOnlySecond), "Boundary frame should match second cue only.");
        });

        runner.AddAsync("SubtitleLayerRenderer.ConcurrentTypefaceCacheSafe", async () =>
        {
            // 触发超过 MaxCachedTypefaces(16) 的并发解析，确保不会抛出 ObjectDisposedException
            var tasks = Enumerable.Range(0, 24).Select(i => Task.Run(() =>
            {
                var style = new CueStyle { FontFamily = i % 2 == 0 ? "Microsoft YaHei" : $"MissingFont_{i}", Bold = i % 3 == 0 };
                var (face, fromFile) = SubtitleLayerRenderer.ResolveTypefaceFor(style);
                Assert.NotNull(face);
                using var paint = SubtitleLayerRenderer.CreateMeasurePaint(face, 24f, style, fromFile);
                var w = paint.MeasureText("测试并发字体解析");
                Assert.True(w > 0);
            }));
            await Task.WhenAll(tasks);
        });

        runner.Add("RemoteAsrProvider.DisposeRespectsSharedHttpClient", () =>
        {
            var shared = new HttpClient();
            using (var provider = new RemoteAsrProvider("Test", "https://example.com/v1", "m", "k", shared))
            {
                Assert.Equal("Test", provider.Name);
            }

            // 共享 HttpClient 未被 Dispose：设置头部或访问属性不应抛 ObjectDisposedException
            shared.Timeout = TimeSpan.FromSeconds(10);
            shared.Dispose();
        });

        runner.Add("TeleAiClient.ParseSentencesOverlapAndErrors", () =>
        {
            var json = """
                {
                  "code": 10000,
                  "result": {
                    "sentences": [
                      { "texts": "前片保留", "begin_time": 100, "end_time": 900 },
                      { "texts": "越界跳过", "begin_time": 5000, "end_time": 6000 }
                    ]
                  }
                }
                """;
            var segs = TeleAiClient.ParseSentences(json, offsetSeconds: 10, fromSeconds: 10, toSeconds: 14, audioEnd: 15);
            Assert.Equal(1, segs.Count);
            Assert.Equal("前片保留", segs[0].Text);
            Assert.Close(10.1, segs[0].Start);

            var errJson = """{"code": 50001, "message": "bad token"}""";
            Assert.Throws<InvalidOperationException>(() => TeleAiClient.ParseSentences(errJson));
        });

        runner.Add("AsrSettingsStore.SaveLoadRoundtrip", () =>
        {
            var tempPath = Path.Combine(Path.GetTempPath(), $"ss-settings-{Guid.NewGuid():N}.json");
            var prev = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_SETTINGS");
            try
            {
                Environment.SetEnvironmentVariable("SUBTITLESTUDIO_SETTINGS", tempPath);
                var s = new AsrSettings
                {
                    Backend = AsrBackend.TeleAi,
                    TeleAiApiKey = "sk-test",
                    Denoise = false,
                    Vad = false
                };
                AsrSettingsStore.Save(s);
                Assert.True(File.Exists(tempPath));

                var loaded = AsrSettingsStore.Load();
                Assert.Equal(AsrBackend.TeleAi, loaded.Backend);
                Assert.Equal("sk-test", loaded.TeleAiApiKey);
                Assert.False(loaded.Denoise);
                Assert.False(loaded.Vad);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SUBTITLESTUDIO_SETTINGS", prev);
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        });
    }
}
