using AugurACT.Core.Encounters;
using AugurACT.Core.Host;

namespace AugurACT.Core.Tests;

public class PluginSettingsTests
{
    private const string Zone = "Keramos Caverns: Primordial Strata [Untold Heroic]";

    [Fact]
    public void ADungeonsBandWidthIsKeptByItsZoneWithoutTheBand()
    {
        var settings = new PluginSettings();
        Assert.Null(settings.BandWidth(Zone));
        Assert.Equal(UntoldStages.DefaultBandSize, settings.BandWidthOrDefault(Zone));

        Assert.True(settings.SetBandWidth(Zone + " (Stages 1-5)", 20));

        Assert.Equal(20, settings.BandWidth(Zone));
        Assert.Equal(20, settings.BandWidth(Zone.ToLowerInvariant() + " (Stages 21-40)"));
        Assert.False(settings.SetBandWidth(Zone, 20));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(PluginSettings.MaxBandWidth + 1)]
    public void AWidthOutOfRangeIsRefused(int width)
    {
        Assert.Throws<ArgumentException>(() => new PluginSettings().SetBandWidth(Zone, width));
    }

    [Fact]
    public void SavesAndLoads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"augur-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new PluginSettings();
            settings.SetBandWidth(Zone, 5);
            settings.SetBandWidth("Another Place [Untold Raid]", 20);
            settings.Save(path);

            var loaded = PluginSettings.Load(path);

            Assert.Equal((5, 20), (loaded.BandWidth(Zone), loaded.BandWidth("Another Place [Untold Raid]")));
            Assert.Contains("\"untoldBands\"", File.ReadAllText(path));
            Assert.True(loaded.SetBandWidth("Third [Untold Heroic]", 3)); // usable after loading
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AMissingFileIsEmptySettings()
    {
        Assert.Null(PluginSettings.Load(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json")).BandWidth(Zone));
    }

    [Fact]
    public void UntoldZonesAreKnownByTheirTag()
    {
        Assert.True(UntoldStages.IsUntold(Zone));
        Assert.True(UntoldStages.IsUntold("Somewhere [Untold Raid] (Stages 1-20)"));
        Assert.False(UntoldStages.IsUntold("Shard of Hate [Raid]"));
    }

    [Fact]
    public void LabelsUseTheDungeonsWidth()
    {
        var stages = new UntoldStages();
        var reader = stages.NewReader();
        reader.Feed($"(1797945000)[Tue Dec 22 21:10:00 2026] You have entered {Zone}.");
        reader.Feed(@"(1797945020)[Tue Dec 22 21:10:20 2026] \#FF0DF9The decision is unanimous! The stage has been set to 23!");

        Assert.Equal($"{Zone} (Stages 21-25)", stages.Label(Zone, 1797945100));
        Assert.Equal($"{Zone} (Stages 21-40)", stages.Label(Zone, 1797945100, 20));
    }
}
