using GVT.Core.Language;

namespace GVT.Tests;

public class SoundAlikeTests
{
    private static readonly string[] Words = ["嗅盐", "负鼠", "炮击信标", "撤离点"];

    [Theory]
    [InlineData("秀颜是个好东西啊！", "秀颜", "嗅盐")]
    [InlineData("你的附属没了就很难办。", "附属", "负鼠")]
    [InlineData("把炮击星标全部都丢给你。", "炮击星标", "炮击信标")] // 前后鼻音不分
    public void FindsWordsThatSoundLikeGameTerms(string text, string heard, string word)
        => Assert.Equal((heard, word), Assert.Single(SoundAlike.Find(text, Words)));

    [Theory]
    [InlineData("嗅盐是个好东西。")]   // 本来就写对了
    [InlineData("我们去撤离点。")]
    [InlineData("今天天气不错。")]
    [InlineData("exfil now")]
    public void IgnoresEverythingElse(string text) => Assert.Empty(SoundAlike.Find(text, Words));
}
