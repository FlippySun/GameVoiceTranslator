using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Aliyun;
using GVT.Core.Audio;
using GVT.Core.Config;
using GVT.Core.Language;
using GVT.Core.Maintenance;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>“个人音色”的步骤。</summary>
public enum CloneStep { Intro, Recording, Review, Creating, Done }

/// <summary>“个人音色”板块里的一个版本（单选项）。</summary>
public sealed record CloneOption(VoiceInfo Voice, bool IsSelected)
{
    public string Name => T(Voice.Version);
    public string Description => Voice.DisplayDescription;
}

/// <summary>
/// 个人音色（声音复刻，试验功能）：说明并同意 → 用麦克风分段录音（约 30 秒）→ 检查录音 → 上传生成音色、等平台审核 → 试听、和系统音色对比。
/// 最多留两个录音：旧方式录的（经典版，不会被自动删掉）和分段录的（高保真版，重录时替换）。高保真版另有一个母语发音版。
/// 这些版本当作一项：音色列表里只有一张卡片，版本在下方单选，删除是全部删掉。
/// 录音只上传到阿里云百炼生成音色，本机不保存；生成后本机只记音色 ID。见 docs/research/voice-clone.md。
/// </summary>
public sealed partial class CloneViewModel : PageViewModel
{
    private readonly VoiceViewModel _voice;
    private readonly MicRecorder _recorder = new();
    private readonly DispatcherTimer _meter;
    private readonly List<float[]> _segments = new();
    private int _rate;
    private int _card;
    /// <summary>已经有个人音色，正在重录（这时不要自动跳回“已生成”）。</summary>
    private bool _again;
    private CancellationTokenSource? _creating;

    /// <summary>
    /// 分段录音的提示句。要的是聊天时的语气，不是念稿（docs/research/voice-clone.md 第 11 节）。
    /// 空字符串 = 让用户用自己的话说。平台最多用 30 秒，几段加起来按这个长度写。
    /// </summary>
    internal static string[] CardsFor(string language) => language switch
    {
        Lang.En =>
        [
            "Hey, where are you guys? I just landed and it looks pretty empty around here, so I'll loot first.",
            "",
            "No worries, that one was on me. I'll stick closer next time.",
            "How about we go left? The right side is way too open, we'd get picked off.",
            "Dude, check this out. This game we got so lucky, great stuff right from the start!",
        ],
        Lang.Ja =>
        [
            "ねえ、みんな今どこ？こっちは降りたばかりで、周りに人はいなさそうだから、先に漁るね。",
            "",
            "大丈夫大丈夫、今のは自分のミスだから、次はもっと近くについていくよ。",
            "左から行かない？右は開けすぎてて、行ったら狙われそうだし。",
            "ちょっとこれ見てよ、今回めちゃくちゃ運いいじゃん、開始早々いいもの拾えた！",
        ],
        Lang.Ko =>
        [
            "야, 너희 어디야? 난 방금 내렸는데 주변에 사람 없는 것 같으니까 먼저 파밍할게.",
            "",
            "괜찮아 괜찮아, 방금 건 내 실수였어. 다음엔 더 붙어서 갈게.",
            "우리 왼쪽으로 갈까? 오른쪽은 너무 뚫려 있어서 가면 저격당하기 쉬워.",
            "야, 이거 봐. 이번 판 운 진짜 좋다, 시작하자마자 좋은 거 먹었어!",
        ],
        Lang.Ru =>
        [
            "Эй, вы где? Я только приземлился, вокруг вроде никого, так что сначала полутаюсь.",
            "",
            "Да ничего страшного, это я сам ошибся. В следующий раз буду держаться ближе.",
            "Может, пойдём налево? Справа всё слишком открыто, нас там просто снимут.",
            "Чувак, ты только посмотри. Вот это нам повезло, такой лут с самого начала!",
        ],
        _ =>
        [
            "哎，你们到哪了？我这边刚落地，周围好像没什么人，先搜一圈再说。",
            "",
            "没事没事，刚才那波是我的问题，下次我跟紧一点。",
            "要不咱们走左边吧？右边太空了，过去容易被人架。",
            "兄弟你看这个，这把运气也太好了吧，开局就摸到好东西了！",
        ],
    };

    /// <summary>录音时照读的句子，用我平时说的语言。</summary>
    private string[] Cards => CardsFor(S.Config.Languages.Speak);
    /// <summary>单段最长秒数。</summary>
    private const double MaxCardSeconds = 30;

    public CloneViewModel(AppServices services, VoiceViewModel voice) : base(services)
    {
        _voice = voice;
        _meter = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => OnMeterTick(), System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher);
        _recorder.AutoStopped += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { if (Step == CloneStep.Recording) NextCard(); });
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIntro), nameof(IsRecording), nameof(IsReview), nameof(IsCreating), nameof(IsDone), nameof(CanBack))]
    private CloneStep _step;

    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(StartRecordingCommand))] private bool _consent;
    /// <summary>音量条（0..1）。</summary>
    [ObservableProperty] private double _level;
    [ObservableProperty] private string _recordText = "";
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private string _problemsText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _cardWarning = "";
    [ObservableProperty] private bool _sampleOk;
    /// <summary>高音质模型：用 qwen-audio-3.1-tts-plus 生成（更像、每句慢约 0.2 秒）；关掉用 flash。</summary>
    [ObservableProperty] private bool _preferSimilar = true;
    private VoiceSampleReport? _report;

    /// <summary>录音很干净时不让平台降噪（官方建议：安静环境关掉最能还原音色），噪声大时才开。</summary>
    internal const double PreprocessBelowSnrDb = 30;

    public bool IsIntro => Step == CloneStep.Intro;
    public bool IsRecording => Step == CloneStep.Recording;
    public bool IsReview => Step == CloneStep.Review;
    public bool IsCreating => Step == CloneStep.Creating;
    public bool IsDone => Step == CloneStep.Done;
    public bool CanBack => IsIntro && HasMine;

    public string CardNumberText => T("第 {0} / {1} 段", Math.Min(_card + 1, Cards.Length), Cards.Length);
    public bool IsFreeCard => _card < Cards.Length && Cards[_card].Length == 0;
    public string CardText => IsFreeCard ? T("这段不用照读：用自己的话说几句（5 秒以上），比如今天打得怎么样、等下想去哪。") : Cards[Math.Min(_card, Cards.Length - 1)];
    public string NextText => _card >= Cards.Length - 1 ? T("录完了") : T("说完了，下一段");
    public bool CanRedoPrevious => _card > 0;
    public string IntroText => T("· 仅可录制本人声音，请勿冒充他人\n· 录音会上传到阿里云百炼生成音色，本机不保存\n· 合成的外语会带一些你的口音")
        + (NewClone != null ? "\n" + T("· 生成成功后会替换现在的高保真版和母语发音版。") : HasMine ? "\n" + T("· 经典版会保留，新录的另算一个版本。") : "");
    public string RecordingTip => T("像和朋友开黑一样自然地说，意思相同即可：");

    /// <summary>复刻音色，高保真版在前（要换用另一版时先选它）。</summary>
    private IEnumerable<CustomVoiceConfig> Clones => S.Config.CustomVoices.Where(v => v.IsClone).OrderByDescending(v => v.SampleVersion >= 2);
    /// <summary>分段录的那个（高保真版）。</summary>
    private CustomVoiceConfig? NewClone => Clones.FirstOrDefault(v => v.SampleVersion >= 2);
    public bool HasMine => Clones.Any();
    public IReadOnlyList<CloneOption> Options { get; private set; } = Array.Empty<CloneOption>();
    public string UseHint => VoiceCatalog.Find(S.Config.Send.VoiceFor(S.Config.Languages.Send))?.IsClone == true
        ? T("点选版本后立即生效，点 ▶ 试听。")
        : T("队友现在听到的是其他声音，点选一个版本即可改用个人音色。");
    public string RecordAgainText => NewClone == null ? T("录制高保真版") : T("重新录制");
    public string MineHint => NewClone is { } n
        ? IsPlus(n) ? "" : T("启用高音质模型后重新录制，还原度会更高")
        : HasMine ? T("录制高保真版后，长句会更像你。经典版会保留。") : "";

    /// <summary>删掉就找不回来了：第一下只把按钮变成确认，再点一下才删。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteText))]
    private bool _confirmingDelete;
    public string DeleteText => ConfirmingDelete ? T("确认删除全部版本？") : T("删除");

    private static bool IsPlus(CustomVoiceConfig m) => string.Equals(m.Model, VoiceCatalog.QwenAudioPlus, StringComparison.OrdinalIgnoreCase);

    public void Refresh()
    {
        var language = S.Config.Languages.Send;
        var chosen = VoiceCatalog.SendCards(S.Config.Send, language).FirstOrDefault(v => v.IsClone)?.Id;
        // “母语发音版”只对英文有用
        Options = VoiceCatalog.Custom.Where(v => v.IsClone && (language == Lang.En || !VoiceCatalog.IsNativeOption(v.Id)))
            .Select(v => new CloneOption(v, v.Id == chosen)).ToList();
        ConfirmingDelete = false;
        OnPropertyChanged(nameof(Options));
        OnPropertyChanged(nameof(UseHint));
        OnPropertyChanged(nameof(DeleteText));
        OnPropertyChanged(nameof(HasMine));
        OnPropertyChanged(nameof(IntroText));
        OnPropertyChanged(nameof(RecordAgainText));
        OnPropertyChanged(nameof(MineHint));
        OnPropertyChanged(nameof(CanBack));
        if (HasMine && Step == CloneStep.Intro && !_again) Step = CloneStep.Done;
    }

    public override void RefreshLanguage()
    {
        OnPropertyChanged(nameof(RecordingTip));
        NotifyCard();
        Refresh();
    }

    // ---------- 录音 ----------

    private bool CanStartRecording() => Consent;

    [RelayCommand(CanExecute = nameof(CanStartRecording))]
    private void StartRecording()
    {
        _segments.Clear();
        _card = 0;
        CardWarning = "";
        RecordCard();
    }

    private void RecordCard()
    {
        try
        {
            _recorder.Start(S.Config.Send.MicDevice, MaxCardSeconds);
        }
        catch (Exception ex) { S.Shell.Toast(T("无法打开麦克风：") + ex.Message); LeaveRecording(); return; }
        Step = CloneStep.Recording;
        NotifyCard();
        RecordText = T("正在录音 {0} 秒", "0");
        _meter.Start();
    }

    private void NotifyCard()
    {
        OnPropertyChanged(nameof(CardNumberText));
        OnPropertyChanged(nameof(CardText));
        OnPropertyChanged(nameof(NextText));
        OnPropertyChanged(nameof(IsFreeCard));
        OnPropertyChanged(nameof(CanRedoPrevious));
    }

    private void OnMeterTick()
    {
        Level = Math.Clamp((_recorder.LevelDb + 60) / 60.0, 0, 1);
        RecordText = T("正在录音 {0} 秒", _recorder.Seconds.ToString("0"));
    }

    private float[] StopRecorder()
    {
        _meter.Stop();
        _rate = _recorder.SampleRate;
        var samples = _recorder.Stop();
        Level = 0;
        return samples;
    }

    /// <summary>这一段说完了：有问题就同一段重录，没问题录下一段。</summary>
    [RelayCommand]
    private void NextCard()
    {
        var samples = StopRecorder();
        if (VoiceSample.SegmentProblem(samples, Math.Max(_rate, 1)) is { } problem)
        {
            CardWarning = problem;
            RecordCard();
            return;
        }
        CardWarning = "";
        _segments.Add(samples);
        _card++;
        if (_card < Cards.Length) { RecordCard(); return; }

        var r = VoiceSample.AnalyzeSegments(_segments, Math.Max(_rate, 1));
        _report = r;
        ReportText = T("录了 {0} 秒，有效说话 {1} 秒，最长停顿 {2} 秒", r.TotalSeconds.ToString("0.0"), r.SpeechSeconds.ToString("0.0"), r.LongestPauseSeconds.ToString("0.0"));
        ProblemsText = string.Join("\n", r.Problems);
        SampleOk = r.Ok;
        Step = CloneStep.Review;
    }

    [RelayCommand]
    private void RedoPrevious()
    {
        if (_card == 0) return;
        StopRecorder();
        _segments.RemoveAt(_segments.Count - 1);
        _card--;
        CardWarning = "";
        RecordCard();
    }

    [RelayCommand]
    private void CancelRecording()
    {
        StopRecorder();
        LeaveRecording();
    }

    /// <summary>放弃这次录音：有个人音色就回到它，没有就回到说明页。</summary>
    private void LeaveRecording()
    {
        ClearSample();
        _again = false;
        Step = HasMine ? CloneStep.Done : CloneStep.Intro;
    }

    private void ClearSample()
    {
        _segments.Clear();
        ProblemsText = ReportText = StatusText = CardWarning = "";
    }

    [RelayCommand]
    private void Rerecord()
    {
        ClearSample();
        Step = CloneStep.Intro;
    }

    [RelayCommand]
    private void Back() => LeaveRecording();

    /// <summary>截图检查用（--shot）：不开麦克风，直接摆出录音中、检查录音两个状态。</summary>
    internal void ShowDemo(CloneStep step)
    {
        _card = 1;
        CardWarning = step == CloneStep.Recording ? T("这段几乎没录到声音，请再说一次") : "";
        RecordText = T("正在录音 {0} 秒", "3");
        ReportText = T("录了 {0} 秒，有效说话 {1} 秒，最长停顿 {2} 秒", "28.4", "23.1", "0.8");
        ProblemsText = "";
        SampleOk = true;
        NotifyCard();
        Step = step;
    }

    // ---------- 生成 ----------

    [RelayCommand]
    private async Task Create()
    {
        var key = SecretStore.GetApiKey();
        if (key == null) { S.Shell.Toast(T("请先保存 API Key")); return; }
        if (_segments.Count == 0) return;
        Step = CloneStep.Creating;
        StatusText = T("正在上传录音…");
        _creating = new CancellationTokenSource();
        var ct = _creating.Token;
        var custom = new VoiceCustomization(S.Config.DashScope, key);
        string? created = null;
        try
        {
            var wav = VoiceSample.ToUploadWav(VoiceSample.Join(_segments, _rate), _rate);
            _segments.Clear(); // 录音不在本机留存
            var model = PreferSimilar ? VoiceCatalog.QwenAudioPlus : VoiceCatalog.QwenAudio;
            bool preprocess = _report is not { } rep || rep.SnrDb < PreprocessBelowSnrDb;
            var r = await custom.CloneAsync(wav, "me" + Guid.NewGuid().ToString("N")[..6], model, ct, sampleLanguage: S.Config.Languages.Speak, preprocess: preprocess);
            created = r.VoiceId;
            StatusText = T("平台审核中，通常不到一分钟…");
            if (!await custom.WaitReadyAsync(created, TimeSpan.FromMinutes(3), ct))
            {
                StatusText = T("审核没通过，请换一段录音再试（只能录你本人的声音）");
                Step = CloneStep.Review;
                SampleOk = false;
                ProblemsText = StatusText;
                return;
            }
            var id = created;
            created = null; // 审核过了，归用户了
            await AdoptMineAsync(custom, id, model);
        }
        catch (OperationCanceledException) { LeaveRecording(); }
        catch (Exception ex)
        {
            S.Shell.Toast(T("生成失败：") + ex.Message);
            LeaveRecording();
        }
        finally
        {
            // 没用上的音色（审核没过、取消、出错）从账号里删掉
            if (created != null) await TryDeleteAsync(custom, created);
        }
    }

    /// <summary>新录的生效并选中；替换掉之前分段录的那个。旧方式录的那个留着。</summary>
    private async Task AdoptMineAsync(VoiceCustomization custom, string id, string model)
    {
        var replaced = Clones.Where(v => v.SampleVersion >= 2).ToList();
        var fallback = Clones.FirstOrDefault()?.FallbackVoice
            ?? (VoiceCatalog.Find(S.Config.Send.Voice)?.IsClone == true ? "" : S.Config.Send.Voice);
        // 原来用的是母语发音版，重录后接着用母语发音版
        bool native = VoiceCatalog.IsNativeOption(S.Config.Send.Voice) && replaced.Any(v => v.Id == VoiceCatalog.PlatformId(S.Config.Send.Voice));
        var mine = new CustomVoiceConfig
        {
            Id = id, Model = model, Name = T("个人音色"), Description = T("用你的录音复刻"),
            Language = "en", Kind = "clone", SampleLanguage = S.Config.Languages.Speak, CreatedAt = DateTime.Now,
            ConsentAt = DateTime.Now, ConsentAppVersion = UpdateChecker.CurrentVersion.ToString(3),
            FallbackVoice = fallback, SampleVersion = 2,
        };
        foreach (var old in replaced) S.Config.CustomVoices.Remove(old);
        S.Config.CustomVoices.Insert(0, mine);
        _again = false;
        Step = CloneStep.Done;
        // 各个语言里选着旧版本的，都换成新录的
        var send = S.Config.Send;
        var replacedIds = replaced.Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Swap(string voice) => replacedIds.Contains(VoiceCatalog.PlatformId(voice)) ? id + (VoiceCatalog.IsNativeOption(voice) ? VoiceCatalog.NativeSuffix : "") : voice;
        send.Voice = Swap(send.Voice);
        foreach (var language in send.LanguageVoices.Keys.ToList()) send.LanguageVoices[language] = Swap(send.LanguageVoices[language]);
        _voice.UseCustomVoice(native && _voice.SendLanguage == Lang.En ? id + VoiceCatalog.NativeSuffix : id);
        S.Shell.Toast(T("个人音色已生成并设为队友听到的声音，正在试听"));
        // 新的已经生效，再删被替换的
        foreach (var old in replaced) await TryDeleteAsync(custom, old.Id);
        await _voice.PlayAsync(_voice.SendTts(S.Config.Send.VoiceFor(S.Config.Languages.Send)), VoicePreview.SampleFor(S.Config.Languages.Send));
    }

    private static async Task TryDeleteAsync(VoiceCustomization custom, string voiceId)
    {
        try { await custom.DeleteAsync(voiceId, CancellationToken.None); }
        catch (Exception ex) { Log.Warn($"删除音色 {voiceId} 失败：{ex.Message}"); }
    }

    [RelayCommand]
    private void CancelCreate() => _creating?.Cancel();

    // ---------- 选版本、试听、管理 ----------

    [RelayCommand]
    private void Select(CloneOption option) => _voice.UseCustomVoice(option.Voice.Id);

    [RelayCommand]
    private Task PreviewVersion(CloneOption option) => _voice.PreviewCommand.ExecuteAsync(option.Voice);

    [RelayCommand]
    private Task CompareSystem() => _voice.PlayAsync(_voice.SendTts("Ryan"), VoicePreview.SampleFor(S.Config.Languages.Send));

    [RelayCommand]
    private void RecordAgain()
    {
        _again = true;
        Consent = false;
        ClearSample();
        Step = CloneStep.Intro;
    }

    private async Task<bool> DeleteOnPlatformAsync(string voiceId)
    {
        var key = SecretStore.GetApiKey();
        try
        {
            if (key != null) await new VoiceCustomization(S.Config.DashScope, key).DeleteAsync(voiceId, CancellationToken.None);
        }
        catch (DashScopeException ex) when (VoiceCustomization.LooksNotFound(ex.Message)) { }
        catch (Exception ex) { S.Shell.Toast(T("删除失败：") + ex.Message); return false; }
        return true;
    }

    /// <summary>几个版本当作一项，一起删掉。某个删失败就停下，剩下的保留。</summary>
    [RelayCommand]
    private async Task Delete()
    {
        if (!ConfirmingDelete) { ConfirmingDelete = true; return; }
        ConfirmingDelete = false;
        foreach (var voice in Clones.ToList())
        {
            if (!await DeleteOnPlatformAsync(voice.Id)) return;
            Remove(voice);
        }
        S.Shell.Toast(T("已删除个人音色（平台上的音色也一起删了）"));
    }

    /// <summary>从配置里去掉；正在用它的话换到剩下的个人音色版本，没有就换回原来的系统音色。</summary>
    private void Remove(CustomVoiceConfig voice)
    {
        S.Config.CustomVoices.Remove(voice);
        if (!HasMine)
        {
            Consent = false;
            _again = false;
            Step = CloneStep.Intro;
        }
        _voice.RemovedCustomVoice(voice.Id, Clones.FirstOrDefault()?.Id ?? voice.FallbackVoice);
    }

    /// <summary>
    /// 启动时检查：正在用的个人音色在平台上还在不在（平台可能下线长期不用的音色）。不在了就换掉并提示。
    /// </summary>
    public async Task CheckMineAsync()
    {
        var current = VoiceCatalog.PlatformId(S.Config.Send.VoiceFor(S.Config.Languages.Send));
        if (Clones.FirstOrDefault(v => v.Id == current) is not { } mine) return;
        var key = SecretStore.GetApiKey();
        if (key == null) return;
        bool gone;
        try { gone = await IsGoneAsync(new VoiceCustomization(S.Config.DashScope, key), mine.Id); }
        catch { return; } // 网络问题不算音色坏了
        if (!gone) return;
        Remove(mine);
        S.Shell.Toast(T("个人音色已失效，已切换为 {0}。可在“声音”页重新录制", VoiceCatalog.Find(S.Config.Send.VoiceFor(S.Config.Languages.Send))?.DisplayName ?? S.Config.Send.VoiceFor(S.Config.Languages.Send)));
    }

    private static async Task<bool> IsGoneAsync(VoiceCustomization custom, string voiceId)
    {
        var status = await custom.QueryAsync(voiceId, CancellationToken.None);
        return status == null || status.Equals("UNDEPLOYED", StringComparison.OrdinalIgnoreCase);
    }
}
