namespace Context.Tests;

// 986 AC-1: TeamsLink.Has finds each Teams join link start in any case, within the first MaxScan characters only.
public sealed class TeamsLinkTests
{
    [Theory]
    [InlineData("https://teams.microsoft.com/l/meetup-join/19%3ameeting_x%40thread.v2/0")]
    [InlineData("HTTPS://Teams.Microsoft.com/L/Meetup-Join/abc")]
    [InlineData("Join: https://teams.microsoft.com/meet/123456?p=abc")]
    [InlineData("https://TEAMS.LIVE.COM/MEET/9876")]
    [InlineData("Microsoft Teams\nhttps://teams.live.com/meet/1")]
    public void Has_EachPrefixInAnyCase(string text)
    {
        Assert.True(TeamsLink.Has(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Room 1")]
    [InlineData("https://teams.microsoft.com/")]
    [InlineData("https://teams.microsoft.com/l/meetup-join")]
    [InlineData("http://teams.microsoft.com/l/meetup-join/abc")]
    [InlineData("https://example.org/meet/abc")]
    [InlineData("https://zoom.us/j/123")]
    public void Has_NoLink_False(string? text)
    {
        Assert.False(TeamsLink.Has(text));
    }

    // A link that starts at or ends past MaxScan is not found; one that ends right at it is.
    [Fact]
    public void Has_LinkPastMaxScan_False()
    {
        const string Link = "https://teams.live.com/meet/";
        Assert.Equal(65536, TeamsLink.MaxScan);

        Assert.True(TeamsLink.Has(new string('x', TeamsLink.MaxScan - Link.Length) + Link + "1"));
        Assert.False(TeamsLink.Has(new string('x', TeamsLink.MaxScan - Link.Length + 1) + Link));
        Assert.False(TeamsLink.Has(new string('x', TeamsLink.MaxScan) + Link));
    }
}
