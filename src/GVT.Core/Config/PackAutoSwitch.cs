namespace GVT.Core.Config;

/// <summary>
/// 按前台程序挑术语包：看到某个包认识的游戏在前台，就换成那个包。
/// 每个游戏只换一次：换完之后用户自己又选了别的包，就听用户的，直到玩起另一个游戏。
/// 切到网页、微信之类不认识的程序时什么都不做（不会把包换回去）。
/// </summary>
public sealed class PackAutoSwitch
{
    private string _game = "";

    /// <summary>看一眼前台程序。</summary>
    /// <param name="process">前台程序的进程名，带不带 .exe 都行。</param>
    /// <returns>要换成的包；不用换时返回 null。</returns>
    public TermPack? Observe(string process, TermStore store)
    {
        var name = Normalize(process);
        if (name.Length == 0 || name.Equals(_game, StringComparison.OrdinalIgnoreCase)) return null;
        var matches = store.Packs.Where(p => Knows(p, name)).ToList();
        if (matches.Count == 0) return null;

        // 同一个游戏换个进程（例如使命召唤的战役和多人）不算换游戏，否则会盖掉用户刚选的包
        bool sameGame = _game.Length > 0 && matches.Any(p => Knows(p, _game));
        _game = name;
        if (sameGame) return null;

        // 现在用的包（或它叠加的基础包）本来就是这个游戏的：不动，尤其是用户自己改过的那份
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var p = store.Find(store.Current.PackId); p != null && seen.Add(p.Id); p = store.Find(p.Extends))
            if (Knows(p, name)) return null;

        // 用户特意导入或下载的包优先于内置的
        return matches.OrderBy(p => p.BuiltIn).ThenBy(p => p.Id, StringComparer.Ordinal).First();
    }

    /// <summary>忘掉正在玩的游戏（重新打开这个功能时用），下次看到就会再换。</summary>
    public void Reset() => _game = "";

    private static bool Knows(TermPack p, string name) => p.Processes?.Any(x => Normalize(x).Equals(name, StringComparison.OrdinalIgnoreCase)) == true;

    private static string Normalize(string? s)
    {
        s = (s ?? "").Trim();
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    }
}
