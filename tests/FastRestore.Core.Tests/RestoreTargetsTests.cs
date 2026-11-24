using System.Linq;
using FastRestore.Core.Engine;
using FastRestore.Core.FastTransfer;
using FastRestore.Core.Restore;
using FastRestore.Core.Sql;
using Xunit;

namespace FastRestore.Core.Tests;

public class RestoreTargetsTests
{
    private static readonly ExistingObject[] Existing =
    {
        new("dbo", "Orders_restore_20261120", fromFastRestore: true),
        new("Sales", "Orders_restore_20261120", fromFastRestore: false),
    };

    [Fact]
    public void Target_states()
    {
        Assert.Equal(TargetState.ExistsFromFastRestore, RestoreTargets.StateOf("dbo", "ORDERS_restore_20261120", Existing));
        Assert.Equal(TargetState.ExistsOther, RestoreTargets.StateOf("sales", "Orders_restore_20261120", Existing));
        Assert.Equal(TargetState.Free, RestoreTargets.StateOf("dbo", "Orders_restore_20261121", Existing));
    }

    private static BackupTable Employee() => new()
    {
        Schema = "HumanResources",
        Name = "Employee",
        Columns = new[]
        {
            new BackupTableColumn { Name = "BusinessEntityID", Type = "int" },
            new BackupTableColumn { Name = "OrganizationNode", Type = "hierarchyid", Nullable = true },
            new BackupTableColumn { Name = "OrganizationLevel", Computed = true, Definition = "([OrganizationNode].[GetLevel]())", Nullable = true },
            new BackupTableColumn { Name = "Total", Type = "money", Computed = true, Persisted = true, Definition = "([BusinessEntityID]*(2))" },
        },
    };

    [Fact]
    public void Columns_of_a_backup_table()
    {
        var columns = RestoreTargets.ColumnsOf(Employee());
        Assert.Equal(new[] { "BusinessEntityID", "OrganizationNode", "OrganizationLevel", "Total" }, columns.Select(c => c.Name));
        Assert.True(columns[2].IsComputed);
        Assert.False(columns[3].IsComputed);

        string sql = TableDdl.CreateHeap("HumanResources", "Employee_restore_20261116", columns, "x");
        Assert.Contains("[OrganizationLevel] AS ([OrganizationNode].[GetLevel]()),", sql);
        Assert.Contains("[Total] money NOT NULL", sql);
        Assert.Null(RestoreTargets.Problem(Employee()));
    }

    [Fact]
    public void Problems()
    {
        Assert.NotNull(RestoreTargets.Problem(new BackupTable { UnsupportedColumns = "[{\"column\":\"j\",\"type\":\"json\"}]" }));
        Assert.NotNull(RestoreTargets.Problem(new BackupTable { Error = "refused" }));
        Assert.NotNull(RestoreTargets.Problem(new BackupTable { Columns = new[] { new BackupTableColumn { Name = "u", Type = "dbo.MyType" } } }));
    }

    [Fact]
    public void Targets_compare_instances_as_FastTransfer_names_them()
    {
        Assert.Equal(new RestoreTarget(@".\SS2025", "Sales"), new RestoreTarget(@"localhost\ss2025", "SALES"));
        Assert.NotEqual(new RestoreTarget(@"localhost\SS2025", "Sales"), new RestoreTarget(@"localhost\SS2025", "Sales_copy"));
        Assert.Equal(@"localhost\SS2025", new RestoreTarget(@"(local)\SS2025", "x").FastTransferServer);
    }

    [Fact]
    public void An_empty_suffix_only_for_another_database()
    {
        Assert.NotNull(RestoreNaming.CheckSuffix(""));
        Assert.Null(RestoreNaming.CheckSuffix("", allowEmpty: true));
        Assert.Equal("Orders", RestoreNaming.TargetName("Orders", "", new System.DateTime(2026, 11, 20), out var problem, allowEmptySuffix: true));
        Assert.Null(problem);
    }

    [Fact]
    public void Filegroup_and_compression_in_the_ddl()
    {
        var columns = new[] { new BackupColumn("Id", "int", false), new BackupColumn("Doc", "nvarchar(max)", true) };
        string sql = TableDdl.CreateHeap("dbo", "t", columns, "x", "ARCHIVE", TableCompression.Page);
        Assert.Contains(") ON [ARCHIVE] TEXTIMAGE_ON [ARCHIVE] WITH (DATA_COMPRESSION = PAGE);", sql);

        string noLob = TableDdl.CreateHeap("dbo", "t", new[] { new BackupColumn("Id", "int", false) }, "x", "ARCHIVE", TableCompression.Row);
        Assert.Contains(") ON [ARCHIVE] WITH (DATA_COMPRESSION = ROW);", noLob);

        // Columnstore: the index i0 in the same batch, right after the CREATE TABLE, before any row is loaded.
        string defaults = TableDdl.CreateHeap("dbo", "t", columns, "x", TableStorage.DefaultFilegroup, TableCompression.Columnstore).Replace("\r", string.Empty);
        Assert.Contains("    [Doc] nvarchar(max) NULL\n);\nCREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [dbo].[t];\n", defaults);
        Assert.DoesNotContain("DATA_COMPRESSION", defaults);
        Assert.True(defaults.IndexOf("COLUMNSTORE INDEX", System.StringComparison.Ordinal) < defaults.IndexOf("COMMIT TRANSACTION", System.StringComparison.Ordinal));
        Assert.Contains(") ON [ARCHIVE] TEXTIMAGE_ON [ARCHIVE];\nCREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [dbo].[t] ON [ARCHIVE];",
            TableDdl.CreateHeap("dbo", "t", columns, "x", "ARCHIVE", TableCompression.Columnstore).Replace("\r", string.Empty));

        Assert.Equal("CREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [dbo].[t] ON [ARCHIVE];", TableStorage.CreateColumnstore("dbo", "t", "ARCHIVE"));
        Assert.Equal("CREATE CLUSTERED COLUMNSTORE INDEX [i0] ON [dbo].[t];", TableStorage.CreateColumnstore("dbo", "t", TableStorage.DefaultFilegroup));
    }

    [Fact]
    public void Columnstore_refuses_some_types()
    {
        Assert.Null(TableStorage.ColumnstoreProblem(new[] { new BackupColumn("a", "int", false), new BackupColumn("b", "nvarchar(max)", true) }));
        string? problem = TableStorage.ColumnstoreProblem(new[] { new BackupColumn("a", "int", false), new BackupColumn("x", "xml", true), new BackupColumn("g", "geography", true) });
        Assert.Contains("x (xml)", problem);
        Assert.Contains("g (geography)", problem);
        Assert.Equal(TableCompression.Columnstore, TableStorage.ParseCompression("Columnstore"));
        Assert.Equal(TableCompression.Page, TableStorage.ParseCompression("PAGE"));
        Assert.Equal("ROW", TableStorage.Display(TableCompression.Row));
    }

    [Theory]
    [InlineData(null, -4)]
    [InlineData(0L, 1)]
    [InlineData(500L * 1024 * 1024 - 1, 1)]
    [InlineData(500L * 1024 * 1024, -4)]
    [InlineData(10L * 1024 * 1024 * 1024 - 1, -4)]
    [InlineData(10L * 1024 * 1024 * 1024, -3)]
    [InlineData(400L * 1024 * 1024 * 1024, -3)]
    public void Default_degree_from_the_size_of_the_data(long? dataBytes, int degree) => Assert.Equal(degree, ParallelDegree.Default(dataBytes));

    [Theory]
    [InlineData("1", 1)]
    [InlineData(" -4 ", -4)]
    [InlineData("-64", -64)]
    [InlineData("16", 16)]
    [InlineData("256", 256)]
    [InlineData("0", null)]
    [InlineData("-65", null)]
    [InlineData("257", null)]
    [InlineData("", null)]
    [InlineData("four", null)]
    [InlineData("1.5", null)]
    public void Degree_typed_in_the_grid(string text, int? degree)
    {
        Assert.Equal(degree, ParallelDegree.Parse(text, out string? problem));
        Assert.Equal(degree is null, problem is not null);
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "8.00 KB")]
    [InlineData(57, "456 KB")]
    [InlineData(4032, "31.5 MB")]
    public void Sizes_of_pages(long pages, string expected) =>
        Assert.Equal(expected, Sizes.Pages(pages).Replace(',', '.').Replace(' ', ' ').Replace(' ', ' '));

    [Theory]
    [InlineData("17.0.1000.7", "SQL Server 2025 (17.0.1000.7)")]
    [InlineData("15.0.4430", "SQL Server 2019 (15.0.4430)")]
    [InlineData("99.1.2", "99.1.2")]
    public void Sql_server_versions(string version, string expected) => Assert.Equal(expected, FastRestore.Core.Backups.SqlServerVersions.Describe(version));

    [Fact]
    public void Tables_json_round_trip()
    {
        var result = new TablesResult { Ok = true, BackupFinishDate = "2026-11-16 18:56:44", Tables = new[] { Employee() } };
        TablesResult back = TablesResult.FromJson(result.ToJson());
        Assert.Equal("Employee", back.Tables!.Single().Name);
        Assert.Equal("([OrganizationNode].[GetLevel]())", back.Tables[0].Columns[2].Definition);
        Assert.True(back.Tables[0].Columns[3].Persisted);
    }
}
