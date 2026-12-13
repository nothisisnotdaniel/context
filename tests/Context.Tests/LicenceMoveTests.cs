namespace Context.Tests;

/// <summary>Job 634 AC-3 to AC-6: the item names and the one-time move from the old item to the Context Pro item.</summary>
public sealed class LicenceMoveTests
{
    private const string Key = "CTX1-movedkeypayload.movedkeysignature";

    [Fact]
    public void StoreNames_AreContextPro_AndTheOldSuiteProItem()
    {
        Assert.Equal("Context Pro licence", LicenceStoreNames.MacService);
        Assert.Equal("Context/ProLicence", LicenceStoreNames.WindowsTarget);
        Assert.Equal("Suite Pro licence", LicenceStoreNames.OldMacService);
        Assert.Equal("Suite/ProLicence", LicenceStoreNames.OldWindowsTarget);
        Assert.Equal("key", LicenceStoreNames.MacAccount);
        Assert.Equal("key", LicenceStoreNames.WindowsUserName);
    }

    // AC-4
    [Fact]
    public void EmptyTarget_OldKey_WritesReadsBackThenDeletesTheOld()
    {
        FakeLicenceStore target = new FakeLicenceStore();
        FakeLicenceStore old = new FakeLicenceStore(stored: Key);

        LicenceMoveOutcome outcome = LicenceMove.Run(target, old);

        Assert.Equal(LicenceMoveOutcome.Moved, outcome);
        Assert.Equal([Key], target.Writes);
        Assert.Equal(Key, target.Stored);
        Assert.Equal(2, target.Reads);
        Assert.Equal(0, target.Deletes);
        Assert.Equal(1, old.Reads);
        Assert.Equal(1, old.Deletes);
        Assert.Null(old.Stored);
    }

    // AC-5
    [Fact]
    public void TargetHoldsAKey_NothingWrittenOrDeleted()
    {
        FakeLicenceStore target = new FakeLicenceStore(stored: "CTX1-already.there");
        FakeLicenceStore old = new FakeLicenceStore(stored: Key);

        Assert.Equal(LicenceMoveOutcome.AlreadyMoved, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
        Assert.Equal(0, target.Deletes);
        Assert.Empty(old.Writes);
        Assert.Equal(0, old.Deletes);
        Assert.Equal(0, old.Reads);
        Assert.Equal(Key, old.Stored);
        Assert.Equal("CTX1-already.there", target.Stored);
    }

    // AC-5
    [Fact]
    public void OldStoreEmpty_NothingWritten()
    {
        FakeLicenceStore target = new FakeLicenceStore();
        FakeLicenceStore old = new FakeLicenceStore();

        Assert.Equal(LicenceMoveOutcome.NothingToMove, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
        Assert.Equal(0, target.Deletes);
        Assert.Equal(0, old.Deletes);
        Assert.Null(target.Stored);
    }

    // AC-5
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void EitherStoreUnsupported_NoCallButIsSupported(bool targetSupported, bool oldSupported)
    {
        FakeLicenceStore target = new FakeLicenceStore(supported: targetSupported) { Throws = true };
        FakeLicenceStore old = new FakeLicenceStore(supported: oldSupported, stored: Key) { Throws = true };

        Assert.Equal(LicenceMoveOutcome.Unsupported, LicenceMove.Run(target, old));

        foreach (FakeLicenceStore store in new[] { target, old })
        {
            Assert.Equal(0, store.Reads);
            Assert.Empty(store.Writes);
            Assert.Equal(0, store.Deletes);
        }

        Assert.Equal(Key, old.Stored);
    }

    // Nit (security 1): text in the old item that is not shaped like a key is left there and never copied.
    [Theory]
    [InlineData("not a key")]
    [InlineData("ctx1-lowercaseprefix")]
    public void OldItemNotShapedLikeAKey_NothingToMove(string planted)
    {
        FakeLicenceStore target = new FakeLicenceStore();
        FakeLicenceStore old = new FakeLicenceStore(stored: planted);

        Assert.Equal(LicenceMoveOutcome.NothingToMove, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
        Assert.Equal(0, old.Deletes);
        Assert.Equal(planted, old.Stored);
    }

    [Fact]
    public void OldItemLongerThanAKey_NothingToMove()
    {
        FakeLicenceStore target = new FakeLicenceStore();
        FakeLicenceStore old = new FakeLicenceStore(stored: LicenceKey.Prefix + new string('a', LicenceKey.MaxLength));

        Assert.Equal(LicenceMoveOutcome.NothingToMove, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
    }

    // AC-6
    [Fact]
    public void TargetRefusesWrites_NoWrite_OldKept()
    {
        FakeLicenceStore target = new FakeLicenceStore { WriteRefusal = "Not through dotnet." };
        FakeLicenceStore old = new FakeLicenceStore(stored: Key);

        Assert.Equal(LicenceMoveOutcome.Refused, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
        Assert.Equal(0, old.Deletes);
        Assert.Equal(Key, old.Stored);
    }

    // AC-6
    [Fact]
    public void TargetWriteThrows_Failed_OldKept()
    {
        FakeLicenceStore target = new FakeLicenceStore { WriteThrows = true };
        FakeLicenceStore old = new FakeLicenceStore(stored: Key);

        Assert.Equal(LicenceMoveOutcome.Failed, LicenceMove.Run(target, old));

        Assert.Null(target.Stored);
        Assert.Equal(0, old.Deletes);
        Assert.Equal(Key, old.Stored);
    }

    // AC-6: a read-back that differs or throws keeps the old item; the half-written target is removed again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadBackDiffersOrThrows_Failed_OldKept(bool throws)
    {
        FakeLicenceStore target = throws
            ? new FakeLicenceStore { ReadBackThrows = true }
            : new FakeLicenceStore { ReadBack = Key + "x" };
        FakeLicenceStore old = new FakeLicenceStore(stored: Key);

        Assert.Equal(LicenceMoveOutcome.Failed, LicenceMove.Run(target, old));

        Assert.Equal([Key], target.Writes);
        Assert.Equal(1, target.Deletes);
        Assert.Null(target.Stored);
        Assert.Equal(0, old.Deletes);
        Assert.Equal(Key, old.Stored);
    }

    // AC-6
    [Fact]
    public void OldReadThrows_Failed_NothingWritten()
    {
        FakeLicenceStore target = new FakeLicenceStore();
        FakeLicenceStore old = new FakeLicenceStore(stored: Key) { ReadThrows = true };

        Assert.Equal(LicenceMoveOutcome.Failed, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
        Assert.Equal(0, old.Deletes);
        Assert.Equal(Key, old.Stored);
    }

    // AC-6
    [Fact]
    public void TargetReadThrows_Failed_NothingWrittenOrRead()
    {
        FakeLicenceStore target = new FakeLicenceStore { ReadThrows = true };
        FakeLicenceStore old = new FakeLicenceStore(stored: Key);

        Assert.Equal(LicenceMoveOutcome.Failed, LicenceMove.Run(target, old));

        Assert.Empty(target.Writes);
        Assert.Equal(0, old.Reads);
        Assert.Equal(Key, old.Stored);
    }

    // AC-6
    [Fact]
    public void OldDeleteThrows_AfterAGoodWrite_MovedOldKept()
    {
        FakeLicenceStore target = new FakeLicenceStore();
        FakeLicenceStore old = new FakeLicenceStore(stored: Key) { DeleteThrows = true };

        Assert.Equal(LicenceMoveOutcome.MovedOldKept, LicenceMove.Run(target, old));

        Assert.Equal(Key, target.Stored);
        Assert.Equal(1, old.Deletes);
        Assert.Equal(Key, old.Stored);
    }

    // AC-6: no outcome's text holds the key.
    [Fact]
    public void NoOutcome_HoldsTheKey()
    {
        foreach (LicenceMoveOutcome outcome in Enum.GetValues<LicenceMoveOutcome>())
        {
            Assert.DoesNotContain("movedkey", outcome.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("CTX1", outcome.ToString(), StringComparison.Ordinal);
        }
    }
}
