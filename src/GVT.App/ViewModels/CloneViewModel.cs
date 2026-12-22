using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Maintenance;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>“用我的声音”的步骤。</summary>
public enum CloneStep { Intro, Recording, Review, Creating, Done }

/// <summary>
/// 用我的声音（声音复刻，试验功能）：说明并同意 → 用麦克风朗读约 20 秒 → 检查录音 → 上传生成音色、等平台审核 → 试听、和系统音色对比。
/// 录音只上传到阿里云百炼生成音色，本机不保存；生成后本机只记音色 ID。见 docs/research/voice-clone.md。
/// </summary>
public sealed partial class CloneViewModel : PageViewModel
{
    private readonly VoiceViewModel _voice;
    private readonly MicRecorder _recorder = new();
    private readonly DispatcherTimer _meter;
    private float[] _samples = Array.Empty<float>();
    private int _rate;
    private CancellationTokenSource? _creating;

    /// <summary>朗读用的短文：完整句子、语速平稳，合计约 20 秒。</summary>
    public const string ReadingText =
        "今天天气不错，我们先去北边的仓库看看，那里物资比较多。路上注意左右两边的楼，有人就先报点，别急着冲。" +
        "等大家都到齐了，再一起往撤离点走。如果遇到别的队伍，能不打就不打，安全把东西带出去最重要。";

    public CloneViewModel(AppServices services, VoiceViewModel voice) : base(services)
    {
        _voice = voice;
        _meter = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => OnMeterTick(), System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher);
        _recorder.AutoStopped += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { if (Step == CloneStep.Recording) FinishRecording(); });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIntro), nameof(IsRecording), nameof(IsReview), nameof(IsCreating), nameof(IsDone))]
    private CloneStep _step;

    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(StartRecordingCommand))] private bool _consent;
    /// <summary>音量条（0..1）。</summary>
    [ObservableProperty] private double _level;
    [ObservableProperty] private string _recordText = "";
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private string _problemsText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _sampleOk;
    /// <summary>更像我：用 qwen-audio-3.1-tts-plus 生成（更像、每句慢约 0.2 秒）；关掉用 flash。</summary>
    [ObservableProperty] private bool _preferSimilar = true;
    private VoiceSampleReport? _report;

    /// <summary>录音很干净时不让平台降噪（官方建议：安静环境关掉最能还原音色），噪声大时才开。</summary>
    internal const double PreprocessBelowSnrDb = 30;

    public bool IsIntro => Step == CloneStep.Intro;
    public bool IsRecording => Step == CloneStep.Recording;
    public bool IsReview => Step == CloneStep.Review;
    public bool IsCreating => Step == CloneStep.Creating;
    public bool IsDone => Step == CloneStep.Done;

    /// <summary>已经生成过的“我的声音”（最多一个；重录会保留同一个 ID）。</summary>
    public CustomVoiceConfig? Mine => S.Config.CustomVoices.FirstOrDefault(v => v.IsClone);
    public bool HasMine => Mine != null;
    public string MineText => Mine is { } m
        ? T("已生成 · {0}", m.CreatedAt?.ToString("yyyy-MM-dd") ?? "") + " · " + (IsPlus(m) ? T("更像我") : T("更快"))
        : "";
    /// <summary>1.0.7 之前生成的（flash）：提示重录一次会更像。</summary>
    public string MineHint => Mine is { } m && !IsPlus(m) ? T("重录一次并打开“更像我”，说英文时会明显更像你本人") : "";
    public bool UsingMine => Mine is { } m && S.Config.Send.Voice == m.Id;

    private static bool IsPlus(CustomVoiceConfig m) => string.Equals(m.Model, VoiceCatalog.QwenAudioPlus, StringComparison.OrdinalIgnoreCase);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Mine));
        OnPropertyChanged(nameof(HasMine));
        OnPropertyChanged(nameof(MineText));
        OnPropertyChanged(nameof(MineHint));
        OnPropertyChanged(nameof(UsingMine));
        if (HasMine && Step == CloneStep.Intro) Step = CloneStep.Done;
    }

    public override void RefreshLanguage() => Refresh();

    // ---------- 录音 ----------

    private bool CanStartRecording() => Consent;

    [RelayCommand(CanExecute = nameof(CanStartRecording))]
    private void StartRecording()
    {
        try
        {
            _recorder.Start(S.Config.Send.MicDevice, VoiceSample.MaxSeconds);
        }
        catch (Exception ex) { S.Shell.Toast(T("无法打开麦克风：") + ex.Message); return; }
        Step = CloneStep.Recording;
        RecordText = T("正在录音 {0} 秒", "0");
        _meter.Start();
    }

    private void OnMeterTick()
    {
        Level = Math.Clamp((_recorder.LevelDb + 60) / 60.0, 0, 1);
        RecordText = T("正在录音 {0} 秒", _recorder.Seconds.ToString("0"));
    }

    [RelayCommand]
    private void StopRecording() => FinishRecording();

    private void FinishRecording()
    {
        _meter.Stop();
        _rate = _recorder.SampleRate;
        _samples = _recorder.Stop();
        Level = 0;
        var r = VoiceSample.Analyze(_samples, Math.Max(_rate, 1));
        _report = r;
        ReportText = T("录了 {0} 秒，有效说话 {1} 秒，最长停顿 {2} 秒", r.TotalSeconds.ToString("0.0"), r.SpeechSeconds.ToString("0.0"), r.LongestPauseSeconds.ToString("0.0"));
        ProblemsText = string.Join("\n", r.Problems);
        SampleOk = r.Ok;
        Step = CloneStep.Review;
    }

    [RelayCommand]
    private void Rerecord()
    {
        _samples = Array.Empty<float>();
        ProblemsText = ReportText = StatusText = "";
        Step = CloneStep.Intro;
    }

    // ---------- 生成 ----------

    [RelayCommand]
    private async Task Create()
    {
        var key = SecretStore.GetApiKey();
        if (key == null) { S.Shell.Toast(T("请先保存 API Key")); return; }
        if (_samples.Length == 0) return;
        Step = CloneStep.Creating;
        StatusText = T("正在上传录音…");
        _creating = new CancellationTokenSource();
        var ct = _creating.Token;
        try
        {
            var custom = new VoiceCustomization(S.Config.DashScope, key);
            var wav = VoiceSample.ToUploadWav(_samples, _rate);
            _samples = Array.Empty<float>(); // 录音不在本机留存
            var model = PreferSimilar ? VoiceCatalog.QwenAudioPlus : VoiceCatalog.QwenAudio;
            bool preprocess = _report is not { } rep || rep.SnrDb < PreprocessBelowSnrDb;
            string id;
            var mine = Mine;
            // 同一个模型：换样本、保留 ID；换了模型（音色绑定模型，不能跨模型用）：新建一个，审核通过后删掉旧的
            bool update = mine != null && string.Equals(mine.Model, model, StringComparison.OrdinalIgnoreCase);
            if (update)
            {
                await custom.UpdateAsync(mine!.Id, wav, ct, preprocess);
                id = mine.Id;
            }
            else
            {
                var r = await custom.CloneAsync(wav, "me" + Guid.NewGuid().ToString("N")[..6], model, ct, sampleLanguage: "zh", preprocess: preprocess);
                id = r.VoiceId;
            }
            StatusText = T("平台审核中，通常不到一分钟…");
            bool ok = await custom.WaitReadyAsync(id, TimeSpan.FromMinutes(3), ct);
            if (!ok)
            {
                StatusText = T("审核没通过，请换一段录音再试（只能录你本人的声音）");
                Step = CloneStep.Review;
                SampleOk = false;
                ProblemsText = StatusText;
                return;
            }
            if (!update)
            {
                var fallback = mine?.FallbackVoice ?? (VoiceCatalog.Find(S.Config.Send.Voice)?.IsClone == true ? "" : S.Config.Send.Voice);
                if (mine != null)
                {
                    try { await custom.DeleteAsync(mine.Id, CancellationToken.None); }
                    catch (Exception ex) when (ex is not OperationCanceledException) { GVT.Core.Pipeline.Log.Warn("删除旧的“我的声音”失败：" + ex.Message); }
                    S.Config.CustomVoices.Remove(mine);
                }
                S.Config.CustomVoices.Insert(0, new CustomVoiceConfig
                {
                    Id = id, Model = model, Name = T("我的声音"), Description = T("用你的录音复刻"),
                    Language = "en", Kind = "clone", SampleLanguage = "zh", CreatedAt = DateTime.Now,
                    ConsentAt = DateTime.Now, ConsentAppVersion = UpdateChecker.CurrentVersion.ToString(3),
                    FallbackVoice = fallback,
                });
            }
            else
            {
                mine!.CreatedAt = DateTime.Now;
                mine!.ConsentAt = DateTime.Now;
                mine!.ConsentAppVersion = UpdateChecker.CurrentVersion.ToString(3);
            }
            _voice.UseCustomVoice(id);
            Step = CloneStep.Done;
            Refresh();
            S.Shell.Toast(T("“我的声音”已生成并设为队友听到的声音，正在试听"));
            await PreviewMine();
        }
        catch (OperationCanceledException) { Step = CloneStep.Intro; }
        catch (Exception ex)
        {
            StatusText = T("生成失败：") + ex.Message;
            S.Shell.Toast(StatusText);
            Step = CloneStep.Intro;
        }
    }

    [RelayCommand]
    private void CancelCreate() => _creating?.Cancel();

    // ---------- 试听、管理 ----------

    [RelayCommand]
    private Task PreviewMine() => Mine is { } m ? _voice.PlayAsync(_voice.EnglishTts(m.Id), VoicePreview.EnglishSample) : Task.CompletedTask;

    [RelayCommand]
    private Task CompareSystem() => _voice.PlayAsync(_voice.EnglishTts("Ryan"), VoicePreview.EnglishSample);

    [RelayCommand]
    private void UseMine()
    {
        if (Mine is { } m) { _voice.UseCustomVoice(m.Id); Refresh(); }
    }

    [RelayCommand]
    private void RecordAgain()
    {
        Consent = false;
        Rerecord();
    }

    [RelayCommand]
    private async Task DeleteMine()
    {
        var mine = Mine;
        if (mine == null) return;
        var key = SecretStore.GetApiKey();
        try
        {
            if (key != null) await new VoiceCustomization(S.Config.DashScope, key).DeleteAsync(mine.Id, CancellationToken.None);
        }
        catch (DashScopeException ex) when (VoiceCustomization.LooksNotFound(ex.Message)) { }
        catch (Exception ex) { S.Shell.Toast(T("删除失败：") + ex.Message); return; }
        S.Config.CustomVoices.Remove(mine);
        _voice.RemovedCustomVoice(mine.Id, mine.FallbackVoice);
        Consent = false;
        Step = CloneStep.Intro;
        Refresh();
        S.Shell.Toast(T("已删除“我的声音”（平台上的音色也一起删了）"));
    }

    /// <summary>
    /// 启动时检查：正在用的“我的声音”在平台上还在不在（平台可能下线长期不用的音色）。不在了就换回原来的系统音色并提示。
    /// </summary>
    public async Task CheckMineAsync()
    {
        if (Mine is not { } mine || S.Config.Send.Voice != mine.Id) return;
        var key = SecretStore.GetApiKey();
        if (key == null) return;
        string? status;
        try { status = await new VoiceCustomization(S.Config.DashScope, key).QueryAsync(mine.Id, CancellationToken.None); }
        catch { return; } // 网络问题不算音色坏了
        if (status != null && !status.Equals("UNDEPLOYED", StringComparison.OrdinalIgnoreCase)) return;
        S.Config.CustomVoices.Remove(mine);
        _voice.RemovedCustomVoice(mine.Id, mine.FallbackVoice);
        Refresh();
        S.Shell.Toast(T("“我的声音”在平台上已经不能用了，已换回 {0}，可以在“声音”页重新录", T(VoiceCatalog.Find(S.Config.Send.Voice)?.Name ?? S.Config.Send.Voice)));
    }
}
