namespace Jellyfin.Plugin.NetflixCategories.Engine;

/// <summary>
/// The work one poster materialization needs: whether the poster file must be
/// written and whether the collection's Primary image must be re-pointed.
/// Steady state — the file on disk already holds the desired bytes and the
/// Primary image already references it — plans no work at all, so
/// steady-state runs do no image work.
/// </summary>
/// <param name="WriteFile">Whether the poster file is missing or holds different bytes and must be written.</param>
/// <param name="RepointPrimaryImage">Whether the collection's Primary image must be re-pointed: the file changed, or the image does not already reference it.</param>
public sealed record PosterMaterializationPlan(bool WriteFile, bool RepointPrimaryImage);

/// <summary>
/// The one idempotent poster-materialization discipline, as pure decisions:
/// write to disk only when the bytes differ, and re-point the collection's
/// Primary image only when the file changed or the image does not already
/// reference it. Category tiles and Recommendation Collection posters (a
/// Seed's own poster, then TMDB, then Fanart.tv, then the default tile) all
/// route through these decisions; the adapter performs the file writes and
/// the Jellyfin calls. Pure — no Jellyfin types.
/// </summary>
public static class PosterMaterialization
{
    /// <summary>
    /// Plans the work one materialization needs: whether to write the poster
    /// file and whether to re-point the collection's Primary image. The file
    /// is written only when it is missing or holds different bytes; the image
    /// is re-pointed only when the file changed or the image does not already
    /// reference it (compared ignoring case, as file references are).
    /// </summary>
    /// <param name="imagePath">The poster file's path — where the bytes are written and the Primary image points.</param>
    /// <param name="desiredBytes">The poster bytes to materialize.</param>
    /// <param name="onDiskBytes">The bytes already on disk at <paramref name="imagePath"/>, or null when the file does not exist.</param>
    /// <param name="currentPrimaryImagePath">The path the collection's Primary image already references, or null when it has none.</param>
    /// <returns>The work this materialization needs.</returns>
    public static PosterMaterializationPlan Plan(
        string imagePath,
        byte[] desiredBytes,
        byte[]? onDiskBytes,
        string? currentPrimaryImagePath)
    {
        var writeFile = onDiskBytes is null || !onDiskBytes.AsSpan().SequenceEqual(desiredBytes);
        var repointPrimaryImage = writeFile
            || currentPrimaryImagePath is null
            || !currentPrimaryImagePath.Equals(imagePath, StringComparison.OrdinalIgnoreCase);
        return new PosterMaterializationPlan(writeFile, repointPrimaryImage);
    }
}