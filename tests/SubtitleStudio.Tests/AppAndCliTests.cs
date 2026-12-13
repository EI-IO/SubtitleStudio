using SubtitleStudio.App.Services;
using SubtitleStudio.App.ViewModels;
using SubtitleStudio.Cli;
using SubtitleStudio.Core.Asr;
using SubtitleStudio.Core.Models;
using SubtitleStudio.Core.Projects;

namespace SubtitleStudio.Tests;

internal static class AppAndCliTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("Cli.ArgsParse", () =>
        {
            var parsed = Args.Parse(["--input", "video.mp4", "--gpu", "0", "--models"]);
            Assert.Equal("video.mp4", parsed.Get("input"));
            Assert.Equal("0", parsed.Get("gpu"));
            Assert.True(parsed.Has("models"));
            Assert.False(parsed.Has("help"));
        });

        runner.AddAsync("Cli.SettingsSetTeleAiKey", async () =>
        {
            var tempPath = Path.Combine(Path.GetTempPath(), $"ss-cli-settings-{Guid.NewGuid():N}.json");
            var prev = Environment.GetEnvironmentVariable("SUBTITLESTUDIO_SETTINGS");
            try
            {
                Environment.SetEnvironmentVariable("SUBTITLESTUDIO_SETTINGS", tempPath);
                AsrSettingsStore.Save(new AsrSettings());

                var code = await CliRunner.RunAsync(["--settings", "--set-backend", "TeleAi", "--set-key", "sk-tele-123"]);
                Assert.Equal(0, code);

                var loaded = AsrSettingsStore.Load();
                Assert.Equal(AsrBackend.TeleAi, loaded.Backend);
                Assert.Equal("sk-tele-123", loaded.TeleAiApiKey);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SUBTITLESTUDIO_SETTINGS", prev);
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        });

        runner.AddAsync("Cli.RejectsUnknownOverlayFormat", async () =>
        {
            var tempWav = Path.Combine(Path.GetTempPath(), $"ss-cli-empty-{Guid.NewGuid():N}.wav");
            await File.WriteAllBytesAsync(tempWav, Array.Empty<byte>());
            try
            {
                // --asr-json 只接受 wav，非 wav 应返回 2
                var nonWav = await CliRunner.RunAsync(["--input", tempWav + ".txt", "--asr-json", tempWav + ".json"]);
                Assert.Equal(2, nonWav);
            }
            finally
            {
                if (File.Exists(tempWav))
                    File.Delete(tempWav);
            }
        });

        runner.Add("AppState.UndoRedoSymmetryAndDirty", () =>
        {
            Loc.Load();
            Loc.Use("zh");

            var state = new AppState();
            state.Tracks.Add(new TrackItem(new AudioStreamInfo(0, 1, "aac", 2, null, null)));
            state.SelectedTrack = state.Tracks[0];

            state.ReplaceCues([new SubtitleCue { Start = 1, End = 2, Text = "初始" }]);
            state.IsProjectDirty = false;

            // 修改文本触发 Undo 快照
            state.SelectedTrack.Cues[0].Text = "改后";
            Assert.True(state.IsProjectDirty);
            Assert.True(state.CanUndo);
            Assert.False(state.CanRedo);

            // Undo 应该恢复到 "初始"，并且标记 Dirty
            state.IsProjectDirty = false;
            state.Undo();
            Assert.Equal("初始", state.SelectedTrack.Cues[0].Text);
            Assert.True(state.IsProjectDirty);
            Assert.True(state.CanRedo);

            // Redo 必须真正恢复到 "改后"（修复前会错误保持在 "初始"）
            state.IsProjectDirty = false;
            state.Redo();
            Assert.Equal("改后", state.SelectedTrack.Cues[0].Text);
            Assert.True(state.IsProjectDirty);
        });

        runner.AddAsync("AppState.ProjectSwitchClearsUndoAndSortsCues", async () =>
        {
            var state = new AppState();
            state.Tracks.Add(new TrackItem(new AudioStreamInfo(0, 1, "aac", 2, null, null)));
            state.SelectedTrack = state.Tracks[0];
            state.ReplaceCues([new SubtitleCue { Start = 0, End = 1, Text = "旧工程" }]);
            Assert.True(state.CanUndo);

            var id = "test-open-" + Guid.NewGuid().ToString("N");
            try
            {
                ProjectStore.Save(id, new ProjectDocument
                {
                    Name = "OrderedProject",
                    Tracks =
                    [
                        new ProjectTrack
                        {
                            Ordinal = 1,
                            Cues =
                            [
                                new SubtitleCue { Start = 5, End = 6, Text = "后" },
                                new SubtitleCue { Start = 1, End = 2, Text = "前" }
                            ]
                        }
                    ]
                });

                var ok = await state.OpenProjectAsync(id);
                Assert.True(ok);
                // 打开工程后 Undo/Redo 必须已清空
                Assert.False(state.CanUndo);
                Assert.False(state.CanRedo);
                // 回填字幕按 Start 升序排列
                Assert.Equal(2, state.Tracks[0].Cues.Count);
                Assert.Equal("前", state.Tracks[0].Cues[0].Text);
                Assert.Equal("后", state.Tracks[0].Cues[1].Text);

                // RemoveTrack 应标脏
                state.IsProjectDirty = false;
                state.RemoveTrack(state.Tracks[0]);
                Assert.True(state.IsProjectDirty);
            }
            finally
            {
                ProjectStore.Delete(id);
            }
        });

        runner.Add("AppState.ExportClipAndMergeRegions", () =>
        {
            var cues = new[]
            {
                new SubtitleCue { Start = 1, End = 3, Text = "A" },
                new SubtitleCue { Start = 4, End = 6, Text = "B" },
                new SubtitleCue { Start = 10, End = 12, Text = "C" }
            };

            var merged = AppState.MergeRegions(cues, [(2, 5), (9, 13)]);
            Assert.Equal(3, merged.Count);
            Assert.Close(0, merged[0].Start);
            Assert.Close(1, merged[0].End);
            Assert.Equal("A", merged[0].Text);

            Assert.Close(2, merged[1].Start);
            Assert.Close(3, merged[1].End);
            Assert.Equal("B", merged[1].Text);

            // 第二段窗口 (9, 13) 接在前一段长度 (5-2=3) 之后：10-9+3 = 4
            Assert.Close(4, merged[2].Start);
            Assert.Close(6, merged[2].End);
            Assert.Equal("C", merged[2].Text);
        });
    }
}
