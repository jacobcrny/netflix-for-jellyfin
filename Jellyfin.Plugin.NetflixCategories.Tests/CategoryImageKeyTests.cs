using Jellyfin.Plugin.NetflixCategories.Configuration;

namespace Jellyfin.Plugin.NetflixCategories.Tests;

/// <summary>
/// Ties the default Categories' names to their <see cref="CategoryImages"/> keys:
/// every default Category must resolve to a dedicated embedded tile, never a
/// silent fall back to the default image. Renaming a default Category without
/// renaming its image key fails here loudly instead of losing the tile at build
/// time.
/// </summary>
public class CategoryImageKeyTests
{
    [Fact]
    public void EveryDefaultCategory_ResolvesToADedicatedEmbeddedImage()
    {
        foreach (var category in CategoryDefinition.GetDefaults())
        {
            var key = CategoryImages.GetKeyForCategory(category.Name);

            Assert.True(
                key != CategoryImages.DefaultImageKey,
                $"Default Category '{category.Name}' has no dedicated image key in CategoryImages; it would silently fall back to the default tile.");

            Assert.NotEmpty(CategoryImages.GetImageBytes(key));
        }
    }
}
