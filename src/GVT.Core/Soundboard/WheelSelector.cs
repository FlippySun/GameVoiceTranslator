namespace GVT.Core.Soundboard;

/// <summary>
/// 语音轮盘的选格：按住轮盘键后累加鼠标移动量（游戏里光标锁在中间，只能看移动量），
/// 按方向分格；还没离开中心算没选。移动量限制在一个半径内，往回拉一点就能换方向。
/// </summary>
public sealed class WheelSelector(int slots)
{
    /// <summary>离中心这么近（鼠标计数）算没选。</summary>
    public const double DeadZone = 60;
    /// <summary>累加的上限：超过就停在圈上。</summary>
    public const double Radius = 240;

    private double _x, _y;

    public void Move(int dx, int dy)
    {
        _x += dx;
        _y += dy;
        double length = Math.Sqrt(_x * _x + _y * _y);
        if (length > Radius) { _x *= Radius / length; _y *= Radius / length; }
    }

    /// <summary>选中的格子（0 在正上方，顺时针数）；还在中心返回 null。</summary>
    public int? Selected => slots <= 0 || _x * _x + _y * _y < DeadZone * DeadZone ? null : IndexOf(_x, _y, slots);

    /// <summary>方向落在第几格（屏幕坐标：x 向右、y 向下）。</summary>
    public static int IndexOf(double x, double y, int slots)
    {
        double angle = Math.Atan2(x, -y); // 正上方 = 0，顺时针为正
        int i = (int)Math.Floor(angle / (2 * Math.PI / slots) + 0.5);
        return ((i % slots) + slots) % slots;
    }

    public const int MaxSlots = 8;

    /// <summary>轮盘上放哪几段：按选过的（还存在的）来；没选过就用列表最前面的几段。</summary>
    public static List<SoundClip> Pick(IReadOnlyList<SoundClip> all, IReadOnlyList<string>? chosen, int max = MaxSlots)
    {
        if (chosen == null) return all.Take(max).ToList();
        var byId = all.ToDictionary(c => c.Id);
        return chosen.Select(id => byId.GetValueOrDefault(id)).OfType<SoundClip>().Take(max).ToList();
    }
}
