using FastRestore.Core;
using Xunit;

namespace FastRestore.Core.Tests;

public class ObjectExplorerNodeTests
{
    [Fact]
    public void Table_node()
    {
        var node = ObjectExplorerNode.FromNavigationContext(
            "Server[@Name='SRV01\\SQL2022']/Database[@Name='Sales']/Table[@Name='Orders' and @Schema='dbo']");

        Assert.Equal(NodeKind.Table, node.Kind);
        Assert.Equal("SRV01\\SQL2022", node.Server);
        Assert.Equal("Sales", node.Database);
        Assert.Equal("dbo", node.Schema);
        Assert.Equal("Orders", node.Table);
    }

    [Fact]
    public void Database_node()
    {
        var node = ObjectExplorerNode.FromNavigationContext("Server[@Name='localhost']/Database[@Name='Sales']");

        Assert.Equal(NodeKind.Database, node.Kind);
        Assert.Equal("Sales", node.Database);
        Assert.Null(node.Table);
    }

    [Fact]
    public void Quotes_slashes_and_brackets_inside_names()
    {
        var node = ObjectExplorerNode.FromNavigationContext(
            "Server[@Name='srv']/Database[@Name='a/b]c']/Table[@Name='O''Brien and co' and @Schema='x''y']");

        Assert.Equal(NodeKind.Table, node.Kind);
        Assert.Equal("a/b]c", node.Database);
        Assert.Equal("O'Brien and co", node.Table);
        Assert.Equal("x'y", node.Schema);
    }

    [Fact]
    public void Attribute_order_does_not_matter()
    {
        var node = ObjectExplorerNode.FromNavigationContext(
            "Server[@Name='srv']/Database[@Name='db']/Table[@Schema='sales' and @Name='t']");

        Assert.Equal("sales", node.Schema);
        Assert.Equal("t", node.Table);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Server[@Name='srv']/Database[@Name='db']/Table[@Name='t' and @Schema='dbo']/Column[@Name='c']")]
    [InlineData("Server[@Name='srv']/Database[@Name='db']/View[@Name='v' and @Schema='dbo']")]
    [InlineData("Server[@Name='srv']/Database[@Name='db")]
    [InlineData("Server[@Name='srv']/Database[@Name='db']/Table[@Name='t']")]
    public void Anything_else_is_unknown(string? context)
    {
        Assert.Equal(NodeKind.Unknown, ObjectExplorerNode.FromNavigationContext(context).Kind);
    }

    [Theory]
    [InlineData("SRV01", "srv01", true)]
    [InlineData("SRV01", "SRV01.corp.local", true)]
    [InlineData("SRV01", "SRV02", false)]
    [InlineData(null, "SRV01", false)]
    [InlineData("", "", false)]
    public void Same_machine(string? sqlHost, string? local, bool expected)
    {
        Assert.Equal(expected, MachineNames.IsSameMachine(sqlHost, local));
    }
}
