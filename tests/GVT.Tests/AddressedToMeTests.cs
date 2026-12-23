using GVT.Core.Pipeline;

namespace GVT.Tests;

public class AddressedToMeTests
{
    [Theory]
    [InlineData("Can you res me?")]
    [InlineData("Could somebody revive me, please.")]
    [InlineData("Do you have any ammo?")]
    [InlineData("Where are you guys?")]
    [InlineData("Should we push now?")]
    [InlineData("I need help over here.")]
    [InlineData("Cover me while I plate up.")]
    [InlineData("Can I get some money?")]
    [InlineData("Any plates?")]
    [InlineData("Ready, bro?")]
    public void AsksOrRequestsAreFlagged(string english) => Assert.True(AddressedToMe.Check(english));

    [Theory]
    [InlineData("Enemy on the roof.")]
    [InlineData("He's one shot, he's one shot.")]
    [InlineData("Are you kidding me?")]
    [InlineData("What the hell, bro?")]
    [InlineData("Are you for real?")]
    [InlineData("That was crazy, wasn't it?")]
    [InlineData("I'm going to loot this building, okay?")]
    [InlineData("Give me a second.")]
    [InlineData("I can't believe you did that.")]
    [InlineData("I got somebody to help me already.")]
    public void CalloutsAndRhetoricAreNot(string english) => Assert.False(AddressedToMe.Check(english));

    [Theory]
    [InlineData("Flippy, on your left.", true)]
    [InlineData("flippy sun is down.", true)]
    [InlineData("The flipper is over there.", false)]
    public void OwnNameIsAlwaysFlagged(string english, bool expected)
        => Assert.Equal(expected, AddressedToMe.Check(english, ["FlippySun", "Flippy"]));
}
