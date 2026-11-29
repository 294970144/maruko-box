using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MarukoBox.Helpers;
using MarukoBox.Models;
using MarukoBox.Services;

namespace MarukoBox.ViewModels;

/// <summary>
/// 音频页 ViewModel：批量音频转码（编码器 / 比特率 / 声道 / 采样率）。
/// 进度回调统一经 <see cref="App.RunOnUiThread"/> 封送，避免跨线程更新可视化树。
/// </summary>
public partial class AudioViewModel : ObservableObject
{
    private readonly IFfmpegService _ffmpeg = AppServices.Ffmpeg;
    private readonly IConfigService _config = AppServices.Config;
    private CancellationTokenSource? _cts;
    private string? _namingRule;

    /// <summary>当前生效的输出文件命名规则（每个 VM 实例只读一次配置，之后缓存）。</summary>
    private string NamingRule =>
        _namingRule ??= OutputNaming.Normalize(_config.Load().OutputFileNameRule);

    /// <summary>批量队列（复用 EncodeItem，仅用到音视频无关字段）。</summary>
    public ObservableCollection<EncodeItem> Queue { get; } = new();

    /// <summary>队列是否非空，供 UI 显隐列表使用（避免把 int 误喂给 bool 转换器）。</summary>
    public bool HasQueue => Queue.Count > 0;

    /// <summary>当前用户级别（控制界面控件显示范围；重启生效）。</summary>
    public UserLevel UserLevel { get; } = UserLevels.Parse(AppServices.Config.Load().UserLevel);

    public AudioViewModel()
    {
        Queue.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasQueue));
        OutputDir = _config.Load().OutputDirectory;
        RefreshAvailableChannels();
    }

    public ObservableCollection<OptionEntry> CodecOptions { get; } = new()
    {
        new() { Value = "copy", Name = "复制（不重编码）" },
        new() { Value = "aac", Name = "AAC" },
        new() { Value = "opus", Name = "Opus" },
        new() { Value = "mp3", Name = "MP3（LAME）" },
        new() { Value = "wma", Name = "WMA" },
        new() { Value = "vorbis", Name = "Ogg Vorbis" },
        new() { Value = "ac3", Name = "AC3（杜比）" },
        new() { Value = "eac3", Name = "E-AC3（杜比）" },
        new() { Value = "mp2", Name = "MP2" },
        new() { Value = "flac", Name = "FLAC（无损）" },
        new() { Value = "alac", Name = "ALAC（Apple 无损）" },
        new() { Value = "wav", Name = "WAV（PCM 16-bit 无损）" },
        new() { Value = "aiff", Name = "AIFF（PCM 16-bit 无损）" },
        new() { Value = "wv", Name = "WavPack（无损）" },
        new() { Value = "tta", Name = "TTA（无损）" }
    };

    public ObservableCollection<OptionEntry> BitrateOptions { get; } = new()
    {
        new() { Value = "0", Name = "自动" },
        new() { Value = "96", Name = "96 kbps" },
        new() { Value = "128", Name = "128 kbps" },
        new() { Value = "192", Name = "192 kbps" },
        new() { Value = "256", Name = "256 kbps" },
        new() { Value = "320", Name = "320 kbps" }
    };

    /// <summary>声道全集（含所有档位），用于把选中值翻译成摘要文案。</summary>
    public ObservableCollection<OptionEntry> ChannelOptions { get; } = new()
    {
        new() { Value = "0", Name = "自动" },
        new() { Value = "1", Name = "单声道" },
        new() { Value = "2", Name = "立体声" },
        new() { Value = "6", Name = "5.1 环绕" },
        new() { Value = "8", Name = "7.1 全景声" }
    };

    /// <summary>当前编码器实际可选的声道（A3 动态约束，避免给出必然失败的档位）。</summary>
    public ObservableCollection<OptionEntry> AvailableChannels { get; } = new();

    public ObservableCollection<OptionEntry> SampleRateOptions { get; } = new()
    {
        new() { Value = "0", Name = "自动" },
        new() { Value = "22050", Name = "22050 Hz" },
        new() { Value = "44100", Name = "44100 Hz" },
        new() { Value = "48000", Name = "48000 Hz" },
        new() { Value = "96000", Name = "96000 Hz" }
    };

    [ObservableProperty]
    public partial string SelectedCodec { get; set; } = "copy";

    [ObservableProperty]
    public partial string SelectedBitrate { get; set; } = "128";

    [ObservableProperty]
    public partial string SelectedChannels { get; set; } = "0";

    [ObservableProperty]
    public partial string SelectedSampleRate { get; set; } = "0";

    /// <summary>输出文件夹。留空则输出到源文件同目录（当前路径）。</summary>
    [ObservableProperty]
    public partial string OutputDir { get; set; } = string.Empty;

    /// <summary>目标格式摘要，供队列每行展示当前生效的转码参数。</summary>
    public string TargetSummary
    {
        get
        {
            var codec = CodecOptions.FirstOrDefault(o => o.Value == SelectedCodec)?.Name ?? SelectedCodec;
            var parts = new List<string> { codec };
            if (SelectedBitrate != "0" && !AudioPreset.IgnoresBitrate(SelectedCodec))
            {
                parts.Add(SelectedBitrate + " kbps");
            }
            var ch = ChannelOptions.FirstOrDefault(o => o.Value == SelectedChannels)?.Name;
            if (SelectedChannels != "0" && ch is not null) parts.Add(ch);
            if (SelectedSampleRate != "0") parts.Add(SelectedSampleRate + " Hz");
            return string.Join(" · ", parts);
        }
    }

    partial void OnSelectedCodecChanged(string value)
    {
        RefreshAvailableChannels();
        OnPropertyChanged(nameof(TargetSummary));
    }

    /// <summary>
    /// 【A3 修复】按当前编码器收敛可选声道：mp3/wma/mp2 只到立体声、ac3/eac3 到 5.1、
    /// copy 仅「自动」。若先前选中的档位超出新上限，自动回退到「自动」，避免界面
    /// 保留一个必然转码失败的选项（参考视频页 RaiseVisibility 的自适应模式）。
    /// </summary>
    private void RefreshAvailableChannels()
    {
        var max = AudioPreset.MaxChannelsFor(SelectedCodec);
        var allowed = ChannelOptions
            .Where(o => o.Value == "0" || (int.TryParse(o.Value, out var n) && n <= max))
            .ToList();

        AvailableChannels.Clear();
        foreach (var option in allowed)
        {
            AvailableChannels.Add(option);
        }

        if (int.TryParse(SelectedChannels, out var current) && current > max)
        {
            SelectedChannels = "0";
        }
    }

    partial void OnSelectedBitrateChanged(string value) => OnPropertyChanged(nameof(TargetSummary));
    partial void OnSelectedChannelsChanged(string value) => OnPropertyChanged(nameof(TargetSummary));
    partial void OnSelectedSampleRateChanged(string value) => OnPropertyChanged(nameof(TargetSummary));

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "就绪";

    [ObservableProperty]
    public partial EncodeProgress Progress { get; set; } = new();

    private string FfmpegPath => _config.Load().ResolvedFfmpegPath;

    /// <summary>添加文件到队列（去重）。</summary>
    [RelayCommand]
    private void AddFiles(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            // 【M10 修复】Windows 路径大小写不敏感，用 == 会把 C:\A\v.mp4 与 c:\a\V.MP4
            // 当成两个文件入队（两次编码互覆）。与 OutputNaming.IsSamePath /
            // VideoViewModel 的集合比较统一到 OrdinalIgnoreCase。
            if (Queue.Any(i => string.Equals(i.InputPath, p, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            Queue.Add(new EncodeItem { InputPath = p, StatusText = "等待中" });
        }

        if (Queue.Count > 0 && StatusText == "就绪")
        {
            StatusText = $"已加入 {Queue.Count} 个文件";
        }
    }

    [RelayCommand]
    private void RemoveItem(EncodeItem? item)
    {
        if (item is not null)
        {
            Queue.Remove(item);
        }
    }

    [RelayCommand]
    private void ClearQueue()
    {
        if (!IsBusy)
        {
            Queue.Clear();
            StatusText = "就绪";
        }
    }

    /// <summary>开始批量音频转码。</summary>
    [RelayCommand]
    private async Task StartAsync()
    {
        if (Queue.Count == 0 || IsBusy)
        {
            return;
        }

        // 【M5 修复】输出目录校验：OutputDir 来自配置，可能指向已失效的位置
        // （拔掉的移动硬盘、被删掉的目录），此前直接透传给 ffmpeg → 整批静默失败。
        var outputDir = OutputPathHelper.EnsureOutputDir(OutputDir, Queue.FirstOrDefault()?.InputPath);
        if (outputDir is null)
        {
            StatusText = "输出目录无效且无法回退到源文件目录，请重新选择输出文件夹";
            return;
        }

        var preset = new AudioPreset
        {
            Codec = SelectedCodec,
            BitrateKbps = int.TryParse(SelectedBitrate, out var b) ? b : 0,
            Channels = int.TryParse(SelectedChannels, out var c) ? c : 0,
            SampleRate = int.TryParse(SelectedSampleRate, out var r) ? r : 0
        };

        IsBusy = true;
        _cts = new CancellationTokenSource();
        ProcessLifetimeGuard.RegisterTask(_cts);
        StatusText = "开始转码…";

        // 【C6 修复】同视频页：取消是用户主动行为而非失败，置标志让 finally 保留「已取消」；
        // current 供异常路径标记失败项。
        var cancelled = false;
        EncodeItem? current = null;

        try
        {
            // 【A2 修复】本批次已分配的输出路径集：不同目录的同名源（A\song.mp3 与
            // B\song.mp3）在「原名」等规则下会生成相同路径，后一次编码带 -y 直接
            // 覆盖前一次产物——静默丢失。与视频页 N3 修复保持同一做法。
            var assignedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in Queue.ToList())
            {
                if (_cts.IsCancellationRequested)
                {
                    break;
                }

                item.IsEncoding = true;
                item.IsDone = false;
                item.HasError = false;
                item.StatusText = "转码中";
                item.Percent = 0;
                current = item;

                // copy 沿用源后缀；重编码目标统一从 AudioPreset 取，避免两处映射漂移。
                var ext = AudioPreset.ExtensionFor(preset.Codec) ?? Path.GetExtension(item.InputPath);
                var candidate = OutputNaming.BuildOutputPath(NamingRule, item.InputPath, outputDir,
                    new OutputNamingContext(item.InputPath, "audio", preset.Codec, string.Empty, ext));
                var outPath = OutputNaming.DedupeBatch(candidate, assignedOutputs);

                var prog = new Progress<EncodeProgress>(p =>
                {
                    App.RunOnUiThread(() =>
                    {
                        Progress.Percent = p.Percent;
                        Progress.Speed = p.Speed;
                        Progress.Fps = p.Fps;
                        Progress.BitrateKbps = p.BitrateKbps;
                        Progress.Processed = p.Processed;
                        Progress.Remaining = p.Remaining;
                        Progress.StatusMessage = p.StatusMessage;
                        Progress.IsCompleted = p.IsCompleted;
                        Progress.HasError = p.HasError;
                        Progress.ErrorMessage = p.ErrorMessage;
                        Progress.CurrentFile = p.CurrentFile;
                        item.Percent = p.Percent;
                        item.StatusText = p.StatusMessage;
                    });
                });

                bool ok;
                try
                {
                    ok = await _ffmpeg.TranscodeAudioAsync(FfmpegPath, item.InputPath, outPath, preset, prog, _cts.Token);
                }
                finally
                {
                    // 【C6 修复】异常/取消路径同样复位当前项；取消时标记「已取消」。
                    // 此前音频页缺 await 后的取消判断（视频页 L693 起就有），
                    // 正常取消被当成失败：HasError=true /「失败」。
                    item.IsEncoding = false;
                    if (_cts.IsCancellationRequested)
                    {
                        item.StatusText = "已取消";
                    }
                }

                if (_cts.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                item.IsDone = ok;
                item.HasError = !ok;
                item.Percent = ok ? 100 : item.Percent;
                item.StatusText = ok ? "完成" : "失败";
                if (ok)
                {
                    LastOutputPath = outPath;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 【C6 修复】同视频页：取消不是错误，置标志保留「已取消」
            cancelled = true;
            StatusText = "已取消";
        }
        catch (Exception ex)
        {
            App.LogCrash(ex, "AudioViewModel.StartAsync");
            StatusText = $"出错：{ex.Message}";

            // 【C6 修复】异常中断的当前项标记失败，避免队列里留下「转码中」残影
            if (current is not null)
            {
                current.HasError = true;
                current.StatusText = "失败";
            }
        }
        finally
        {
            IsBusy = false;
            if (_cts is not null) { ProcessLifetimeGuard.UnregisterTask(_cts); }
            _cts?.Dispose();
            _cts = null;
            // 【v1.4.1 / B3 修复 · 音频页补齐】出错时必须保留 catch 里写入的具体原因。
            // 视频页当年就修过这个：finally 无条件覆盖成「全部完成 / 转码结束」，
            // 用户点开只能看到「失败」却永远看不到为什么失败。音频页原样漏了，这里照抄视频页的写法。
            // 【C6 修复】「已取消」同理：取消是用户主动行为，不能被成功态文案覆盖。
            if (!cancelled && !Queue.Any(i => i.HasError))
            {
                var allDone = Queue.All(i => i.IsDone);
                StatusText = allDone ? "全部完成" : "转码结束";

                // 【通知】批量全部成功完成时弹出系统通知（应用最小化 / 后台也能看到）。
                if (allDone && Queue.Count > 0)
                {
                    _ = NotificationService.ShowTaskCompletedAsync(
                        "音频转码完成", $"已处理 {Queue.Count} 个文件，全部成功。")
                        .ContinueWith(t =>
                        {
                            if (t.Status == TaskStatus.RanToCompletion &&
                                t.Result != NotificationSendResult.Submitted)
                            {
                                App.LogInfo($"音频完成通知未提交：{t.Result}");
                            }
                        }, TaskScheduler.Default);
                }
            }
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>通过文件夹选择器设定输出文件夹。</summary>
    [RelayCommand]
    private async Task BrowseOutputAsync()
    {
        var dir = await PickerHelper.PickFolderAsync();
        if (dir is not null)
        {
            OutputDir = dir;
        }
    }

    /// <summary>最近一次成功产出的文件，供「打开输出文件夹」定位使用。</summary>
    [ObservableProperty]
    public partial string LastOutputPath { get; set; } = string.Empty;

    /// <summary>在文件管理器中定位输出文件；无产出记录时打开输出目录。</summary>
    [RelayCommand]
    private void OpenOutputFolder() =>
        ShellHelper.OpenOutputLocation(LastOutputPath, OutputDir, Queue.FirstOrDefault()?.InputPath);
}
