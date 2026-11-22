namespace LancachePrefill.Common.Tests;

public sealed class CachedAppInputTests
{
    private static readonly CachedAppInput[] Cached = [new CachedAppInput { AppId = "Fortnite", Revision = "r1" }];

    [Fact]
    public void IsCached_MatchesTheAppIgnoringCaseAndTheRevisionExactly()
    {
        Assert.True(CachedAppInput.IsCached(Cached, "fortnite", "r1"));
        Assert.False(CachedAppInput.IsCached(Cached, "fortnite", "R1"));
        Assert.False(CachedAppInput.IsCached(Cached, "other", "r1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void IsCached_TreatsABlankRevisionAsUnknown(string revision)
        => Assert.False(CachedAppInput.IsCached([new CachedAppInput { AppId = "a", Revision = revision }], "a", revision));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsUpToDateForStatus_WithoutAList_UsesTheLocalAnswer(bool locallyUpToDate)
        => Assert.Equal(locallyUpToDate, CachedAppInput.IsUpToDateForStatus(null, "a", "r1", locallyUpToDate));

    [Fact]
    public void IsUpToDateForStatus_WithAList_DecidesFromTheList()
    {
        Assert.False(CachedAppInput.IsUpToDateForStatus([], "Fortnite", "r1", true));
        Assert.True(CachedAppInput.IsUpToDateForStatus(Cached, "Fortnite", "r1", false));
    }
}
