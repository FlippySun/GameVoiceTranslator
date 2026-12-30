using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Config;
using GVT.Core.Language;
using GVT.Core.Pipeline;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>术语列表里的一行。</summary>
public sealed class TermRow
{
    public enum RowKind { BuiltIn, Mine, Disabled }

    [WebUi.WebIgnore]
    public required GlossaryEntry Entry { get; init; }
    /// <summary>对应的“我的术语”条目（Mine / Disabled 时有）。</summary>
    [WebUi.WebIgnore]
    public GlossaryEntry? My { get; init; }
    public RowKind Kind { get; init; }
    public bool Overrides { get; init; }

    public string Zh => Entry.KeepOriginal && Entry.Zh == Entry.En ? T("（保留原名）") : Entry.Zh;
    public string En => Entry.En;
    /// <summary>日语、韩语、俄语叫法（有的话）。</summary>
    public string OtherNames => string.Join(" · ", new[] { Lang.Ja, Lang.Ko, Lang.Ru }
        .Select(l => (Short: Lang.Get(l).Short, Name: Entry.NameIn(l), Aliases: Entry.AliasesIn(l)))
        .Where(x => x.Name.Length > 0 || x.Aliases.Count > 0)
        .Select(x => x.Short + " " + string.Join(" / ", new[] { x.Name }.Concat(x.Aliases).Where(n => n.Length > 0))));
    public string ZhExtra => string.Join("、", Entry.ZhAliases.Concat(Entry.Misheard.Where(HasCjk).Select(m => m + T("（听错）"))));
    public string EnExtra => string.Join(", ", Entry.EnAliases.Concat(Entry.Misheard.Where(m => !HasCjk(m)).Select(m => m + T("（听错）"))));
    /// <summary>分类（存的是中文，用来筛选和排序）。</summary>
    public string Category => Entry.Category ?? "";
    public string CategoryText => T(Category);
    public string SourceText => Kind switch
    {
        RowKind.BuiltIn => T("内置"),
        RowKind.Disabled => T("已屏蔽"),
        _ => Overrides ? T("我改过") : T("我的"),
    };
    public Brush SourceBrush => (Brush)Application.Current.FindResource(Kind switch
    {
        RowKind.BuiltIn => "B.Text3",
        RowKind.Disabled => "B.Danger",
        _ => "B.Me",
    });
    public string EditText => Kind == RowKind.BuiltIn ? T("改写") : Kind == RowKind.Mine ? T("编辑") : "";
    public bool CanEdit => Kind != RowKind.Disabled;
    public string RemoveText => Kind switch { RowKind.BuiltIn => T("屏蔽"), RowKind.Mine => T("删除"), _ => T("恢复") };
    public string RemoveTip => Kind switch
    {
        RowKind.BuiltIn => T("不再使用这个内置词"),
        RowKind.Mine => Overrides ? T("删掉我的修改，恢复内置的说法") : T("删掉这个词"),
        _ => T("重新使用这个内置词"),
    };

    private static bool HasCjk(string s) => s.Any(TextUtil.IsCjk);
}

/// <summary>分类下拉框的一项：Key 是存储用的中文分类（空 = 全部），显示翻译后的名字。</summary>
public sealed class CategoryChoice(string key) // 不能用 record：换界面语言后新旧两项“相等”，下拉框就停在旧语言的文字上
{
    public string Key { get; } = key;
    public string Name => ToString();
    public override string ToString() => Key.Length == 0 ? T("全部分类") : T(Key);
}

/// <summary>术语页：选游戏术语包、队友情况、浏览 / 搜索 / 改写术语、导入导出、社区术语包、改进建议。</summary>
public sealed partial class TermsViewModel : PageViewModel
{
    public static readonly string[] Categories = { "报点", "动作", "武器", "配件", "装备", "物品", "任务", "地点", "敌人", "载具", "角色", "技能", "其他" };

    private TermRow? _editingRow;

    public TermsViewModel(AppServices services, Func<IEnumerable<GVT.Core.Feedback.FeedbackRecord>> feedback) : base(services)
    {
        Community = new CommunityPacksViewModel(services, this);
        Suggestions = new SuggestionsViewModel(services, feedback);
        Players = new PlayerNamesViewModel(services);
        Loading = true;
        ReloadPacks();
        SelectedPack = S.Terms.Find(S.Terms.Current.PackId);
        TeammateNote = S.Config.Terms.TeammateNote;
        AutoSwitch = S.Config.Terms.AutoSwitchPack;
        BuildCategoryChoices();
        SelectedCategory = CategoryChoices[0];
        Loading = false;
        S.Terms.Changed += () => Application.Current?.Dispatcher.BeginInvoke(RefreshList);
        RefreshList();
    }

    public CommunityPacksViewModel Community { get; }
    public SuggestionsViewModel Suggestions { get; }
    public PlayerNamesViewModel Players { get; }

    /// <summary>换了术语包（主窗口更新控制台上的术语包名字）。</summary>
    public event Action? ActivePackChanged;

    public ObservableCollection<TermPack> Packs { get; } = new();
    [ObservableProperty] private IReadOnlyList<CategoryChoice> _categoryChoices = Array.Empty<CategoryChoice>();
    [ObservableProperty] private IReadOnlyList<CategoryChoice> _editorCategories = Array.Empty<CategoryChoice>();

    /// <summary>分类下拉框显示的是翻译后的名字：换界面语言时换一份新的列表，选中的分类保持不变。</summary>
    private void BuildCategoryChoices()
    {
        var sel = SelectedCategory?.Key;
        var ed = EdCategory?.Key;
        CategoryChoices = new[] { new CategoryChoice("") }.Concat(Categories.Select(c => new CategoryChoice(c))).ToList();
        EditorCategories = Categories.Select(c => new CategoryChoice(c)).ToList();
        if (sel != null) SelectedCategory = CategoryChoices.First(c => c.Key == sel);
        if (ed != null) EdCategory = EditorCategories.FirstOrDefault(c => c.Key == ed);
    }

    [ObservableProperty] private TermPack? _selectedPack;
    [ObservableProperty] private string _teammateNote = "";
    /// <summary>看到正在玩哪个游戏就换成对应的术语包。</summary>
    [ObservableProperty] private bool _autoSwitch;
    private bool _switchingForGame;
    [ObservableProperty] private CategoryChoice? _selectedCategory;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _mineOnly;
    [ObservableProperty] private IReadOnlyList<TermRow> _rows = Array.Empty<TermRow>();
    [ObservableProperty] private string _countText = "";
    /// <summary>正在翻译（显示“从下一句开始生效”的提示）。</summary>
    [ObservableProperty] private bool _running;

    public string PackDescription => SelectedPack?.Description ?? "";

    public void ReloadPacks()
    {
        var keep = SelectedPack?.Id;
        Packs.Clear();
        foreach (var p in S.Terms.Packs.OrderBy(p => p.BuiltIn ? 0 : 1).ThenBy(p => p.Id == TermStore.DefaultPackId ? 0 : 1).ThenBy(p => p.Name)) Packs.Add(p);
        if (keep != null) SelectedPack = Packs.FirstOrDefault(p => p.Id == keep);
    }

    partial void OnSelectedPackChanged(TermPack? value)
    {
        OnPropertyChanged(nameof(PackDescription));
        if (Loading || value == null || value.Id == S.Terms.Current.PackId) return;
        S.Config.Terms.ActivePack = value.Id;
        S.SaveConfig();
        S.Terms.Activate(value.Id, S.Config.Terms.TeammateNote);
        RefreshList();
        ActivePackChanged?.Invoke();
        S.Shell.Toast(T(_switchingForGame ? "看到你在玩这个游戏，术语包已换成“{0}”" : "已切换到“{0}”", T(value.Name)));
    }

    /// <summary>看到前台是这个包的游戏：换过去，效果和手动选一样，只是提示不同。</summary>
    internal void SwitchForGame(TermPack pack)
    {
        _switchingForGame = true;
        try { SelectedPack = Packs.FirstOrDefault(p => p.Id == pack.Id) ?? SelectedPack; }
        finally { _switchingForGame = false; }
    }

    partial void OnAutoSwitchChanged(bool value)
    {
        if (Loading) return;
        S.Config.Terms.AutoSwitchPack = value;
        S.SaveConfig();
    }

    /// <summary>队友情况：输入框失去焦点时提交（绑定 UpdateSourceTrigger=LostFocus）。</summary>
    partial void OnTeammateNoteChanged(string value)
    {
        if (Loading) return;
        var note = value.Trim();
        if (note == S.Config.Terms.TeammateNote) return;
        S.Config.Terms.TeammateNote = note;
        S.SaveConfig();
        S.Terms.Activate(S.Terms.Current.PackId, note);
        S.Shell.Toast(T("队友情况已保存，从下一句开始生效"));
    }

    partial void OnSelectedCategoryChanged(CategoryChoice? value) => RefreshList();
    partial void OnSearchChanged(string value) => RefreshList();
    partial void OnMineOnlyChanged(bool value) => RefreshList();

    /// <summary>切到术语页时调用。</summary>
    public void OnShown()
    {
        Running = S.Shell.EngineRunning;
        RefreshList();
    }

    // ---------- 列表 ----------

    private List<string> PackChain()
    {
        var ids = new List<string>();
        for (var p = S.Terms.Find(S.Terms.Current.PackId); p != null && !ids.Contains(p.Id) && ids.Count < 8; p = S.Terms.Find(p.Extends)) ids.Insert(0, p.Id);
        return ids;
    }

    internal List<TermRow> BuildRows()
    {
        var g = S.Terms.Current;
        var chain = PackChain();
        var inScope = S.Terms.My.Entries.Where(m => string.IsNullOrWhiteSpace(m.Pack) || chain.Contains(m.Pack!, StringComparer.OrdinalIgnoreCase)).ToList();
        var builtIn = chain.SelectMany(id => S.Terms.Find(id)!.Entries).ToList();

        var rows = new List<TermRow>();
        // 名字在“我和队友”里管理，不混进术语列表
        foreach (var e in g.Entries.Where(e => !PlayerNames.IsPerson(e)))
        {
            var my = inScope.LastOrDefault(m => !m.Disabled && m.SameTerm(e));
            rows.Add(my == null
                ? new TermRow { Entry = e, Kind = TermRow.RowKind.BuiltIn }
                : new TermRow { Entry = e, My = my, Kind = TermRow.RowKind.Mine, Overrides = builtIn.Any(b => b.SameTerm(my)) });
        }
        foreach (var d in inScope.Where(m => m.Disabled))
            rows.Add(new TermRow { Entry = builtIn.LastOrDefault(b => b.SameTerm(d)) ?? d, My = d, Kind = TermRow.RowKind.Disabled });
        return rows;
    }

    public void RefreshList()
    {
        var q = Search.Trim();
        var cat = SelectedCategory?.Key;
        var rows = BuildRows().AsEnumerable();
        if (MineOnly) rows = rows.Where(r => r.Kind != TermRow.RowKind.BuiltIn);
        if (!string.IsNullOrEmpty(cat)) rows = rows.Where(r => r.Category == cat);
        if (q.Length > 0)
            rows = rows.Where(r => new[] { r.Entry.Zh, r.Entry.En, r.ZhExtra, r.EnExtra, r.OtherNames, r.Entry.Note }.Any(s => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        var list = rows.OrderBy(r => r.Kind == TermRow.RowKind.BuiltIn ? 1 : 0).ThenBy(r => Array.IndexOf(Categories, r.Category) is var i && i < 0 ? 99 : i).ToList();
        Rows = list;
        int total = S.Terms.Current.Entries.Count(e => !PlayerNames.IsPerson(e));
        CountText = T("当前生效 {0} 个词 · 我的术语 {1} 条", total, S.Terms.My.Entries.Count(e => !PlayerNames.IsPerson(e))) + (list.Count != total ? " · " + T("显示 {0} 条", list.Count) : "");
    }

    public override void RefreshLanguage()
    {
        // 下拉框里的包名、分类名和行里的文字都是现算的：换新的列表对象让界面重新取
        Loading = true;
        var pack = SelectedPack?.Id;
        Packs.Clear();
        ReloadPacks();
        SelectedPack = Packs.FirstOrDefault(p => p.Id == pack);
        BuildCategoryChoices();
        Loading = false;
        RefreshList();
        OnPropertyChanged(nameof(EditorThisPackText));
        Community.RefreshLanguage();
    }

    // ---------- 编辑 ----------

    [ObservableProperty] private bool _editorOpen;
    [ObservableProperty] private string _editorTitle = "";
    [ObservableProperty] private string _edZh = "";
    [ObservableProperty] private string _edEn = "";
    [ObservableProperty] private string _edZhAliases = "";
    [ObservableProperty] private string _edEnAliases = "";
    [ObservableProperty] private string _edMisheard = "";
    [ObservableProperty] private string _edJa = "";
    [ObservableProperty] private string _edKo = "";
    [ObservableProperty] private string _edJaAliases = "";
    [ObservableProperty] private string _edKoAliases = "";
    [ObservableProperty] private string _edRu = "";
    [ObservableProperty] private string _edRuAliases = "";
    /// <summary>展开日语、韩语、俄语叫法那几行。</summary>
    [ObservableProperty] private bool _edShowOthers;
    [ObservableProperty] private CategoryChoice? _edCategory;
    [ObservableProperty] private bool _edKeep;
    [ObservableProperty] private bool _edHotword;
    [ObservableProperty] private bool _edThisPack;
    [ObservableProperty] private string _editorError = "";

    public string EditorThisPackText => T("只在“{0}”里生效", T(S.Terms.Current.PackName));

    /// <summary>编辑框打开时要把焦点放到哪个输入框（View 处理）。</summary>
    public event Action<bool>? FocusEditor;

    [RelayCommand]
    private void AddTerm() => OpenEditor(null, new GlossaryEntry { Category = "其他", Hotword = true }, T("新增术语"));

    [RelayCommand]
    private void EditTerm(TermRow? row)
    {
        if (row == null) return;
        OpenEditor(row, row.My ?? row.Entry, row.Kind == TermRow.RowKind.BuiltIn ? T("改写内置术语（保存为我的术语，同一个词以我的为准）") : T("编辑我的术语"));
    }

    [RelayCommand]
    private void RemoveTerm(TermRow? row)
    {
        if (row == null) return;
        switch (row.Kind)
        {
            case TermRow.RowKind.BuiltIn:
                var d = row.Entry.Clone();
                d.Disabled = true;
                d.Pack = S.Terms.Current.PackId;
                S.Terms.UpsertMy(d);
                S.Shell.Toast(T("已屏蔽“{0}”", row.Entry.Label));
                break;
            default:
                S.Terms.RemoveMy(row.My!);
                S.Shell.Toast(row.Kind == TermRow.RowKind.Disabled ? T("已恢复“{0}”", row.Entry.Label) : T("已删除“{0}”", row.Entry.Label));
                break;
        }
    }

    /// <summary>打开编辑框。row 为空表示新增。</summary>
    public void OpenEditor(TermRow? row, GlossaryEntry e, string title)
    {
        _editingRow = row;
        EditorTitle = title;
        EdZh = e.KeepOriginal && e.Zh == e.En ? "" : e.Zh;
        EdEn = e.En;
        EdZhAliases = string.Join("，", e.ZhAliases);
        EdEnAliases = string.Join(", ", e.EnAliases);
        EdMisheard = string.Join(", ", e.Misheard);
        EdJa = e.NameIn(Lang.Ja);
        EdKo = e.NameIn(Lang.Ko);
        EdJaAliases = string.Join(", ", e.AliasesIn(Lang.Ja));
        EdKoAliases = string.Join(", ", e.AliasesIn(Lang.Ko));
        EdRu = e.NameIn(Lang.Ru);
        EdRuAliases = string.Join(", ", e.AliasesIn(Lang.Ru));
        // 用到日语、韩语、俄语时默认展开；只玩中英时不占地方
        EdShowOthers = new[] { S.Config.Languages.Speak, S.Config.Languages.Send, S.Config.Languages.Mate, S.Config.Languages.Hear }
            .Any(l => l is Lang.Ja or Lang.Ko or Lang.Ru);
        var catKey = Categories.Contains(e.Category) ? e.Category! : "其他";
        EdCategory = EditorCategories.First(c => c.Key == catKey);
        EdKeep = e.KeepOriginal;
        EdHotword = e.Hotword;
        EdThisPack = !string.IsNullOrWhiteSpace(e.Pack);
        OnPropertyChanged(nameof(EditorThisPackText));
        EditorError = "";
        EditorOpen = true;
        FocusEditor?.Invoke(string.IsNullOrEmpty(EdEn));
    }

    [RelayCommand]
    private void CancelEdit() => EditorOpen = false;

    [RelayCommand]
    private void SaveTerm()
    {
        var en = EdEn.Trim();
        var zh = EdZh.Trim();
        int others = (zh.Length > 0 ? 1 : 0) + (EdJa.Trim().Length > 0 ? 1 : 0) + (EdKo.Trim().Length > 0 ? 1 : 0) + (EdRu.Trim().Length > 0 ? 1 : 0);
        // 不填英文时（例如队友说日语、我听中文），至少要有两种语言的叫法
        if (en.Length == 0 && (EdKeep || others < 2)) { EditorError = T("请填写英文说法"); return; }
        if (zh.Length == 0 && !EdKeep && others == 0) { EditorError = T("请填写中文说法，或者勾选“中文里保留英文原名”"); return; }

        var entry = new GlossaryEntry
        {
            Zh = zh.Length == 0 && EdKeep ? en : zh,
            // 界面上没有的语言照原样带着
            Names = _editingRow?.Entry.Names is { } names ? new(names) : null,
            Aliases = _editingRow?.Entry.Aliases?.ToDictionary(p => p.Key, p => p.Value.ToList()),
            En = en,
            ZhAliases = SplitList(EdZhAliases),
            EnAliases = SplitList(EdEnAliases),
            Misheard = SplitList(EdMisheard),
            Category = EdCategory?.Key,
            KeepOriginal = EdKeep,
            Hotword = EdHotword,
            Pack = EdThisPack ? S.Terms.Current.PackId : null,
            Note = _editingRow?.Entry.Note ?? "",
        };
        entry.SetNames(Lang.Ja, EdJa, SplitList(EdJaAliases));
        entry.SetNames(Lang.Ko, EdKo, SplitList(EdKoAliases));
        entry.SetNames(Lang.Ru, EdRu, SplitList(EdRuAliases));
        S.Terms.UpsertMy(entry, _editingRow?.Kind == TermRow.RowKind.Mine ? _editingRow.My : null);
        EditorOpen = false;
        S.Shell.Toast(S.Shell.EngineRunning && entry.Hotword ? T("已保存。翻译立即生效，识别几秒后生效") : T("已保存到我的术语"));
    }

    internal static List<string> SplitList(string s)
        => s.Split(new[] { ',', '，', '、', ';', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ---------- 导入导出 ----------

    [RelayCommand]
    private void Import()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = T("术语包 (*.json)|*.json"), Title = T("导入术语包") };
        if (dlg.ShowDialog(S.Shell.Owner) != true) return;
        try
        {
            var p = S.Terms.Import(dlg.FileName);
            Installed(p);
            S.Shell.Toast(T("已导入“{0}”（{1} 个词）", p.Name, p.Entries.Count));
        }
        catch (Exception ex) { S.Shell.Toast(T("导入失败：") + ex.Message); }
    }

    /// <summary>导入或下载了一个包：加进下拉框并切过去。</summary>
    internal void Installed(TermPack p)
    {
        Loading = true;
        ReloadPacks();
        Loading = false;
        SelectedPack = Packs.FirstOrDefault(x => x.Id == p.Id);
        if (S.Terms.Current.PackId == p.Id) { S.Terms.Activate(p.Id, S.Config.Terms.TeammateNote); RefreshList(); }
    }

    [RelayCommand]
    private void Export()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = T("术语包 (*.json)|*.json"),
            FileName = $"{S.Terms.Current.PackId}-terms-{DateTime.Now:yyyyMMdd}.json",
            Title = T("导出当前游戏的术语（含我的术语）"),
        };
        if (dlg.ShowDialog(S.Shell.Owner) != true) return;
        try
        {
            S.Terms.ExportMerged(dlg.FileName);
            S.Shell.Toast(T("已导出：") + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { S.Shell.Toast(T("导出失败：") + ex.Message); }
    }

    [RelayCommand]
    private Task OpenCommunity() => Community.OpenAsync();

    [RelayCommand]
    private void OpenSuggestions() => Suggestions.Open();

    [RelayCommand]
    private void OpenPlayers() => Players.Open();
}
