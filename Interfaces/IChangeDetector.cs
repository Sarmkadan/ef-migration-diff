#nullable enable
using EfMigrationDiff.Models;

namespace EfMigrationDiff.Interfaces;

/// <summary>
/// Contract for a detector that inspects the schema changes of a comparison and reports findings.
/// </summary>
/// <typeparam name="TFinding">The type of finding the detector produces.</typeparam>
/// <remarks>
/// Implementations are stateless with respect to a comparison: each call to <see cref="Detect"/>
/// works only on the supplied context. New detectors (index changes, data-loss warnings, ...)
/// implement this interface and do not need changes to the callers that consume their findings.
/// </remarks>
public interface IChangeDetector<TFinding>
{
    /// <summary>
    /// Inspects the schema changes in the context and returns the findings for them.
    /// </summary>
    /// <param name="context">The changes of both branches under comparison. Cannot be null.</param>
    /// <returns>
    /// The findings in the order the detector produced them. Returns an empty list when nothing is found.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="context"/> is null.</exception>
    IReadOnlyList<TFinding> Detect(ChangeDetectionContext context);
}
