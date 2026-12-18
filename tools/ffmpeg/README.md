# tools/ffmpeg

随仓库提供的自定义构建 ffmpeg / ffprobe，供 `publish.ps1` 打进发布包、`installer.ps1` 打进安装程序使用。

- 版本：FFmpeg 9.0.2（MinGW-W64 x86_64-ucrt-posix-seh 静态构建，GCC 16.2.0）
- 文件：`bin/ffmpeg.exe`、`bin/ffprobe.exe`（约 33 MB；不含 ffplay）
- 用途：音频抽取与降噪（`highpass` / `afftdn` / `aresample`）、波形、音频播放转码、字幕导出与透明叠加视频导出

## 构建参数（关键项）

```
--enable-static --disable-shared --disable-network --disable-everything
--enable-gpl --enable-version3 --enable-zlib --enable-libx264 --enable-libvpx --enable-libopus
--enable-protocol=file,pipe
--enable-demuxer=mov,matroska,avi,flv,mpegts,mpegps,asf,ogg,flac,mp3,wav,w64,aac,ac3,eac3,dts,truehd,mlp,aiff,au,caf,mxf,wtv,rawvideo
--enable-encoder=aac,pcm_s16le,libx264,libvpx_vp9,prores_ks,libopus
--enable-muxer=wav,mp4,mov,ipod,matroska,null
--enable-filter=highpass,afftdn,amix,aresample,aformat,anull,atrim,volume,anullsrc,scale,format,setsar
```

完整参数可用 `bin/ffmpeg.exe -hide_banner -version` 查看（configuration 一行）。

## 许可

本构建启用了 `--enable-gpl --enable-version3` 并链接 libx264 / libvpx / libopus，整体按 **GPL v3** 分发。
对外再分发安装包或本目录二进制时，请随附 FFmpeg 的 GPLv3 许可文本及对应源码的获取方式（见 https://ffmpeg.org/legal.html ）。
