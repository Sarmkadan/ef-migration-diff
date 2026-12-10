#nullable enable
using EfMigrationDiff.Caching;
using FluentAssertions;

namespace EfMigrationDiff.Tests;

/// <summary>
/// Tests for the CacheService class, focusing on expiration and concurrent access.
/// </summary>
public class CacheServiceTests
{
    /// <summary>
    /// Verifies that TryGet on an entry whose 1 ms TTL has elapsed returns false instead of throwing.
    /// </summary>
    [Fact]
    public void TryGet_ExpiredEntry_ReturnsFalseWithoutThrowing()
    {
        // Arrange
        using var cache = new CacheService();
        cache.Set("key", "value", TimeSpan.FromMilliseconds(1));
        Thread.Sleep(20);

        // Act
        var found = cache.TryGet<string>("key", out var value);

        // Assert
        found.Should().BeFalse();
        value.Should().BeNull();
    }

    /// <summary>
    /// Verifies that TryGet removes an expired entry when it is read.
    /// </summary>
    [Fact]
    public void TryGet_ExpiredEntry_RemovesEntryFromCache()
    {
        // Arrange
        using var cache = new CacheService();
        cache.Set("key", "value", TimeSpan.FromMilliseconds(1));
        Thread.Sleep(20);
        cache.GetStatistics().TotalEntries.Should().Be(1);

        // Act
        cache.TryGet<string>("key", out _);

        // Assert
        cache.GetStatistics().TotalEntries.Should().Be(0);
    }

    /// <summary>
    /// Verifies that GetOrDefault returns the supplied default when the key has expired.
    /// </summary>
    [Fact]
    public void GetOrDefault_ExpiredKey_ReturnsDefault()
    {
        // Arrange
        using var cache = new CacheService();
        cache.Set("key", "value", TimeSpan.FromMilliseconds(1));
        Thread.Sleep(20);

        // Act
        var result = cache.GetOrDefault<string>("key", "fallback");

        // Assert
        result.Should().Be("fallback");
    }

    /// <summary>
    /// Verifies that concurrent TryGet and Set calls, including reads of expiring entries, do not throw.
    /// </summary>
    [Fact]
    public async Task TryGetAndSet_ConcurrentAccess_DoesNotThrow()
    {
        // Arrange
        using var cache = new CacheService();
        const int taskCount = 8;
        const int iterations = 500;

        // Act
        var tasks = Enumerable.Range(0, taskCount).Select(taskId => Task.Run(() =>
        {
            for (var i = 0; i < iterations; i++)
            {
                var key = $"key-{i % 16}";
                var expiration = i % 3 == 0 ? TimeSpan.FromMilliseconds(1) : (TimeSpan?)null;
                cache.Set(key, i, expiration);
                cache.TryGet<int>(key, out _);
                cache.TryGet<int>($"key-{(i + taskId) % 16}", out _);
            }
        }));

        var act = async () => await Task.WhenAll(tasks);

        // Assert
        await act.Should().NotThrowAsync();
    }
}
