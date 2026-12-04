using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GVT.App.Models;
using GVT.Core.Config;
using GVT.Core.Pipeline;

using GVT.Core.Localization;
using static GVT.Core.Localization.Loc;

namespace GVT.App;

/// <summary>术语列表里的一行。</summary>
public sealed class TermRow
{
    public enum RowKind { BuiltIn, Mine, Disabled }

    public required GlossaryEntry Entry { get; init; }
    /// <summary>对应的“我的术语”条目（Mine / Disabled 时有）。</summary>
    public GlossaryEntry? My { get; init; }
    public RowKind Kind { get; init; }
    public bool Overrides { get; init; }

    public string Zh => Entry.KeepOriginal && Entry.Zh == Entry.En ? T("（保留原名）") : Entry.Zh;
    public string En => Entry.En;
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
        RowKind.BuiltIn => "B.Surface3",
        RowKind.Disabled => "B.DangerSoft",
        _ => "B.MeSoft",
    });
    public string EditText => Kind == RowKind.BuiltIn ? T("改写") : Kind == RowKind.Mine ? T("编辑") : "";
    public Visibility EditVisibility => Kind == RowKind.Disabled ? Visibility.Collapsed : Visibility.Visible;
    public string RemoveText => Kind switch { RowKind.BuiltIn => T("屏蔽"), RowKind.Mine => T("删除"), _ => T("恢复") };
    public string RemoveTip => Kind switch
    {
        RowKind.BuiltIn => T("不再使用这个内置词"),
        RowKind.Mine => Overrides ? T("删掉我的修改，恢复内置的说法") : T("删掉这个词"),
        _ => T("重新使用这个内置词"),
    };

    private static bool HasCjk(string s) => s.Any(TextUtil.IsCjk);
}

public partial class MainWindow
{
    private static readonly string[] Categories = { "报点", "动作", "武器", "配件", "装备", "物品", "任务", "地点", "敌人", "载具", "其他" };
    /// <summary>分类下拉框的一项：Key 是存储用的中文分类（空 = 全部），显示翻译后的名字。</summary>
    private sealed record CategoryChoice(string Key)
    {
        public override string ToString() => Key.Length == 0 ? T("全部分类") : T(Key);
    }
    private TermRow? _editingRow;

    private void InitTerms()
    {
        PackCombo.ItemsSource = _terms.Packs.OrderBy(p => p.BuiltIn ? 0 : 1).ThenBy(p => p.Id == TermStore.DefaultPackId ? 0 : 1).ThenBy(p => p.Name).ToList();
        PackCombo.SelectedItem = _terms.Find(_terms.Current.PackId);
        TeammateNoteBox.Text = _cfg.Terms.TeammateNote;
        TermCategory.ItemsSource = new[] { new CategoryChoice("") }.Concat(Categories.Select(c => new CategoryChoice(c))).ToList();
        TermCategory.SelectedIndex = 0;
        EdCategory.ItemsSource = Categories.Select(c => new CategoryChoice(c)).ToList();
        _terms.Changed += () => Dispatcher.BeginInvoke(RefreshTermList);
        RefreshTermList();
    }

    private void RefreshTermsPage()
    {
        TermsRunningHint.Visibility = _engine != null ? Visibility.Visible : Visibility.Collapsed;
        RefreshTermList();
    }

    private void PackCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || PackCombo.SelectedItem is not TermPack p) return;
        PackTip.ToolTip = p.Description;
        if (p.Id == _terms.Current.PackId) return;
        _cfg.Terms.ActivePack = p.Id;
        _cfg.Save();
        _terms.Activate(p.Id, _cfg.Terms.TeammateNote);
        RefreshTermList();
        UpdatePackLabel();
        Toast(_engine != null ? T("已切换到“{0}”，识别热词下次点开始时生效", p.Name) : T("已切换到“{0}”", p.Name));
    }

    private void TeammateNote_LostFocus(object sender, RoutedEventArgs e)
    {
        var note = TeammateNoteBox.Text.Trim();
        if (note == _cfg.Terms.TeammateNote) return;
        _cfg.Terms.TeammateNote = note;
        _cfg.Save();
        _terms.Activate(_terms.Current.PackId, note);
        Toast(T("队友情况已保存，下次点开始时生效"));
    }

    private void UpdatePackLabel()
    {
        HeroPackText.Text = T("术语：{0}", T(_terms.Current.PackName));
        if (PackCombo.SelectedItem is TermPack p) PackTip.ToolTip = p.Description;
    }

    private void HeroPack_Click(object sender, RoutedEventArgs e) => NavTerms.IsChecked = true;

    // ---------- 列表 ----------

    private List<TermRow> BuildTermRows()
    {
        var g = _terms.Current;
        var inScope = _terms.My.Entries
            .Where(m => string.IsNullOrWhiteSpace(m.Pack) || PackChainContains(m.Pack!))
            .ToList();
        var builtIn = new List<GlossaryEntry>();
        var chainIds = PackChain();
        foreach (var id in chainIds)
            foreach (var e in _terms.Find(id)!.Entries) builtIn.Add(e);

        var rows = new List<TermRow>();
        foreach (var e in g.Entries)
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

    private List<string> PackChain()
    {
        var ids = new List<string>();
        for (var p = _terms.Find(_terms.Current.PackId); p != null && !ids.Contains(p.Id) && ids.Count < 8; p = _terms.Find(p.Extends)) ids.Insert(0, p.Id);
        return ids;
    }

    private bool PackChainContains(string id) => PackChain().Contains(id, StringComparer.OrdinalIgnoreCase);

    private void RefreshTermList()
    {
        if (TermList == null) return;
        var q = TermSearch.Text.Trim();
        TermSearchHint.Visibility = TermSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var cat = (TermCategory.SelectedItem as CategoryChoice)?.Key;
        var rows = BuildTermRows().AsEnumerable();
        if (TermMineOnly.IsChecked == true) rows = rows.Where(r => r.Kind != TermRow.RowKind.BuiltIn);
        if (!string.IsNullOrEmpty(cat)) rows = rows.Where(r => r.Category == cat);
        if (q.Length > 0)
            rows = rows.Where(r => new[] { r.Entry.Zh, r.Entry.En, r.ZhExtra, r.EnExtra, r.Entry.Note }.Any(s => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        var list = rows.OrderBy(r => r.Kind == TermRow.RowKind.BuiltIn ? 1 : 0).ThenBy(r => Array.IndexOf(Categories, r.Category) is var i && i < 0 ? 99 : i).ToList();
        TermList.ItemsSource = list;
        int mine = _terms.My.Entries.Count;
        TermCount.Text = T("当前生效 {0} 个词 · 我的术语 {1} 条", _terms.Current.Entries.Count, mine) + (list.Count != _terms.Current.Entries.Count ? " · " + T("显示 {0} 条", list.Count) : "");
    }

    private void TermFilter_Changed(object sender, RoutedEventArgs e) => RefreshTermList();

    // ---------- 编辑 ----------

    private void AddTerm_Click(object sender, RoutedEventArgs e) => OpenTermEditor(null, new GlossaryEntry { Category = "其他" }, T("新增术语"));

    private void EditTerm_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TermRow row) return;
        OpenTermEditor(row, row.My ?? row.Entry, row.Kind == TermRow.RowKind.BuiltIn ? T("改写内置术语（保存为我的术语，同一个词以我的为准）") : T("编辑我的术语"));
    }

    private void RemoveTerm_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TermRow row) return;
        switch (row.Kind)
        {
            case TermRow.RowKind.BuiltIn:
                var d = row.Entry.Clone();
                d.Disabled = true;
                d.Pack = _terms.Current.PackId;
                _terms.UpsertMy(d);
                Toast(T("已屏蔽“{0}”", row.Entry.En));
                break;
            case TermRow.RowKind.Mine:
            case TermRow.RowKind.Disabled:
                _terms.RemoveMy(row.My!);
                Toast(row.Kind == TermRow.RowKind.Disabled ? T("已恢复“{0}”", row.Entry.En) : T("已删除“{0}”", row.Entry.En));
                break;
        }
    }

    /// <summary>打开术语编辑框。row 为空表示新增；也被对话卡片的“改正并调整术语”复用。</summary>
    internal void OpenTermEditor(TermRow? row, GlossaryEntry e, string title)
    {
        _editingRow = row;
        TermEditorTitle.Text = title;
        EdZh.Text = e.KeepOriginal && e.Zh == e.En ? "" : e.Zh;
        EdEn.Text = e.En;
        EdZhAliases.Text = string.Join("，", e.ZhAliases);
        EdEnAliases.Text = string.Join(", ", e.EnAliases);
        EdMisheard.Text = string.Join(", ", e.Misheard);
        var catKey = Categories.Contains(e.Category) ? e.Category! : "其他";
        EdCategory.SelectedItem = ((IEnumerable<CategoryChoice>)EdCategory.ItemsSource).First(c => c.Key == catKey);
        EdKeep.IsChecked = e.KeepOriginal;
        EdHotword.IsChecked = e.Hotword;
        EdThisPack.IsChecked = !string.IsNullOrWhiteSpace(e.Pack);
        EdThisPackText.Text = T("只在“{0}”里生效", T(_terms.Current.PackName));
        TermEditorError.Text = "";
        TermEditor.Visibility = Visibility.Visible;
        NavTerms.IsChecked = true;
        Dispatcher.BeginInvoke(() => (string.IsNullOrEmpty(EdEn.Text) ? EdEn : EdZh).Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CancelTerm_Click(object sender, RoutedEventArgs e) => TermEditor.Visibility = Visibility.Collapsed;

    private void SaveTerm_Click(object sender, RoutedEventArgs e)
    {
        var en = EdEn.Text.Trim();
        var zh = EdZh.Text.Trim();
        bool keep = EdKeep.IsChecked == true;
        if (en.Length == 0) { TermEditorError.Text = T("请填写英文说法"); return; }
        if (zh.Length == 0 && !keep) { TermEditorError.Text = T("请填写中文说法，或者勾选“中文里保留英文原名”"); return; }

        var entry = new GlossaryEntry
        {
            Zh = zh.Length == 0 ? en : zh,
            En = en,
            ZhAliases = SplitList(EdZhAliases.Text),
            EnAliases = SplitList(EdEnAliases.Text),
            Misheard = SplitList(EdMisheard.Text),
            Category = (EdCategory.SelectedItem as CategoryChoice)?.Key,
            KeepOriginal = keep,
            Hotword = EdHotword.IsChecked == true,
            Pack = EdThisPack.IsChecked == true ? _terms.Current.PackId : null,
            Note = _editingRow?.Entry.Note ?? "",
        };
        _terms.UpsertMy(entry, _editingRow?.Kind == TermRow.RowKind.Mine ? _editingRow.My : null);
        TermEditor.Visibility = Visibility.Collapsed;
        Toast(_engine != null && entry.Hotword ? T("已保存。翻译立即生效，识别热词下次点开始时生效") : T("已保存到我的术语"));
    }

    internal static List<string> SplitList(string s)
        => s.Split(new[] { ',', '，', '、', ';', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ---------- 导入导出 ----------

    private void ImportPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = T("术语包 (*.json)|*.json"), Title = T("导入术语包") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var p = _terms.Import(dlg.FileName);
            _loading = true;
            PackCombo.ItemsSource = _terms.Packs.OrderBy(x => x.BuiltIn ? 0 : 1).ThenBy(x => x.Name).ToList();
            _loading = false;
            PackCombo.SelectedItem = p;
            Toast(T("已导入“{0}”（{1} 个词）", p.Name, p.Entries.Count));
        }
        catch (Exception ex)
        {
            Toast(T("导入失败：") + ex.Message);
        }
    }

    private void ExportPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = T("术语包 (*.json)|*.json"),
            FileName = $"{_terms.Current.PackId}-terms-{DateTime.Now:yyyyMMdd}.json",
            Title = T("导出当前游戏的术语（含我的术语）"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _terms.ExportMerged(dlg.FileName);
            Toast(T("已导出：") + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { Toast(T("导出失败：") + ex.Message); }
    }
}
