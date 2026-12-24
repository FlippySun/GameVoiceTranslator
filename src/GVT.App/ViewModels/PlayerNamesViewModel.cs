using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GVT.App.Services;
using GVT.Core.Config;
using GVT.Core.Language;

using static GVT.Core.Localization.Loc;

namespace GVT.App.ViewModels;

/// <summary>“我和队友”里的一行。</summary>
public sealed partial class PlayerRow : ObservableObject
{
    [ObservableProperty] private string _id = "";
    /// <summary>我嘴里怎么叫他（中文、日语或韩语叫法），逗号分开，可空。</summary>
    [ObservableProperty] private string _zhNames = "";
    /// <summary>队友嘴里的简称，逗号分开，可空。</summary>
    [ObservableProperty] private string _aliases = "";

    /// <summary>打开名单时的原条目（保存时别的语言的叫法照旧保留）。</summary>
    private GlossaryEntry? _original;

    public static PlayerRow From(GlossaryEntry e, string language)
    {
        var lang = PlayerNames.NameLanguage(language);
        var names = lang == Lang.Zh
            ? e.Zh == e.En ? Array.Empty<string>() : new[] { e.Zh }.Concat(e.ZhAliases)
            : new[] { e.NameIn(lang) }.Concat(e.AliasesIn(lang));
        return new PlayerRow
        {
            _original = e,
            Id = e.En,
            ZhNames = string.Join("，", names.Where(n => !string.IsNullOrWhiteSpace(n))),
            Aliases = string.Join(", ", e.EnAliases),
        };
    }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Id) && string.IsNullOrWhiteSpace(ZhNames) && string.IsNullOrWhiteSpace(Aliases);

    public GlossaryEntry ToEntry(bool me, string language)
        => PlayerNames.Create(Id, TermsViewModel.SplitList(ZhNames), TermsViewModel.SplitList(Aliases), me, language, _original);
}

/// <summary>术语页的“我和队友”：填游戏 ID，翻译里保留原名，叫到自己时提醒。</summary>
public sealed partial class PlayerNamesViewModel : ObservableObject
{
    private readonly AppServices _s;

    public PlayerNamesViewModel(AppServices services) => _s = services;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private PlayerRow _me = new();
    [ObservableProperty] private string _error = "";

    public ObservableCollection<PlayerRow> Mates { get; } = new();

    private string NameLanguage => PlayerNames.NameLanguage(_s.Config.Languages.Speak, _s.Config.Languages.Mate);

    /// <summary>“叫法”这一栏的标题：跟着我说的语言（我说英语时跟队友的）。</summary>
    public string NamesHeader => T("{0}叫法", T(Lang.Get(NameLanguage).Name));

    public void Open()
    {
        var people = _s.Terms.My.Entries.Where(PlayerNames.IsPerson).ToList();
        var speak = NameLanguage;
        OnPropertyChanged(nameof(NamesHeader));
        Me = people.FirstOrDefault(e => e.Category == PlayerNames.MeCategory) is { } me ? PlayerRow.From(me, speak) : new PlayerRow();
        Mates.Clear();
        foreach (var e in people.Where(e => e.Category == PlayerNames.MateCategory)) Mates.Add(PlayerRow.From(e, speak));
        if (Mates.Count == 0) Mates.Add(new PlayerRow());
        Error = "";
        IsOpen = true;
    }

    [RelayCommand]
    private void Add() => Mates.Add(new PlayerRow());

    [RelayCommand]
    private void Remove(PlayerRow? row)
    {
        if (row != null) Mates.Remove(row);
    }

    [RelayCommand]
    private void Close() => IsOpen = false;

    [RelayCommand]
    private void Save()
    {
        var rows = new[] { Me }.Concat(Mates).Where(r => !r.IsEmpty).ToList();
        if (rows.Any(r => string.IsNullOrWhiteSpace(r.Id))) { Error = T("每个人都要填游戏 ID"); return; }
        var language = NameLanguage;
        _s.Terms.SetPlayers(rows.Select(r => r.ToEntry(me: ReferenceEquals(r, Me), language)));
        IsOpen = false;
        _s.Shell.Toast(T("名字已保存。翻译立即生效，识别几秒后生效"));
    }
}
