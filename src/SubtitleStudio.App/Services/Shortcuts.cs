using Avalonia.Input;
using SubtitleStudio.Core.Asr;

namespace SubtitleStudio.App.Services;

/// <summary>可改的快捷键动作。</summary>
public enum ShortcutAction
{
    TogglePlay,
    PreviousCue,
    NextCue,
    NudgeEarlier,
    NudgeLater,
    NudgeEndEarlier,
    NudgeEndLater,
    Undo,
    Redo,
    SeekToCueStart,
    DeleteCue
}

/// <summary>一条快捷键定义：动作、界面文案键、出厂默认键位。</summary>
public sealed record ShortcutDefinition(ShortcutAction Action, string LabelKey, KeyGesture Default);

/// <summary>
/// 快捷键表：出厂默认在代码里，用户改过的存在设置文件的 shortcuts 里。
/// 保存格式是「Ctrl+Z」「Alt+Left」「Space」这种，方便手改配置文件。
/// </summary>
public static class Shortcuts
{
    // 默认键位与改之前的旧硬编码行为保持一致；Ctrl+Shift+Z 仍然当重做（不占一条可改项）
    private static readonly ShortcutDefinition[] Defs =
    {
        new(ShortcutAction.TogglePlay, "Shortcuts.Action.Play", new KeyGesture(Key.Space)),
        new(ShortcutAction.PreviousCue, "Shortcuts.Action.Previous", new KeyGesture(Key.Up)),
        new(ShortcutAction.NextCue, "Shortcuts.Action.Next", new KeyGesture(Key.Down)),
        new(ShortcutAction.NudgeEarlier, "Shortcuts.Action.NudgeEarlier", new KeyGesture(Key.Left)),
        new(ShortcutAction.NudgeLater, "Shortcuts.Action.NudgeLater", new KeyGesture(Key.Right)),
        new(ShortcutAction.NudgeEndEarlier, "Shortcuts.Action.EndEarlier", new KeyGesture(Key.Left, KeyModifiers.Alt)),
        new(ShortcutAction.NudgeEndLater, "Shortcuts.Action.EndLater", new KeyGesture(Key.Right, KeyModifiers.Alt)),
        new(ShortcutAction.Undo, "Shortcuts.Action.Undo", new KeyGesture(Key.Z, KeyModifiers.Control)),
        new(ShortcutAction.Redo, "Shortcuts.Action.Redo", new KeyGesture(Key.Y, KeyModifiers.Control)),
        new(ShortcutAction.SeekToCueStart, "Shortcuts.Action.Seek", new KeyGesture(Key.Enter)),
        new(ShortcutAction.DeleteCue, "Shortcuts.Action.Delete", new KeyGesture(Key.Delete))
    };

    private static readonly Dictionary<ShortcutAction, KeyGesture> Current = new();
    private static bool _loaded;

    public static IReadOnlyList<ShortcutDefinition> Definitions => Defs;

    public static KeyGesture Get(ShortcutAction action)
    {
        EnsureLoaded();
        return Current[action];
    }

    /// <summary>换一个键位并立刻写盘。</summary>
    public static void Set(ShortcutAction action, KeyGesture gesture)
    {
        EnsureLoaded();
        Current[action] = gesture;
        Persist();
    }

    /// <summary>改完想马上生效（比如外部改了设置文件）时调用。</summary>
    public static void Reload()
    {
        _loaded = false;
        EnsureLoaded();
    }

    public static void ResetAll()
    {
        foreach (var def in Defs)
            Current[def.Action] = def.Default;
        _loaded = true;
        Persist();
    }

    /// <summary>这个键位是不是已经被别的动作占着；占着就返回那个动作。</summary>
    public static ShortcutAction? Conflict(ShortcutAction action, KeyGesture gesture)
    {
        EnsureLoaded();
        foreach (var def in Defs)
        {
            if (def.Action == action)
                continue;
            var other = Current[def.Action];
            if (other.Key == gesture.Key && Normalize(other) == Normalize(gesture))
                return def.Action;
        }

        return null;
    }

    /// <summary>把按下的键匹配到动作；没有匹配返回 null。</summary>
    public static ShortcutAction? Match(Key key, KeyModifiers modifiers)
    {
        EnsureLoaded();

        // 老习惯：Ctrl+Shift+Z 永远是重做
        if (key == Key.Z && Mask(modifiers) == (KeyModifiers.Control | KeyModifiers.Shift))
            return ShortcutAction.Redo;

        var mods = Normalize(modifiers);
        foreach (var def in Defs)
        {
            var gesture = Current[def.Action];
            if (gesture.Key == key && Normalize(gesture.KeyModifiers) == mods)
                return def.Action;
        }

        return null;
    }

    /// <summary>写进设置文件：「Ctrl+Alt+Shift+键名」。</summary>
    public static string Format(KeyGesture gesture)
    {
        var parts = new List<string>(5);
        if ((gesture.KeyModifiers & KeyModifiers.Control) != 0)
            parts.Add("Ctrl");
        if ((gesture.KeyModifiers & KeyModifiers.Alt) != 0)
            parts.Add("Alt");
        if ((gesture.KeyModifiers & KeyModifiers.Shift) != 0)
            parts.Add("Shift");
        if ((gesture.KeyModifiers & KeyModifiers.Meta) != 0)
            parts.Add("Win");
        parts.Add(gesture.Key.ToString());
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out KeyGesture gesture)
    {
        gesture = new KeyGesture(Key.None);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var modifiers = KeyModifiers.None;
        var key = Key.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= KeyModifiers.Control;
                    continue;
                case "alt":
                    modifiers |= KeyModifiers.Alt;
                    continue;
                case "shift":
                    modifiers |= KeyModifiers.Shift;
                    continue;
                case "win":
                case "meta":
                    modifiers |= KeyModifiers.Meta;
                    continue;
            }

            if (key != Key.None || !Enum.TryParse<Key>(raw, ignoreCase: true, out var parsed) || parsed == Key.None)
                return false;
            key = parsed;
        }

        if (key == Key.None)
            return false;

        gesture = new KeyGesture(key, modifiers);
        return true;
    }

    /// <summary>给人看的样子：Ctrl+Z、Left、space（键名直接显示，不随界面语言翻译）。</summary>
    public static string Display(KeyGesture gesture)
    {
        var parts = new List<string>(5);
        if ((gesture.KeyModifiers & KeyModifiers.Control) != 0)
            parts.Add("Ctrl");
        if ((gesture.KeyModifiers & KeyModifiers.Alt) != 0)
            parts.Add("Alt");
        if ((gesture.KeyModifiers & KeyModifiers.Shift) != 0)
            parts.Add("Shift");
        if ((gesture.KeyModifiers & KeyModifiers.Meta) != 0)
            parts.Add("Win");
        parts.Add(KeyName(gesture.Key));
        return string.Join("+", parts);
    }

    public static string KeyName(Key key)
    {
        switch (key)
        {
            case Key.Space:
                return "space";
            case Key.Enter:
                return "enter";
            case Key.Delete:
                return "delete";
            case Key.Back:
                return "backspace";
            case Key.Escape:
                return "esc";
            case Key.Tab:
                return "tab";
            case Key.Up:
                return "up";
            case Key.Down:
                return "down";
            case Key.Left:
                return "left";
            case Key.Right:
                return "right";
            case Key.D0:
                return "0";
            case Key.D1:
                return "1";
            case Key.D2:
                return "2";
            case Key.D3:
                return "3";
            case Key.D4:
                return "4";
            case Key.D5:
                return "5";
            case Key.D6:
                return "6";
            case Key.D7:
                return "7";
            case Key.D8:
                return "8";
            case Key.D9:
                return "9";
            default:
                return key.ToString();
        }
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;

        _loaded = true;
        var saved = AsrSettingsStore.Load().Shortcuts;
        foreach (var def in Defs)
        {
            Current[def.Action] = saved.TryGetValue(def.Action.ToString(), out var text) && TryParse(text, out var gesture)
                ? gesture
                : def.Default;
        }
    }

    /// <summary>
    /// 匹配用的修饰键：不带 Ctrl/Alt/Win 的键位忽略 Shift —— Shift 仍然是「粗调」的意思，
    /// 所以按住 Shift+← 既算 ← 的粗调，也和 Shift+← 不冲突的普通 ← 绑定一致。
    /// </summary>
    private static KeyModifiers Normalize(KeyModifiers modifiers)
    {
        var mods = Mask(modifiers);
        return (mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0
            ? mods & ~KeyModifiers.Shift
            : mods;
    }

    private static KeyModifiers Normalize(KeyGesture gesture) => Normalize(gesture.KeyModifiers);

    private static KeyModifiers Mask(KeyModifiers modifiers) =>
        modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta);

    private static void Persist()
    {
        try
        {
            // 重新读一遍再只改 shortcuts，别把设置窗口里刚改的其他项覆盖掉
            var settings = AsrSettingsStore.Load();
            settings.Shortcuts = Current.ToDictionary(pair => pair.Key.ToString(), pair => Format(pair.Value));
            AsrSettingsStore.Save(settings);
        }
        catch
        {
            // 写不进去也不影响本次使用
        }
    }
}

