using EfMigrationDiff.Repositories;
using FluentAssertions;
using LibGit2Sharp;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Exercises <see cref="GitRepository"/> against a throwaway repository created with LibGit2Sharp.
/// </summary>
public sealed class GitRepositoryTests : IDisposable
{
    private static readonly Signature Author =
        new("ef-migration-diff tests", "tests@example.invalid", DateTimeOffset.UnixEpoch);

    private readonly string _repositoryPath = Path.Combine(
        Path.GetTempPath(),
        $"ef-migration-diff-gitrepo-{Guid.NewGuid():N}");

    private readonly Repository _repository;

    public GitRepositoryTests()
    {
        Directory.CreateDirectory(_repositoryPath);

        _repository = new Repository(Repository.Init(_repositoryPath));
        _repository.Refs.UpdateTarget("HEAD", "refs/heads/main");
        CommitFile("README.md", "test", "initial commit");
    }

    [Fact]
    public void Dispose_CalledTwice_ShouldNotThrow()
    {
        var sut = new GitRepository(_repositoryPath);
        sut.Initialize().Should().BeTrue();

        var act = () =>
        {
            sut.Dispose();
            sut.Dispose();
        };

        act.Should().NotThrow();
    }

    [Fact]
    public void GetBranch_MissingBranch_ShouldReturnNull()
    {
        using var sut = new GitRepository(_repositoryPath);
        sut.Initialize().Should().BeTrue();

        var branch = sut.GetBranch("branch-that-does-not-exist");

        branch.Should().BeNull();
    }

    [Fact]
    public void Initialize_MissingDirectory_ShouldReturnFalse()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"ef-migration-diff-missing-{Guid.NewGuid():N}");
        using var sut = new GitRepository(missingPath);

        sut.Initialize().Should().BeFalse();
    }

    [Fact]
    public void Initialize_RepositoryPath_ShouldReturnTrue()
    {
        using var sut = new GitRepository(_repositoryPath);

        sut.Initialize().Should().BeTrue();
    }

    [Fact]
    public void GetAllBranches_MainAndFeature_ShouldReportTipShas()
    {
        _repository.CreateBranch("feature");
        Checkout("feature");
        var featureTip = CommitFile("feature.txt", "feature", "feature commit").Sha;
        Checkout("main");
        var mainTip = _repository.Head.Tip.Sha;

        using var sut = OpenRepository();

        var tips = sut.GetAllBranches().ToDictionary(b => b.BranchName, b => b.CommitHash);
        tips.Should().ContainKey("main").WhoseValue.Should().Be(mainTip);
        tips.Should().ContainKey("feature").WhoseValue.Should().Be(featureTip);
    }

    [Fact]
    public void GetCommitsBetween_FeatureAheadOfMain_ShouldReturnOnlyFeatureCommits()
    {
        _repository.CreateBranch("feature");
        Checkout("feature");
        var first = CommitFile("feature-one.txt", "1", "feature 1").Sha;
        var second = CommitFile("feature-two.txt", "2", "feature 2").Sha;
        Checkout("main");
        CommitFile("main-only.txt", "m", "main only");

        using var sut = OpenRepository();

        sut.GetCommitsBetween("feature", "main").Should().BeEquivalentTo(new[] { first, second });
    }

    [Fact]
    public void GetCommitsBetween_MoreThanOneHundredCommits_ShouldCapAtOneHundred()
    {
        _repository.CreateBranch("feature");
        Checkout("feature");
        for (var i = 0; i < 105; i++)
            CommitFile("feature-log.txt", i.ToString(), $"feature {i}");
        Checkout("main");

        using var sut = OpenRepository();

        var commits = sut.GetCommitsBetween("feature", "main");
        commits.Should().HaveCount(100);
        commits.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("migrations")]
    [InlineData("MIGRATIONS")]
    public void GetChangedFiles_PathFilter_ShouldMatchCaseInsensitively(string pathFilter)
    {
        CreateFeatureBranchWithChanges();

        using var sut = OpenRepository();

        sut.GetChangedFiles("feature", "main", pathFilter)
            .Should().ContainSingle()
            .Which.Should().Be("Migrations/20250101_AddUsers.cs");
    }

    [Fact]
    public void GetChangedFiles_ModifiedAndAddedFiles_ShouldReportEachPathOnce()
    {
        CreateFeatureBranchWithChanges();

        using var sut = OpenRepository();

        var files = sut.GetChangedFiles("feature", "main");
        files.Should().BeEquivalentTo(new[] { "README.md", "Migrations/20250101_AddUsers.cs", "docs/notes.md" });
        files.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void GetFileContent_ExistingPathAtCommit_ShouldReturnUtf8TextOfThatCommit()
    {
        _repository.CreateBranch("feature");
        Checkout("feature");
        var first = CommitFile("notes.txt", "первая версия ✓", "first").Sha;
        var second = CommitFile("notes.txt", "second version", "second").Sha;
        Checkout("main");

        using var sut = OpenRepository();

        sut.GetFileContent(first, "notes.txt").Should().Be("первая версия ✓");
        sut.GetFileContent(second, "notes.txt").Should().Be("second version");
    }

    [Fact]
    public void GetFileContent_MissingPath_ShouldReturnNull()
    {
        var head = _repository.Head.Tip.Sha;

        using var sut = OpenRepository();

        sut.GetFileContent(head, "does-not-exist.txt").Should().BeNull();
    }

    [Fact]
    public void ListFiles_NonRecursive_ShouldReturnOnlyDirectChildBlobs()
    {
        var head = CommitNestedMigrations();

        using var sut = OpenRepository();

        sut.ListFiles(head, "Migrations").Should().BeEquivalentTo(new[]
        {
            "Migrations/20240101_Init.cs",
            "Migrations/20240101_Init.Designer.cs",
            "Migrations/AppDbModelSnapshot.cs"
        });
    }

    [Fact]
    public void ListFiles_Recursive_ShouldReturnBlobsAtEveryDepthWithForwardSlashes()
    {
        var head = CommitNestedMigrations();

        using var sut = OpenRepository();

        var files = sut.ListFiles(head, "Migrations", recursive: true);

        files.Should().BeEquivalentTo(new[]
        {
            "Migrations/20240101_Init.cs",
            "Migrations/20240101_Init.Designer.cs",
            "Migrations/AppDbModelSnapshot.cs",
            "Migrations/2024/20240601_AddUsers.cs",
            "Migrations/Identity/20240701_AddRoles.cs",
            "Migrations/Identity/IdentityModelSnapshot.cs"
        });
        files.Should().OnlyContain(path => !path.Contains('\\'));
    }

    [Fact]
    public void ListFiles_RecursiveFromSubfolder_ShouldReturnOnlyPathsBelowThatFolder()
    {
        var head = CommitNestedMigrations();

        using var sut = OpenRepository();

        sut.ListFiles(head, "Migrations/Identity", recursive: true).Should().BeEquivalentTo(new[]
        {
            "Migrations/Identity/20240701_AddRoles.cs",
            "Migrations/Identity/IdentityModelSnapshot.cs"
        });
    }

    [Fact]
    public void ListFiles_MissingDirectory_ShouldReturnEmptyWhenRecursive()
    {
        var head = CommitNestedMigrations();

        using var sut = OpenRepository();

        sut.ListFiles(head, "NoSuchFolder", recursive: true).Should().BeEmpty();
    }

    [Fact]
    public void IsClean_UntrackedFileWritten_ShouldFlipToFalse()
    {
        using var sut = OpenRepository();
        sut.IsClean().Should().BeTrue();

        File.WriteAllText(Path.Combine(_repositoryPath, "untracked.txt"), "scratch");

        sut.IsClean().Should().BeFalse();
    }

    private GitRepository OpenRepository()
    {
        var sut = new GitRepository(_repositoryPath);
        sut.Initialize().Should().BeTrue();
        return sut;
    }

    private void Checkout(string branchName)
    {
        Commands.Checkout(_repository, _repository.Branches[branchName]);
    }

    private Commit CommitFile(string relativePath, string content, string message)
    {
        var fullPath = Path.Combine(_repositoryPath, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        Commands.Stage(_repository, relativePath);
        return _repository.Commit(message, Author, Author);
    }

    /// <summary>
    /// Creates a "feature" branch that modifies README.md and adds a migration and a doc file, then returns to main.
    /// </summary>
    private void CreateFeatureBranchWithChanges()
    {
        _repository.CreateBranch("feature");
        Checkout("feature");
        CommitFile("README.md", "changed", "modify readme");
        CommitFile("Migrations/20250101_AddUsers.cs", "class AddUsers {}", "add migration");
        CommitFile("docs/notes.md", "notes", "add notes");
        Checkout("main");
    }

    /// <summary>
    /// Commits a flat migrations folder plus per-DbContext and per-year subfolders on main, and returns the new tip sha.
    /// </summary>
    private string CommitNestedMigrations()
    {
        CommitFile("Migrations/20240101_Init.cs", "class Init {}", "add init migration");
        CommitFile("Migrations/20240101_Init.Designer.cs", "class InitDesigner {}", "add init designer");
        CommitFile("Migrations/AppDbModelSnapshot.cs", "class AppDbSnapshot {}", "add app snapshot");
        CommitFile("Migrations/2024/20240601_AddUsers.cs", "class AddUsers {}", "add users migration");
        CommitFile("Migrations/Identity/20240701_AddRoles.cs", "class AddRoles {}", "add roles migration");
        CommitFile("Migrations/Identity/IdentityModelSnapshot.cs", "class IdentitySnapshot {}", "add identity snapshot");
        return _repository.Head.Tip.Sha;
    }

    public void Dispose()
    {
        _repository.Dispose();

        if (!Directory.Exists(_repositoryPath))
            return;

        try
        {
            // Git pack and index files can be read-only; clear the attribute so the tree can be removed.
            foreach (var file in Directory.EnumerateFiles(_repositoryPath, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_repositoryPath, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a temp directory; the OS removes it eventually.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of a temp directory; the OS removes it eventually.
        }
    }
}
