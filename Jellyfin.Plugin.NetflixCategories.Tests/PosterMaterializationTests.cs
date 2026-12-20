using Jellyfin.Plugin.NetflixCategories.Engine;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Behaviour tests for the one idempotent poster-materialization discipline:
/// write to disk only when bytes differ, re-point the collection's Primary
/// image only when the file changed or the image does not already reference
/// it — so steady-state runs do no image work. Pure records only — no
/// Jellyfin types or mocks are involved.
/// </summary>
public class PosterMaterializationTests
{
    [Fact]
    public void Plan_WritesAndRepointsWhenNoFileExistsYet()
    {
        // First run for a collection: nothing is on disk, so the poster file
        // is written and the Primary image is pointed at it.
        var bytes = new byte[] { 1, 2, 3 };
        var imagePath = "/data/netflix-categories/new-releases.jpg";

        var plan = PosterMaterialization.Plan(imagePath, bytes, onDiskBytes: null, currentPrimaryImagePath: null);

        Assert.True(plan.WriteFile);
        Assert.True(plan.RepointPrimaryImage);
    }

    [Fact]
    public void Plan_PlansNoWorkWhenTheFileAndTheImageAlreadyMatch()
    {
        // Steady state: the file on disk already holds the desired bytes and
        // the collection's Primary image already references it — a second run
        // does no work.
        var bytes = new byte[] { 1, 2, 3 };
        var imagePath = "/data/netflix-categories/seed-3f2b1c.jpg";

        var plan = PosterMaterialization.Plan(imagePath, bytes, bytes, currentPrimaryImagePath: imagePath);

        Assert.False(plan.WriteFile);
        Assert.False(plan.RepointPrimaryImage);
    }

    [Fact]
    public void Plan_WritesAndRepointsWhenTheBytesDiffer()
    {
        // A plugin upgrade replaces the embedded tile: the bytes differ from
        // the copy on disk, so the file is re-written and the Primary image
        // is refreshed even though it already references the same path.
        var onDisk = new byte[] { 1, 2, 3 };
        var upgraded = new byte[] { 1, 2, 3, 4 };
        var imagePath = "/data/netflix-categories/new-releases.jpg";

        var plan = PosterMaterialization.Plan(imagePath, upgraded, onDisk, currentPrimaryImagePath: imagePath);

        Assert.True(plan.WriteFile);
        Assert.True(plan.RepointPrimaryImage);
    }

    [Fact]
    public void Plan_RepointsWhenTheCollectionHasNoPrimaryImageYet()
    {
        // The poster file is already in place, but the collection carries no
        // Primary image: point the image at the file without re-writing it.
        var bytes = new byte[] { 1, 2, 3 };
        var imagePath = "/data/netflix-categories/new-releases.jpg";

        var plan = PosterMaterialization.Plan(imagePath, bytes, bytes, currentPrimaryImagePath: null);

        Assert.False(plan.WriteFile);
        Assert.True(plan.RepointPrimaryImage);
    }

    [Fact]
    public void Plan_RepointsWhenThePrimaryImageStillPointsAtAnotherFile()
    {
        // The chain moved on to a different poster file (e.g. the Seed's own
        // poster replaced the default tile): the image does not yet reference
        // the new file, so it is re-pointed without re-writing the bytes.
        var bytes = new byte[] { 1, 2, 3 };
        var imagePath = "/data/netflix-categories/seed-3f2b1c.jpg";
        var previousPath = "/data/netflix-categories/default.jpg";

        var plan = PosterMaterialization.Plan(imagePath, bytes, bytes, currentPrimaryImagePath: previousPath);

        Assert.False(plan.WriteFile);
        Assert.True(plan.RepointPrimaryImage);
    }

    [Fact]
    public void Plan_DoesNotRepointWhenTheImageReferenceMatchesIgnoringCase()
    {
        // Path comparisons ignore case (as the adapter's file references do):
        // an image already referencing the file, in a different case, keeps
        // the steady state work-free.
        var bytes = new byte[] { 1, 2, 3 };
        var imagePath = "/data/netflix-categories/new-releases.jpg";
        var samePathDifferentCase = "/Data/Netflix-Categories/NEW-RELEASES.JPG";

        var plan = PosterMaterialization.Plan(imagePath, bytes, bytes, currentPrimaryImagePath: samePathDifferentCase);

        Assert.False(plan.WriteFile);
        Assert.False(plan.RepointPrimaryImage);
    }
}