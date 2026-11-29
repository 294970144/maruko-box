namespace MarukoBox.Models;

/// <summary>
/// 音频转码参数预设。「音频」页的编码器 / 比特率 / 声道 / 采样率 选项汇总于此，
/// 由 <c>FfmpegService.BuildAudioArguments</c> 转换为 ffmpeg 命令行。
/// </summary>
public class AudioPreset
{
    /// <summary>目标格式标识：copy / aac / opus / flac / mp3 / wav / aiff / wma / vorbis / alac / wv / tta / ac3 / eac3 / mp2。</summary>
    public string Codec { get; set; } = "copy";

    /// <summary>目标比特率 (kbps)。0 表示由编码器自动决定。</summary>
    public int BitrateKbps { get; set; }

    /// <summary>目标声道数。0 表示保持原始声道。</summary>
    public int Channels { get; set; }

    /// <summary>目标采样率 (Hz)。0 表示保持原始采样率。</summary>
    public int SampleRate { get; set; }

    /// <summary>
    /// 目标格式对应的 ffmpeg 编码器名；copy 与未知格式返回 null。
    /// 这里列出的编码器均已用产品内置的 jellyfin-ffmpeg 7.1.1-5 / 7.1.1-7 核实存在。
    /// 刻意不纳入 dts / truehd / mlp：它们在 ffmpeg 中标记为 experimental，
    /// 不加 -strict experimental 会直接报错，放进 UI 只会让用户碰到失败。
    /// APE 同样不纳入：内置 ffmpeg 只有 ape 解码器、没有 ape 编码器。
    /// </summary>
    public static string? EncoderFor(string codec) => codec switch
    {
        "aac" => "aac",
        "opus" => "libopus",
        "flac" => "flac",
        "mp3" => "libmp3lame",
        "wav" => "pcm_s16le",
        "aiff" => "pcm_s16le",
        "wma" => "wmav2",
        "vorbis" => "libvorbis",
        "alac" => "alac",
        "wv" => "wavpack",
        "tta" => "tta",
        "ac3" => "ac3",
        "eac3" => "eac3",
        "mp2" => "mp2",
        _ => null
    };

    /// <summary>
    /// 目标格式的输出扩展名；copy 返回 null，表示沿用源文件后缀。
    /// </summary>
    public static string? ExtensionFor(string codec) => codec switch
    {
        "aac" => ".m4a",
        "opus" => ".opus",
        "flac" => ".flac",
        "mp3" => ".mp3",
        "wav" => ".wav",
        "aiff" => ".aiff",
        "wma" => ".wma",
        "vorbis" => ".ogg",
        "alac" => ".m4a",
        "wv" => ".wv",
        "tta" => ".tta",
        "ac3" => ".ac3",
        "eac3" => ".eac3",
        "mp2" => ".mp2",
        _ => null
    };

    /// <summary>
    /// 无损格式与「复制」忽略码率设置，参数摘要里也不显示码率，避免误导。
    /// </summary>
    public static bool IgnoresBitrate(string codec) => codec is
        "copy" or "flac" or "wav" or "aiff" or "alac" or "wv" or "tta";

    /// <summary>
    /// 编码器支持的最大声道数；用于界面动态约束可选声道，避免用户选了必然失败的组合。
    /// 数值来自对内置 jellyfin-ffmpeg 7.1.1-5 的实测（mp3/wma/mp2 只认单声道与立体声，
    /// ac3/eac3 支持到 5.1，其余支持到 7.1）。copy 不重编码，声道设置无意义，按 0 处理。
    /// </summary>
    public static int MaxChannelsFor(string codec) => codec switch
    {
        "mp3" or "wma" or "mp2" => 2,
        "ac3" or "eac3" => 6,
        "copy" => 0,
        _ => 8
    };
}
