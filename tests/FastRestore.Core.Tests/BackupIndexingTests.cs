using FastRestore.Core;
using FastRestore.Core.Backups;
using Xunit;

namespace FastRestore.Core.Tests;

public class BackupIndexingTests
{
    [Fact]
    public void FullRead_sets_the_driver_variable_and_FastIndex_removes_it()
    {
        Assert.Equal("ARPEMSBACKUP_INDEX_READ", BackupIndexingEnvironment.For(BackupIndexing.FullRead).Key);
        Assert.Equal("full", BackupIndexingEnvironment.For(BackupIndexing.FullRead).Value);
        Assert.Null(BackupIndexingEnvironment.For(BackupIndexing.FastIndex).Value);
    }

    [Theory]
    [InlineData("FullRead", BackupIndexing.FullRead)]
    [InlineData(" fullread ", BackupIndexing.FullRead)]
    [InlineData("FastIndex", BackupIndexing.FastIndex)]
    [InlineData("", BackupIndexing.FastIndex)]
    [InlineData(null, BackupIndexing.FastIndex)]
    [InlineData("something else", BackupIndexing.FastIndex)]
    public void Parse(string? value, BackupIndexing expected) => Assert.Equal(expected, BackupIndexingEnvironment.Parse(value));

    [Fact]
    public void About_tells_the_indexing()
    {
        var info = new AboutInfo { ExtensionVersion = "0.2.0", SsmsVersion = "22.0", Indexing = "FullRead (every page header read)" };
        Assert.Contains("Backup indexing  : FullRead (every page header read)", info.Diagnostics());
    }
}
