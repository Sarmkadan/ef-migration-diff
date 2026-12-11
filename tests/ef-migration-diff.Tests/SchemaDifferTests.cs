#nullable enable

using EfMigrationDiff.Models;
using EfMigrationDiff.Services;
using FluentAssertions;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Verifies the diff results produced by <see cref="SchemaDiffer"/>.
/// Changes are matched by <see cref="SchemaChange.Id"/> for added/removed/table diffs,
/// so tests reuse the same instances on both sides when they should be treated as shared.
/// </summary>
public class SchemaDifferTests
{
    private readonly SchemaDiffer _differ = new();

    [Fact]
    public void FindAdded_IdenticalLists_ReturnsEmpty()
    {
        var shared = new List<SchemaChange> { CreateChange("Users", "Email"), CreateChange("Orders", "Total") };

        var result = _differ.FindAdded(shared, shared);

        result.Should().BeEmpty();
    }

    [Fact]
    public void FindRemoved_IdenticalLists_ReturnsEmpty()
    {
        var shared = new List<SchemaChange> { CreateChange("Users", "Email"), CreateChange("Orders", "Total") };

        var result = _differ.FindRemoved(shared, shared);

        result.Should().BeEmpty();
    }

    [Fact]
    public void FindAdded_DisjointLists_ReturnsAllTargetChanges()
    {
        var sourceChange = CreateChange("Users", "Email");
        var targetA = CreateChange("Orders", "Total");
        var targetB = CreateChange("Products", "Sku");

        var result = _differ.FindAdded(new[] { sourceChange }, new[] { targetA, targetB });

        result.Should().BeEquivalentTo(new[] { targetA, targetB }, o => o.WithStrictOrdering());
    }

    [Fact]
    public void FindRemoved_DisjointLists_ReturnsAllSourceChanges()
    {
        var sourceA = CreateChange("Users", "Email");
        var sourceB = CreateChange("Orders", "Total");
        var targetChange = CreateChange("Products", "Sku");

        var result = _differ.FindRemoved(new[] { sourceA, sourceB }, new[] { targetChange });

        result.Should().BeEquivalentTo(new[] { sourceA, sourceB }, o => o.WithStrictOrdering());
    }

    [Fact]
    public void FindAdded_SameTableAndColumnDifferentChangeType_ReportsBothSidesBecauseIdsDiffer()
    {
        // FindAdded/FindRemoved match by Id, not by table/column/type, so two independently
        // created changes for the same column are reported as added and removed.
        var source = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.AddColumn) };
        var target = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.DropColumn) };

        _differ.FindAdded(source, target).Should().ContainSingle()
            .Which.ChangeType.Should().Be(SqlChangeType.DropColumn);
        _differ.FindRemoved(source, target).Should().ContainSingle()
            .Which.ChangeType.Should().Be(SqlChangeType.AddColumn);
    }

    [Fact]
    public void FindAdded_EqualFieldsWithDifferentIds_ReportsAsAdded()
    {
        var source = new List<SchemaChange> { CreateChange("Users", "Email") };
        var target = new List<SchemaChange> { CreateChange("Users", "Email") };

        _differ.FindAdded(source, target).Should().ContainSingle();
        _differ.FindRemoved(source, target).Should().ContainSingle();
    }

    [Fact]
    public void FindConflicting_TableNamesDifferInCase_NotReported()
    {
        // Table names are compared with ordinal (case-sensitive) equality, the same as DiffByTable.
        var source = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.AddColumn) };
        var target = new List<SchemaChange> { CreateChange("users", "Email", SqlChangeType.DropColumn) };

        _differ.FindConflicting(source, target).Should().BeEmpty();
    }

    [Fact]
    public void DiffByTable_TableNamesDifferInCase_TreatedAsDistinctTables()
    {
        var source = new List<SchemaChange> { CreateChange("Users", "Email") };
        var target = new List<SchemaChange> { CreateChange("users", "Email") };

        var result = _differ.DiffByTable(source, target);

        result.Should().HaveCount(2);
        result.Should().ContainKeys("Users", "users");
        result["Users"].SourceOnly.Should().ContainSingle();
        result["Users"].TargetOnly.Should().BeEmpty();
        result["users"].SourceOnly.Should().BeEmpty();
        result["users"].TargetOnly.Should().ContainSingle();
    }

    [Fact]
    public void FindConflicting_SameColumnDifferentChangeTypesOnBothSides_ReportsPair()
    {
        var sourceChange = CreateChange("Users", "Email", SqlChangeType.AddColumn);
        var targetChange = CreateChange("Users", "Email", SqlChangeType.DropColumn);

        var result = _differ.FindConflicting(new[] { sourceChange }, new[] { targetChange });

        result.Should().ContainSingle();
        result[0].Source.Should().BeSameAs(sourceChange);
        result[0].Target.Should().BeSameAs(targetChange);
    }

    [Fact]
    public void FindConflicting_SameColumnSameChangeType_NotReported()
    {
        var source = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.AddColumn) };
        var target = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.AddColumn) };

        _differ.FindConflicting(source, target).Should().BeEmpty();
    }

    [Fact]
    public void FindConflicting_DifferentColumnsOnSameTable_NotReported()
    {
        var source = new List<SchemaChange> { CreateChange("Users", "Email", SqlChangeType.AddColumn) };
        var target = new List<SchemaChange> { CreateChange("Users", "Name", SqlChangeType.DropColumn) };

        _differ.FindConflicting(source, target).Should().BeEmpty();
    }

    [Fact]
    public void FindConflicting_EmptyColumnName_NotReported()
    {
        var source = new List<SchemaChange> { CreateChange("Users", "", SqlChangeType.CreateTable) };
        var target = new List<SchemaChange> { CreateChange("Users", "", SqlChangeType.DropTable) };

        _differ.FindConflicting(source, target).Should().BeEmpty();
    }

    [Fact]
    public void DiffByTable_SharedAndOneSidedTables_CountsPerTable()
    {
        var sharedUsers = CreateChange("Users", "Email");
        var orderTotal = CreateChange("Orders", "Total");
        var userName = CreateChange("Users", "Name");
        var productSku = CreateChange("Products", "Sku");

        var source = new List<SchemaChange> { sharedUsers, orderTotal };
        var target = new List<SchemaChange> { sharedUsers, userName, productSku };

        var result = _differ.DiffByTable(source, target);

        result.Should().HaveCount(3);

        result["Users"].TableName.Should().Be("Users");
        result["Users"].SharedCount.Should().Be(1);
        result["Users"].SourceOnly.Should().BeEmpty();
        result["Users"].TargetOnly.Should().ContainSingle().Which.Should().BeSameAs(userName);

        result["Orders"].SharedCount.Should().Be(0);
        result["Orders"].SourceOnly.Should().ContainSingle().Which.Should().BeSameAs(orderTotal);
        result["Orders"].TargetOnly.Should().BeEmpty();

        result["Products"].SharedCount.Should().Be(0);
        result["Products"].SourceOnly.Should().BeEmpty();
        result["Products"].TargetOnly.Should().ContainSingle().Which.Should().BeSameAs(productSku);
    }

    [Fact]
    public void DiffByTable_TableOnlyInTarget_HasEmptySourceListAndZeroShared()
    {
        var target = new List<SchemaChange> { CreateChange("Products", "Sku"), CreateChange("Products", "Price") };

        var result = _differ.DiffByTable([], target);

        result.Should().ContainKey("Products");
        result["Products"].SourceOnly.Should().BeEmpty();
        result["Products"].TargetOnly.Should().HaveCount(2);
        result["Products"].SharedCount.Should().Be(0);
    }

    [Fact]
    public void DiffByTable_EmptyInputs_ReturnsEmptyDictionary()
    {
        var result = _differ.DiffByTable([], []);

        result.Should().BeEmpty();
    }

    [Fact]
    public void FindAdded_EmptyInputs_ReturnsEmpty()
    {
        _differ.FindAdded([], []).Should().BeEmpty();
        _differ.FindAdded([], [CreateChange("Users", "Email")]).Should().ContainSingle();
    }

    [Fact]
    public void FindRemoved_EmptyInputs_ReturnsEmpty()
    {
        _differ.FindRemoved([], []).Should().BeEmpty();
        _differ.FindRemoved([CreateChange("Users", "Email")], []).Should().ContainSingle();
    }

    [Fact]
    public void FindConflicting_EmptyInputs_ReturnsEmpty()
    {
        _differ.FindConflicting([], []).Should().BeEmpty();
    }

    [Fact]
    public void DiffByTable_NullSource_ThrowsArgumentNullException()
    {
        var act = () => _differ.DiffByTable(null!, []);

        act.Should().Throw<ArgumentNullException>().WithParameterName("source");
    }

    [Fact]
    public void DiffByTable_NullTarget_ThrowsArgumentNullException()
    {
        var act = () => _differ.DiffByTable([], null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("target");
    }

    [Fact]
    public void FindAdded_NullSource_ThrowsArgumentNullException()
    {
        var act = () => _differ.FindAdded(null!, []);

        act.Should().Throw<ArgumentNullException>().WithParameterName("source");
    }

    [Fact]
    public void FindAdded_NullTarget_ThrowsArgumentNullException()
    {
        var act = () => _differ.FindAdded([], null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("target");
    }

    [Fact]
    public void FindRemoved_NullSource_ThrowsArgumentNullException()
    {
        var act = () => _differ.FindRemoved(null!, []);

        act.Should().Throw<ArgumentNullException>().WithParameterName("source");
    }

    [Fact]
    public void FindRemoved_NullTarget_ThrowsArgumentNullException()
    {
        var act = () => _differ.FindRemoved([], null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("target");
    }

    [Fact]
    public void FindConflicting_NullSource_ThrowsArgumentNullException()
    {
        var act = () => _differ.FindConflicting(null!, []);

        act.Should().Throw<ArgumentNullException>().WithParameterName("source");
    }

    [Fact]
    public void FindConflicting_NullTarget_ThrowsArgumentNullException()
    {
        var act = () => _differ.FindConflicting([], null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("target");
    }

    private static SchemaChange CreateChange(
        string table,
        string column,
        SqlChangeType type = SqlChangeType.AddColumn)
    {
        return new SchemaChange("20260101000000_Test", type, "ALTER TABLE")
        {
            TableName = table,
            ColumnName = column
        };
    }
}
