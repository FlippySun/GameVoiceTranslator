using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GVT.App.Models;
using GVT.Core.Config;
using GVT.Core.Pipeline;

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

    public string Zh => Entry.KeepOriginal && Entry.Zh == Entry.En ? "（保留原名）" : Entry.Zh;
    public string En => Entry.En;
    public string ZhExtra => string.Join("、", Entry.ZhAliases.Concat(Entry.Misheard.Where(HasCjk).Select(m => m + "（听错）")));
    public string EnExtra => string.Join(", ", Entry.EnAliases.Concat(Entry.Misheard.Where(m => !HasCjk(m)).Select(m => m + "（听错）")));
    public string Category => Entry.Category ?? "";
    public string SourceText => Kind switch
    {
        RowKind.BuiltIn => "内置",
        RowKind.Disabled => "已屏蔽",
        _ => Overrides ? "我改过" : "我的",
    };
    public Brush SourceBrush => (Brush)Application.Current.FindResource(Kind switch
    {
        RowKind.BuiltIn => "B.Surface3",
        RowKind.Disabled => "B.DangerSoft",
        _ => "B.MeSoft",
    });
    public string EditText => Kind == RowKind.BuiltIn ? "改写" : Kind == RowKind.Mine ? "编辑" : "";
    public Visibility EditVisibility => Kind == RowKind.Disabled ? Visibility.Collapsed : Visibility.Visible;
    public string RemoveText => Kind switch { RowKind.BuiltIn => "屏蔽", RowKind.Mine => "删除", _ => "恢复" };
    public string RemoveTip => Kind switch
    {
        RowKind.BuiltIn => "不再使用这个内置词",
        RowKind.Mine => Overrides ? "删掉我的修改，恢复内置的说法" : "删掉这个词",
        _ => "重新使用这个内置词",
    };

    private static bool HasCjk(string s) => s.Any(TextUtil.IsCjk);
}

public partial class MainWindow
{
    private static readonly string[] Categories = { "报点", "动作", "武器", "配件", "装备", "物品", "任务", "地点", "敌人", "载具", "其他" };
    private const string AllCategories = "全部分类";
    private TermRow? _editingRow;

    private void InitTerms()
    {
        PackCombo.ItemsSource = _terms.Packs.OrderBy(p => p.BuiltIn ? 0 : 1).ThenBy(p => p.Id == TermStore.DefaultPackId ? 0 : 1).ThenBy(p => p.Name).ToList();
        PackCombo.SelectedItem = _terms.Find(_terms.Current.PackId);
        TeammateNoteBox.Text = _cfg.Terms.TeammateNote;
        TermCategory.ItemsSource = new[] { AllCategories }.Concat(Categories).ToList();
        TermCategory.SelectedIndex = 0;
        EdCategory.ItemsSource = Categories;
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
        Toast(_engine != null ? $"已切换到“{p.Name}”，识别热词下次点开始时生效" : $"已切换到“{p.Name}”");
    }

    private void TeammateNote_LostFocus(object sender, RoutedEventArgs e)
    {
        var note = TeammateNoteBox.Text.Trim();
        if (note == _cfg.Terms.TeammateNote) return;
        _cfg.Terms.TeammateNote = note;
        _cfg.Save();
        _terms.Activate(_terms.Current.PackId, note);
        Toast("队友情况已保存，下次点开始时生效");
    }

    private void UpdatePackLabel()
    {
        HeroPackText.Text = "术语：" + _terms.Current.PackName;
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
        var cat = TermCategory.SelectedItem as string;
        var rows = BuildTermRows().AsEnumerable();
        if (TermMineOnly.IsChecked == true) rows = rows.Where(r => r.Kind != TermRow.RowKind.BuiltIn);
        if (!string.IsNullOrEmpty(cat) && cat != AllCategories) rows = rows.Where(r => r.Category == cat);
        if (q.Length > 0)
            rows = rows.Where(r => new[] { r.Entry.Zh, r.Entry.En, r.ZhExtra, r.EnExtra, r.Entry.Note }.Any(s => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        var list = rows.OrderBy(r => r.Kind == TermRow.RowKind.BuiltIn ? 1 : 0).ThenBy(r => Array.IndexOf(Categories, r.Category) is var i && i < 0 ? 99 : i).ToList();
        TermList.ItemsSource = list;
        int mine = _terms.My.Entries.Count;
        TermCount.Text = $"当前生效 {_terms.Current.Entries.Count} 个词 · 我的术语 {mine} 条" + (list.Count != _terms.Current.Entries.Count ? $" · 显示 {list.Count} 条" : "");
    }

    private void TermFilter_Changed(object sender, RoutedEventArgs e) => RefreshTermList();

    // ---------- 编辑 ----------

    private void AddTerm_Click(object sender, RoutedEventArgs e) => OpenTermEditor(null, new GlossaryEntry { Category = "其他" }, "新增术语");

    private void EditTerm_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TermRow row) return;
        OpenTermEditor(row, row.My ?? row.Entry, row.Kind == TermRow.RowKind.BuiltIn ? "改写内置术语（保存为我的术语，同一个词以我的为准）" : "编辑我的术语");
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
                Toast($"已屏蔽“{row.Entry.En}”");
                break;
            case TermRow.RowKind.Mine:
            case TermRow.RowKind.Disabled:
                _terms.RemoveMy(row.My!);
                Toast(row.Kind == TermRow.RowKind.Disabled ? $"已恢复“{row.Entry.En}”" : $"已删除“{row.Entry.En}”");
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
        EdCategory.SelectedItem = Categories.Contains(e.Category) ? e.Category : "其他";
        EdKeep.IsChecked = e.KeepOriginal;
        EdHotword.IsChecked = e.Hotword;
        EdThisPack.IsChecked = !string.IsNullOrWhiteSpace(e.Pack);
        EdThisPackText.Text = $"只在“{_terms.Current.PackName}”里生效";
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
        if (en.Length == 0) { TermEditorError.Text = "请填写英文说法"; return; }
        if (zh.Length == 0 && !keep) { TermEditorError.Text = "请填写中文说法，或者勾选“中文里保留英文原名”"; return; }

        var entry = new GlossaryEntry
        {
            Zh = zh.Length == 0 ? en : zh,
            En = en,
            ZhAliases = SplitList(EdZhAliases.Text),
            EnAliases = SplitList(EdEnAliases.Text),
            Misheard = SplitList(EdMisheard.Text),
            Category = EdCategory.SelectedItem as string,
            KeepOriginal = keep,
            Hotword = EdHotword.IsChecked == true,
            Pack = EdThisPack.IsChecked == true ? _terms.Current.PackId : null,
            Note = _editingRow?.Entry.Note ?? "",
        };
        _terms.UpsertMy(entry, _editingRow?.Kind == TermRow.RowKind.Mine ? _editingRow.My : null);
        TermEditor.Visibility = Visibility.Collapsed;
        Toast(_engine != null && entry.Hotword ? "已保存。翻译立即生效，识别热词下次点开始时生效" : "已保存到我的术语");
    }

    internal static List<string> SplitList(string s)
        => s.Split(new[] { ',', '，', '、', ';', '；', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ---------- 导入导出 ----------

    private void ImportPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "术语包 (*.json)|*.json", Title = "导入术语包" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var p = _terms.Import(dlg.FileName);
            _loading = true;
            PackCombo.ItemsSource = _terms.Packs.OrderBy(x => x.BuiltIn ? 0 : 1).ThenBy(x => x.Name).ToList();
            _loading = false;
            PackCombo.SelectedItem = p;
            Toast($"已导入“{p.Name}”（{p.Entries.Count} 个词）");
        }
        catch (Exception ex)
        {
            Toast("导入失败：" + ex.Message);
        }
    }

    private void ExportPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "术语包 (*.json)|*.json",
            FileName = $"{_terms.Current.PackId}-terms-{DateTime.Now:yyyyMMdd}.json",
            Title = "导出当前游戏的术语（含我的术语）",
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _terms.ExportMerged(dlg.FileName);
            Toast("已导出：" + Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { Toast("导出失败：" + ex.Message); }
    }
}
