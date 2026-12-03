using System.Text.Json.Nodes;
using NovaCraft.Services;
using Xunit;

namespace NovaCraft.Tests;

public sealed class ProjectGalleryImageCatalogTests
{
    [Fact]
    public void FromModrinth_UsesProjectIconAndGalleryImages()
    {
        var project = JsonNode.Parse("""
        {
          "icon_url": "https://cdn.modrinth.com/data/test/icon.png",
          "gallery": [
            "https://cdn.modrinth.com/data/test/images/one.png",
            "https://cdn.modrinth.com/data/test/images/two.webp"
          ]
        }
        """);

        var images = ProjectGalleryImageCatalog.FromModrinth(project);

        Assert.Equal(3, images.Count);
        Assert.Equal("https://cdn.modrinth.com/data/test/icon.png", images[0].Uri.AbsoluteUri);
        Assert.Equal("https://cdn.modrinth.com/data/test/images/one.png", images[1].Uri.AbsoluteUri);
        Assert.Equal("https://cdn.modrinth.com/data/test/images/two.webp", images[2].Uri.AbsoluteUri);
    }

    [Fact]
    public void FromModrinth_SupportsObjectGalleryEntriesAndDeduplicates()
    {
        var project = JsonNode.Parse("""
        {
          "icon_url": "https://images.modrinth.com/data/test/icon.png",
          "gallery": [
            {
              "url": "https://cdn.modrinth.com/data/test/images/one.png",
              "title": "In-game screenshot"
            },
            {
              "url": "https://cdn.modrinth.com/data/test/images/one.png",
              "title": "Duplicate"
            }
          ]
        }
        """);

        var images = ProjectGalleryImageCatalog.FromModrinth(project);

        Assert.Equal(2, images.Count);
        Assert.Equal("In-game screenshot", images[1].Description);
    }

    [Fact]
    public void FromModrinth_RejectsForeignAndInsecureUrls()
    {
        var project = JsonNode.Parse("""
        {
          "icon_url": "https://attacker.example/icon.png",
          "gallery": [
            "http://cdn.modrinth.com/data/test/images/insecure.png",
            "https://cdn.modrinth.com.evil.example/image.png",
            "https://cdn.modrinth.com:8443/data/test/image.png",
            "https://cdn.modrinth.com/data/test/images/valid.png"
          ]
        }
        """);

        var images = ProjectGalleryImageCatalog.FromModrinth(project);

        var image = Assert.Single(images);
        Assert.Equal("https://cdn.modrinth.com/data/test/images/valid.png", image.Uri.AbsoluteUri);
    }

    [Fact]
    public void FromCurseForge_UsesLogoAndOriginalScreenshotUrls()
    {
        var project = JsonNode.Parse("""
        {
          "logo": {
            "url": "https://media.forgecdn.net/attachments/logo.png"
          },
          "screenshots": [
            {
              "url": "https://media.forgecdn.net/attachments/full-one.png",
              "thumbnailUrl": "https://media.forgecdn.net/attachments/thumb-one.png"
            },
            {
              "url": "https://media.forgecdn.net/attachments/full-two.png",
              "thumbnailUrl": "https://media.forgecdn.net/attachments/thumb-two.png"
            }
          ]
        }
        """);

        var images = ProjectGalleryImageCatalog.FromCurseForge(project);

        Assert.Equal(3, images.Count);
        Assert.Equal("https://media.forgecdn.net/attachments/logo.png", images[0].Uri.AbsoluteUri);
        Assert.Equal("https://media.forgecdn.net/attachments/full-one.png", images[1].Uri.AbsoluteUri);
        Assert.Equal("https://media.forgecdn.net/attachments/full-two.png", images[2].Uri.AbsoluteUri);
    }

    [Fact]
    public void FromCurseForge_RejectsUntrustedImageHosts()
    {
        var project = JsonNode.Parse("""
        {
          "logo": {
            "url": "https://media.forgecdn.net.attacker.example/logo.png"
          },
          "screenshots": [
            {
              "url": "https://attacker.example/screen.png",
              "thumbnailUrl": "http://media.forgecdn.net/attachments/insecure.png"
            },
            {
              "url": "https://media.forgecdn.net/attachments/safe.png"
            }
          ]
        }
        """);

        var image = Assert.Single(ProjectGalleryImageCatalog.FromCurseForge(project));
        Assert.Equal("https://media.forgecdn.net/attachments/safe.png", image.Uri.AbsoluteUri);
    }

    [Fact]
    public void FromModrinth_StopsAtConfiguredProjectImageLimit()
    {
        var gallery = new JsonArray();
        for (var index = 0; index < ProjectGalleryImageCatalog.MaximumImagesPerProject + 10; index++)
        {
            gallery.Add("https://cdn.modrinth.com/data/test/images/" + index + ".png");
        }

        var project = new JsonObject
        {
            ["icon_url"] = "https://cdn.modrinth.com/data/test/icon.png",
            ["gallery"] = gallery
        };

        var images = ProjectGalleryImageCatalog.FromModrinth(project);

        Assert.Equal(ProjectGalleryImageCatalog.MaximumImagesPerProject, images.Count);
    }
}
