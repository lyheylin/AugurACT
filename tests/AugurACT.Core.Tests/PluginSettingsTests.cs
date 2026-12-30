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

        settings.SetBandWidth(Zone + " (Stages 1-5)", 20);

        Assert.Equal(20, settings.BandWidth(Zone));
        Assert.Equal(20, settings.BandWidth(Zone.ToLowerInvariant() + " (Stages 21-40)"));
        settings.SetBandWidth(Zone, 10);
        Assert.Equal(10, settings.BandWidth(Zone));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(UntoldStages.MaxBandSize + 1)]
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
            loaded.SetBandWidth("Third [Untold Heroic]", 3); // usable after loading
            Assert.Equal(3, loaded.BandWidth("Third [Untold Heroic]"));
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

    [Fact]
    public void OnlyUntoldZonesGetABand()
    {
        var stages = new UntoldStages();
        var reader = stages.NewReader();
        reader.Feed("(1797945000)[Tue Dec 22 21:10:00 2026] You have entered Shard of Hate [Raid].");
        reader.Feed(@"(1797945020)[Tue Dec 22 21:10:20 2026] \#FF0DF9The decision is unanimous! The stage has been set to 2!");

        Assert.Equal(2, stages.StageAt("Shard of Hate [Raid]", 1797945100));
        Assert.Equal("Shard of Hate [Raid]", stages.Label("Shard of Hate [Raid]", 1797945100));
    }

    [Fact]
    public void ThePageGetsTheBandFormatFromCore()
    {
        var json = HostMessages.ToJson(new PageConfigMessage());

        Assert.Contains("\"untoldBands\":{", json);
        Assert.Contains("\"rangeLabel\":\"Stages {first}-{last}\"", json);
        Assert.Contains($"\"maxWidth\":{UntoldStages.MaxBandSize}", json);
    }
}

