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

    public GitRepositoryTests()
    {
        Directory.CreateDirectory(_repositoryPath);

        using var repository = new Repository(Repository.Init(_repositoryPath));
        File.WriteAllText(Path.Combine(_repositoryPath, "README.md"), "test");
        Commands.Stage(repository, "README.md");
        repository.Commit("initial commit", Author, Author);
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

    public void Dispose()
    {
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
