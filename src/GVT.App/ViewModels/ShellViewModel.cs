using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace GVT.App.ViewModels;

// 主窗口外壳的状态：导航、轻提示、提示卡、更新横幅和几个弹窗。
// 这些只放数据；什么时候显示、按钮做什么，在 MainWindow 的各个部分类里。

public sealed partial class ShellViewModel : ObservableObject
{
    [ObservableProperty] private string _page = "home";
    [ObservableProperty] private bool _maximized;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string _sideStatus = "";
    /// <summary>界面风格：glass（通透玻璃）/ aurora（深空流光）/ minimal（极简精密）。</summary>
    [ObservableProperty] private string _uiStyle = "glass";
    /// <summary>dark / light。</summary>
    [ObservableProperty] private string _uiMode = "dark";
    [ObservableProperty] private string _language = "zh";
    [ObservableProperty] private string _version = "";
    /// <summary>截图检查时不放启动动画。</summary>
    [ObservableProperty] private bool _skipIntro;

    [ObservableProperty] private string _toastText = "";
    /// <summary>每弹一次加一：同样的文字连续两次也能看出是新的一条。</summary>
    [ObservableProperty] private int _toastId;

    public NoticeViewModel Notice { get; } = new();
    public UpdateViewModel Update { get; } = new();
    public CloseViewModel Close { get; } = new();
    public BudgetViewModel Budget { get; } = new();
    public HistoryViewModel History { get; } = new();
    public FeedbackDialogViewModel Feedback { get; } = new();
    public SpeakerViewModel Speaker { get; } = new();
}

/// <summary>右下角的提示卡。</summary>
public sealed partial class NoticeViewModel : ObservableObject
{
    [ObservableProperty] private bool _isOpen;
    /// <summary>danger / warn / ok。</summary>
    [ObservableProperty] private string _kind = "ok";
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _sub = "";
    [ObservableProperty] private IReadOnlyList<NoticeRow> _rows = [];
    public ICommand? CloseCommand { get; set; }
}

public sealed partial class UpdateViewModel : ObservableObject
{
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private bool _notesOpen;
    /// <summary>下载进度 0–1；-1 = 不显示进度条。</summary>
    [ObservableProperty] private double _progress = -1;
    [ObservableProperty] private string _goText = "";
    [ObservableProperty] private bool _showGo;
    [ObservableProperty] private bool _goEnabled;
    [ObservableProperty] private bool _showSkip;
    [ObservableProperty] private bool _showLater;
    [ObservableProperty] private string _laterText = "";
    [ObservableProperty] private bool _showPage;

    public ICommand? NotesCommand { get; set; }
    public ICommand? SkipCommand { get; set; }
    public ICommand? LaterCommand { get; set; }
    public ICommand? PageCommand { get; set; }
    public ICommand? GoCommand { get; set; }
}

/// <summary>点关闭按钮时的询问。</summary>
public sealed partial class CloseViewModel : ObservableObject
{
    [ObservableProperty] private bool _isOpen;
    /// <summary>true = 彻底退出，false = 最小化到托盘。</summary>
    [ObservableProperty] private bool _exit;
    [ObservableProperty] private bool _remember;
    public ICommand? ConfirmCommand { get; set; }
    public ICommand? CancelCommand { get; set; }
}

/// <summary>左下角的花费和上限。</summary>
public sealed partial class BudgetViewModel : ObservableObject
{
    [ObservableProperty] private string _cost = "";
    [ObservableProperty] private string _limitText = "";
    [ObservableProperty] private string _session = "—";
    [ObservableProperty] private string _today = "";
    [ObservableProperty] private string _month = "";
    [ObservableProperty] private string _detail = "";
    /// <summary>本局花费 ÷ 上限（0–1）；没有上限为 0。</summary>
    [ObservableProperty] private double _used;
    [ObservableProperty] private double _value;
    public IReadOnlyList<double> Presets { get; } = [2, 5, 10, 20, 0];
    public ICommand? BillingCommand { get; set; }
}

public sealed class HistoryItem
{
    public required string Time { get; init; }
    public required string Count { get; init; }
    public required ICommand OpenCommand { get; init; }
    public required ICommand ReviewCommand { get; init; }
}

public sealed partial class HistoryViewModel : ObservableObject
{
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private IReadOnlyList<HistoryItem> _sessions = [];
    public ICommand? CancelCommand { get; set; }
    public ICommand? SampleCommand { get; set; }
}

public sealed partial class FeedbackType(string tag) : ObservableObject
{
    /// <summary>记进反馈文件的固定值（中文）。</summary>
    public string Tag { get; } = tag;
    public string Label => GVT.Core.Localization.Loc.T(Tag);
    [ObservableProperty] private bool _checked;
    public void RefreshLanguage() => OnPropertyChanged(nameof(Label));
}

public sealed partial class FeedbackDialogViewModel : ObservableObject
{
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _sourceLine = "";
    [ObservableProperty] private string _translationLine = "";
    [ObservableProperty] private string _statusLine = "";
    [ObservableProperty] private string _expectedSource = "";
    [ObservableProperty] private string _expectedTranslation = "";
    [ObservableProperty] private string _note = "";

    /// <summary>这句能不能改术语（没翻译的句子不能）。</summary>
    [ObservableProperty] private bool _canFixTerm;
    [ObservableProperty] private bool _termOpen;
    [ObservableProperty] private string _termWordLabel = "";
    [ObservableProperty] private string _termTargetLabel = "";
    [ObservableProperty] private string _termWord = "";
    [ObservableProperty] private string _termTarget = "";
    [ObservableProperty] private string _termMisheard = "";
    [ObservableProperty] private bool _termKeep;
    [ObservableProperty] private bool _canKeep;
    [ObservableProperty] private bool _termThisPack = true;
    [ObservableProperty] private string _thisPackText = "";

    [ObservableProperty] private bool _canDelete;
    [ObservableProperty] private string _error = "";

    public ObservableCollection<FeedbackType> Types { get; } = new();
    public ICommand? SaveCommand { get; set; }
    public ICommand? CancelCommand { get; set; }
    public ICommand? DeleteCommand { get; set; }
    /// <summary>术语的原话填完了：已有的术语把现在的译法带出来。</summary>
    public ICommand? LookupCommand { get; set; }
}

public sealed class SpeakerButton
{
    public required string Text { get; init; }
    public required ICommand Command { get; init; }
}

public sealed partial class SpeakerViewModel : ObservableObject
{
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private bool _nameEnabled;
    [ObservableProperty] private IReadOnlyList<SpeakerButton> _moves = [];
    [ObservableProperty] private IReadOnlyList<SpeakerButton> _merges = [];
    [ObservableProperty] private bool _editable;
    [ObservableProperty] private string _note = "";
    public ICommand? RenameCommand { get; set; }
    public ICommand? CloseCommand { get; set; }
}
