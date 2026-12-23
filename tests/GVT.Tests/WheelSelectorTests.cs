using GVT.Core.Soundboard;

namespace GVT.Tests;

public class WheelSelectorTests
{
    /// <summary>屏幕坐标（y 向下）：正上方是第 0 格，顺时针数。</summary>
    [Theory]
    [InlineData(0, -100, 0)]
    [InlineData(100, -100, 1)]
    [InlineData(100, 0, 2)]
    [InlineData(100, 100, 3)]
    [InlineData(0, 100, 4)]
    [InlineData(-100, 100, 5)]
    [InlineData(-100, 0, 6)]
    [InlineData(-100, -100, 7)]
    [InlineData(-30, -100, 0)] // 偏左一点还算正上方
    public void EightSlots_ByDirection(int x, int y, int expected) => Assert.Equal(expected, WheelSelector.IndexOf(x, y, 8));

    [Fact]
    public void CenterMeansNothing_UntilYouMoveOut()
    {
        var w = new WheelSelector(4);
        Assert.Null(w.Selected);
        w.Move(20, 0);
        Assert.Null(w.Selected); // 手抖这点距离不算
        w.Move(100, 0);
        Assert.Equal(1, w.Selected);
        w.Move(-120, 0); // 拉回中间：取消
        Assert.Null(w.Selected);
    }

    /// <summary>甩得再远也只记到圈上：往回拉一小段就能换到另一边，不用原路拉那么远。</summary>
    [Fact]
    public void FarFlick_IsClamped()
    {
        var w = new WheelSelector(4);
        w.Move(5000, 0);
        Assert.Equal(1, w.Selected);
        w.Move(-500, 0);
        Assert.Equal(3, w.Selected);
    }

    [Fact]
    public void NoSlots_NeverSelects()
    {
        var w = new WheelSelector(0);
        w.Move(500, 500);
        Assert.Null(w.Selected);
    }

    [Fact]
    public void Pick_DefaultsToFirstEight_ThenFollowsTheChoice()
    {
        var all = Enumerable.Range(1, 12).Select(i => new SoundClip { Id = "c" + i, Name = "c" + i }).ToList();
        Assert.Equal(all.Take(8).Select(c => c.Id), WheelSelector.Pick(all, null).Select(c => c.Id));
        // 按选的顺序；删掉了的跳过
        Assert.Equal(new[] { "c10", "c2" }, WheelSelector.Pick(all, new[] { "c10", "gone", "c2" }).Select(c => c.Id));
        // 全拿下来了就是空的，不会又冒出默认那几段
        Assert.Empty(WheelSelector.Pick(all, Array.Empty<string>()));
    }
}
