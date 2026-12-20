# Subtitle Studio

English | [简体中文](README.zh-CN.md)

Turn the audio in a video into editable subtitles, then export them as transparent overlay videos or subtitle files.

![Subtitle Studio](docs/01-main-window.png)

## What it does

- Opens common video and audio files and lists every audio track it finds.
- Recognizes speech with a local model or a cloud service, showing subtitles while recognition is still running.
- Resumes from a checkpoint if recognition is interrupted and started again with the same model, keeping the subtitles and progress already produced.
- Lets you fix the text and adjust timing directly in the app, with a live style preview.
- Plays back only the audio tracks you select.
- Exports ready-to-use subtitle files or videos with a transparent subtitle layer.

## Download and install

The Releases page offers four packages:

| Package | What it is |
|---|---|
| `SubtitleStudio-Setup-x.y.z.exe` | Recommended. Installs the app with a local model and everything needed to play and export video. |
| `SubtitleStudio-Slim-Setup-x.y.z.exe` | Smaller installer. Requires the .NET 10 Desktop Runtime. |
| `SubtitleStudio-full.zip` | Portable full version. Unzip and run `SubtitleStudio.exe`; no installation needed. |
| `SubtitleStudio-slim.zip` | Portable slim version. Requires the .NET 10 Desktop Runtime. |

- Windows 10 or 11, 64-bit.
- The installer is per-user by default and does not require administrator rights. Uninstall from **Settings → Apps**.
- The slim packages need the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). All packages include ffmpeg.
- The installers are not code-signed, so Windows SmartScreen may warn on first launch. Choose **More info → Run anyway**.

## Quick start

1. The project manager opens first: double-click an existing project, or click **New project**. You can also drop a video or audio file onto the window to create a project named after the file and start extracting its audio right away.
2. On the timeline, tick the audio tracks you want to work on, pick a recognition model in the title bar, and click **Start recognition**.
3. Subtitles appear in the list while recognition runs; you can stop at any time, and starting again with the same model resumes from the checkpoint.
4. Correct the text in the subtitle list and drag subtitle blocks on the timeline to fix their timing.
5. Adjust the font, color, outline and position in the style bar; the preview updates live.
6. Click **Export** in the preview panel and choose a subtitle file or a transparent overlay video.

## Feature overview

### Project manager and window

- A project remembers the media path, the subtitles of every audio track and the subtitle style, and is saved in the local projects folder.
- The editor is split into four areas: subtitle list, timeline, style bar and preview. Panels can be dragged, docked and resized; the layout is remembered, and **Reset layout** restores the default.
- The language menu in the bottom bar switches between Simplified Chinese and English. On the first launch you pick the interface language first.

### Speech recognition

- **Local models**: download a model under **Settings → Local models** and recognition works offline. The model menu in the title bar lists available models. **GPU acceleration** and **Denoise before recognition** can also be enabled in Settings.
- **Cloud services**: add API keys to use SiliconFlow and TeleAI, or add your own OpenAI-compatible speech recognition service.
- Tracks are recognized in order and the title bar shows progress. After a stop or an unexpected interruption, running the same track again with the same model resumes from the checkpoint; with a different model, or for a track that is already complete, recognition starts over.
- Each audio track has its own subtitles. Tracks that are not ticked are skipped and keep their existing subtitles.

### Editing subtitles

- Edit text directly in the subtitle list. **Clear** removes all subtitles of the current track after confirmation.
- The **Shortcuts** button opens a panel listing all proofreading shortcuts (play/pause, previous/next subtitle, nudge timing, undo/redo and more) where you can rebind them.
- Click or drag on empty timeline space to seek. Drag a subtitle block to move it, drag its edges to change the duration, right-click empty space to add a subtitle, and right-click a block to delete it.

### Keyboard and mouse shortcuts

The proofreading shortcuts below can be rebound in **Shortcuts**: click the key button, press the new shortcut, and press `Esc` to cancel. Conflicting shortcuts are not saved, and **Reset all** restores the defaults.

| Action | Default shortcut |
|---|---|
| Play / pause | `space` |
| Previous subtitle | `up` |
| Next subtitle | `down` |
| Move subtitle earlier | `left` |
| Move subtitle later | `right` |
| Move subtitle end earlier | `Alt+left` |
| Move subtitle end later | `Alt+right` |
| Undo | `Ctrl+Z` |
| Redo | `Ctrl+Y` |
| Jump to the start of the selected subtitle | `enter` |
| Delete the selected subtitle | `delete` |

- Timing shortcuts move in 0.05 s steps; hold `Shift` to use 0.5 s steps. `Ctrl+Shift+Z` also works for redo.
- The proofreading shortcuts are ignored while you are typing in a text box or using controls such as a drop-down, button or slider.

| Timeline and other shortcuts | How |
|---|---|
| Zoom the timeline continuously | `Ctrl` + mouse wheel over the timeline (anchored at the playhead) |
| Fine zoom in / out | `Ctrl` + `+` / `Ctrl` + `-` (main keyboard or numeric keypad) |
| Zoom with the toolbar buttons | Click `+` / `−`; hold `Ctrl` while clicking for finer steps |
| Scroll the timeline horizontally | Mouse wheel |
| Pan the timeline | Middle-button drag, or `Alt` + left-button drag |
| Seek | Click or drag empty space on the timeline |
| Move a subtitle / change its duration | Drag the subtitle block / drag its left or right edge |
| Resize an export region | Drag the region's left or right edge |
| Subtitles and export regions | Right-click the timeline to add or delete a subtitle or export region |
| Add a model name in Settings | Type the name in the model box and press `enter` |
| Rename a project | Right-click the project in the project manager → **Rename**, type the name and press `enter`; press `Esc` to cancel |

### Style and preview

The style bar controls font, size, color, outline, bold, italic, bottom margin and quality. Custom `.ttf`, `.otf` and `.ttc` fonts can be imported. The preview shows the subtitle over a checkerboard background, where the checkerboard represents transparency.

### Export

| Format | Use |
|---|---|
| MKV (VP9) / MOV (ProRes 4444) | Overlay video with a transparent subtitle layer, suitable for editing software. |
| MP4 (H.264) | Regular video, no transparency. |
| SRT / ASS / VTT | Subtitle files. |

- Exporting an overlay video writes one file for every ticked track that has subtitles, at the original video's frame rate.
- Right-click a track on the timeline to create export regions and export selected time ranges. **Export with audio** mixes the original audio into the video, and a single track can also be exported as `.m4a`.

### Settings and tray

- Settings cover recognition providers, local models, GPU acceleration and denoise. Changes are saved when the settings window closes.
- Closing the window while recognition or export is running keeps the app in the tray so the work continues. The tray menu can reopen the window, start recognition, or force-close the app and clean up running tasks.
- When something fails, a red message appears at the bottom left of the window; hover to see the full text and click to copy it.

> **API keys are stored in plain text on this computer.** Anyone who can read your user profile can read them. Be careful on shared computers.

## Developer

DeepSeek

See [AGENTS.md](AGENTS.md) for development, build and packaging notes.
