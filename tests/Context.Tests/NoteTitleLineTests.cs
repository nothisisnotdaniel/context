namespace Context.Tests;

// 353: NoteTitleLine.Rewrite rewrites a first-line "# <old name>" title to the new name, by the editor's titleSplit
// rule; pure strings, no files.
public sealed class NoteTitleLineTests
{
    // AC-1: the line is rewritten; spaces around the old name go, the CRLF stays, a leading BOM is skipped and kept.
    [Theory]
    [InlineData("# Plan\n\nbody\n", "# Project\n\nbody\n")]
    [InlineData("#  plan  \r\nx", "# Project\r\nx")]
    [InlineData("﻿# Plan", "﻿# Project")]
    [InlineData("# PLAN", "# Project")]
    [InlineData("# Plan\n# Plan\n", "# Project\n# Plan\n")]
    public void Rewrite_MatchingTitle_BecomesTheNewName(string text, string expected)
    {
        Assert.Equal(expected, NoteTitleLine.Rewrite(text, "Plan", "Project"));
    }

    // AC-2: anything but a matching "# " first line, and a case-only rename, gives the same instance.
    [Theory]
    [InlineData("## Plan\n", "Project")]
    [InlineData(" # Plan\n", "Project")]
    [InlineData("#Plan\n", "Project")]
    [InlineData("# Plan notes\n", "Project")]
    [InlineData("# \nbody\n", "Project")]
    [InlineData("#   \r\nbody\n", "Project")]
    [InlineData("", "Project")]
    [InlineData("x\n# Plan\n", "Project")]
    [InlineData("# Plan\n", "plan")]
    [InlineData("# Plan\n", "PLAN")]
    public void Rewrite_NoMatchOrCaseOnly_SameInstance(string text, string newName)
    {
        string copy = new string(text.AsSpan());

        Assert.Same(copy, NoteTitleLine.Rewrite(copy, "Plan", newName));
    }

    // AC-2: a title already spelled as the new name is left as it is.
    [Fact]
    public void Rewrite_AlreadyTheNewName_SameInstance()
    {
        string text = new string("# Project\n".AsSpan());

        Assert.Same(text, NoteTitleLine.Rewrite(text, "Project", "Project"));
    }

    // AC-3: for a subpage the last segment becomes the new last segment, the full name the new full name.
    [Theory]
    [InlineData("# Meeting 1\n", "# Kickoff\n")]
    [InlineData("# meetings/meeting 1\n", "# Meetings/Kickoff\n")]
    [InlineData("# Meetings\n", "# Meetings\n")]
    public void Rewrite_Subpage_SegmentOrFullName(string text, string expected)
    {
        Assert.Equal(expected, NoteTitleLine.Rewrite(text, "Meetings/Meeting 1", "Meetings/Kickoff"));
    }

    // Job 1065 AC-7: a meeting note's shown title becomes the new name's shown title (its last segment when the new
    // name is no date); "# <date>" follows the last segment as before; another heading stays.
    [Theory]
    [InlineData("# Weekly 2026-11-15\r\nx\n", "Meetings/Weekly/2026-11-16", "# Weekly 2026-11-16\r\nx\n")]
    [InlineData("# weekly 2026-11-15\n", "Meetings/Planning/2026-11-15", "# Planning 2026-11-15\n")]
    [InlineData("# Weekly 2026-11-15\n", "Meetings/Weekly/Kickoff", "# Kickoff\n")]
    [InlineData("# 2026-11-15\n", "Meetings/Weekly/2026-11-16", "# 2026-11-16\n")]
    [InlineData("# Meetings/Weekly/2026-11-15\n", "Meetings/Weekly/2026-11-16", "# Meetings/Weekly/2026-11-16\n")]
    [InlineData("# Planning 2026-11-15\n", "Meetings/Weekly/2026-11-16", "# Planning 2026-11-15\n")]
    public void Rewrite_MeetingNote_ShownTitle(string text, string newName, string expected)
    {
        Assert.Equal(expected, NoteTitleLine.Rewrite(text, "Meetings/Weekly/2026-11-15", newName));
    }

    // Job 1065 AC-8: the copy that leaves the app names a meeting note by its shown title; everything else stays.
    [Theory]
    [InlineData("\uFEFF# 2026-11-15\r\nx\n", "Meetings/Weekly/2026-11-15", "\uFEFF# Weekly 2026-11-15\r\nx\n")]
    [InlineData("# Meetings/Weekly/2026-11-15", "Meetings/Weekly/2026-11-15", "# Weekly 2026-11-15")]
    [InlineData("# Weekly 2026-11-15\n", "Meetings/Weekly/2026-11-15", "# Weekly 2026-11-15\n")]
    [InlineData("# Other\n", "Meetings/Weekly/2026-11-15", "# Other\n")]
    [InlineData("", "Meetings/Weekly/2026-11-15", "")]
    [InlineData("# 2026-11-15\n", "Work/2026-11-15", "# 2026-11-15\n")]
    [InlineData("# work/plan\n", "Work/Plan", "# work/plan\n")]
    public void WithShownTitle_OnlyMeetingNotesTitleLine(string text, string name, string expected)
    {
        Assert.Equal(expected, NoteTitleLine.WithShownTitle(text, name));
    }
}
