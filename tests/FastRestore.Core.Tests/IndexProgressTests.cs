using System;
using FastRestore.Core.Engine;
using Xunit;

namespace FastRestore.Core.Tests;

public class IndexProgressTests
{
    [Fact]
    public void Parses_the_engine_line()
    {
        // As ArpeMSBackup 0.4.0 reports it on bakwide_xpress.bak.
        IndexProgress? p = IndexProgress.TryParse("progress {\"phase\":\"indexing\",\"bytes_done\":4093641184,\"bytes_total\":17343729664,\"files_done\":0,\"files_total\":1}");
        Assert.NotNull(p);
        Assert.Equal("indexing", p!.Phase);
        Assert.Equal(17_343_729_664, p.BytesTotal);
        Assert.Equal(0.236, p.Fraction!.Value, 3);
        Assert.StartsWith("Indexing the backup", p.Describe(TimeSpan.FromSeconds(10)));
        Assert.Contains("left", p.Describe(TimeSpan.FromSeconds(10)));
        // 4,093,641,184 bytes in 2 s: 1.9 GB/s.
        Assert.Equal("1.9 GB/s", p.Speed(TimeSpan.FromSeconds(2))!.Replace(',', '.'));
        Assert.Null(p.Speed(TimeSpan.FromMilliseconds(500)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("some driver warning")]
    [InlineData("progress not json")]
    public void Other_lines_are_not_progress(string? line) => Assert.Null(IndexProgress.TryParse(line));

    [Fact]
    public void Phases_without_a_total()
    {
        Assert.Null(new IndexProgress { Phase = "catalog" }.Fraction);
        Assert.Null(new IndexProgress { Phase = "indexing" }.Fraction);
        Assert.Equal("Reading the catalog of the backup...", new IndexProgress { Phase = "catalog" }.Describe(TimeSpan.Zero));
    }
}
