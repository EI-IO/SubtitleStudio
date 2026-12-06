using System.Globalization;
using System.Text;

namespace SubtitleStudio.Core.Media;

/// <summary>把素材音轨按多个时间窗口裁出来，拼成一个 PCM wav（多区域导出用）。</summary>
public static class AudioSplicer
{
    /// <summary>逐段解码成 48kHz 立体声 PCM，再在托管代码里拼成一条 wav。</summary>
    public static async Task SpliceAsync(
        string source,
        IReadOnlyList<(double Start, double End)> windows,
        string output,
        int audioOrdinal,
        CancellationToken cancellationToken = default)
    {
        var ffmpeg = FfmpegTools.FfmpegPath
                     ?? throw new InvalidOperationException("找不到 ffmpeg，请把 ffmpeg 放到 tools/ffmpeg/bin 目录。");

        var parts = new List<string>();
        try
        {
            foreach (var (start, end) in windows)
            {
                var length = Math.Max(0.01, end - start);
                var part = Path.Combine(Path.GetTempPath(), $".ss-audio-{Guid.NewGuid():N}.wav");
                var (code, stderr) = await FfmpegTools.RunAsync(ffmpeg, new[]
                {
                    "-hide_banner", "-y",
                    "-ss", start.ToString("0.###", CultureInfo.InvariantCulture),
                    "-t", length.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", source,
                    "-vn",
                    "-map", $"0:a:{Math.Max(0, audioOrdinal)}",
                    "-ac", "2",
                    "-ar", "48000",
                    "-c:a", "pcm_s16le",
                    part
                }, cancellationToken).ConfigureAwait(false);

                if (code != 0 || !File.Exists(part))
                    throw new InvalidOperationException($"音频裁剪失败 (exit {code})：{ProcessText.Tail(stderr)}");

                parts.Add(part);
            }

            ConcatPcm(parts, output);
        }
        finally
        {
            foreach (var part in parts)
            {
                try { File.Delete(part); } catch { /* 临时文件删不掉不影响结果 */ }
            }
        }
    }

    private static void ConcatPcm(IReadOnlyList<string> parts, string output)
    {
        byte[]? format = null;
        long dataBytes = 0;

        using var writer = new FileStream(output, FileMode.Create, FileAccess.Write);
        writer.Write(new byte[44], 0, 44); // 先占位，数据写完回填头

        foreach (var part in parts)
        {
            using var input = new FileStream(part, FileMode.Open, FileAccess.Read);
            var (fmt, dataOffset, dataLength) = ReadWavInfo(input);
            format ??= fmt;
            dataBytes += dataLength;

            input.Position = dataOffset;
            var buffer = new byte[81920];
            var remaining = dataLength;
            while (remaining > 0)
            {
                var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read <= 0)
                    break;

                writer.Write(buffer, 0, read);
                remaining -= read;
            }
        }

        if (format is null)
            throw new InvalidOperationException("没有可拼接的音频数据");

        writer.Position = 0;
        WriteWavHeader(writer, format, dataBytes);
    }

    /// <summary>读 wav 的 fmt 块和 data 块位置；ffmpeg 写的是标准 PCM wav。</summary>
    private static (byte[] Format, long DataOffset, long DataLength) ReadWavInfo(FileStream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (new string(reader.ReadChars(4)) != "RIFF")
            throw new InvalidOperationException("不是 wav 文件");

        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
            throw new InvalidOperationException("不是 wav 文件");

        byte[]? format = null;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadInt32();
            var payloadStart = stream.Position;

            if (id == "fmt ")
            {
                format = reader.ReadBytes(size);
                if (size % 2 == 1)
                    stream.Position++;
            }
            else if (id == "data")
            {
                if (format is null)
                    throw new InvalidOperationException("wav 缺少 fmt 块");

                return (format, payloadStart, size);
            }
            else
            {
                stream.Position = payloadStart + size + (size % 2);
            }
        }

        throw new InvalidOperationException("wav 缺少 data 块");
    }

    private static void WriteWavHeader(Stream stream, byte[] format, long dataBytes)
    {
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        var padding = format.Length % 2;
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write((int)(4 + 8 + format.Length + padding + 8 + dataBytes));
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(format.Length);
        writer.Write(format);
        if (padding == 1)
            writer.Write((byte)0);

        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write((int)dataBytes);
    }
}