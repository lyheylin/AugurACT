using AugurACT.Core.Effects;
using AugurACT.Core.EventTexts;
using AugurACT.Core.Mechanics;

namespace AugurACT.Core.Tests;

// Exports (.aug): the picked encounters in the places they were picked in, with their images; import replaces the
// encounters data with one, keeping the blacklist.
public class EncounterExportTests
{
    private static readonly DateTime Day1 = new(2026, 12, 15);

    // Venril in Unorganized and Raids, Trakanon in Raids, Seru in Unorganized; Venril has an effect with an image.
    private static EncounterStore Recorded()
    {
        var store = new EncounterStore();
        store.Update("Kunark", new[] { "Venril" }, new[] { "A drake" }, Array.Empty<BarrageCast>(), Day1);
        store.Update("Kunark", new[] { "Trakanon" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1);
        store.Update("Luclin", new[] { "Seru" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1);
        store.CreateFolder("Raids");
        store.CreateFolder("Empty");
        store.Place("Kunark", "Venril", "", "Raids", copy: true);
        store.Place("Kunark", "Trakanon", "", "Raids", copy: false);
        store.Encounters.Single(e => e.Name == "Venril").Effects.Add(new EffectRecord { Name = "Burn", Kind = "detrimental", Icon = "icon.png", Screenshots = { "shot.png" } });
        store.Blacklist.Add(new EventTextRecord { Kind = "emote", Text = "Heroic Surge" });
        return store;
    }

    private static byte[]? Read(string name) => name == "icon.png" ? new byte[] { 1, 2, 3 } : null;

    private static ExportPick Pick(string place, string zone, string name) => new() { Place = place, Zone = zone, Name = name };

    [Fact]
    public void AnEncounterIsExportedOnlyInThePlacesItWasPickedIn()
    {
        var store = Recorded();
        var export = EncounterExport.Create(store, new[] { Pick("Raids", "Kunark", "Venril"), Pick("", "Luclin", "Seru") }, " Raid night ", Day1, Read);

        Assert.Equal("AugurACT encounters export", export.Format);
        Assert.Equal("Raid night", export.Name);
        Assert.Equal("2026-12-15", export.Exported);
        Assert.Equal(new[] { "Raids" }, export.Folders);
        Assert.Equal(new[] { "Venril", "Seru" }, export.Encounters.Select(e => e.Name));
        Assert.Equal(new[] { "Raids" }, export.Encounters[0].Places);
        Assert.Equal(new[] { "" }, export.Encounters[1].Places);
        // The store's own record keeps its places.
        Assert.Equal(new[] { "", "Raids" }, store.Encounters.Single(e => e.Name == "Venril").Places);

        // Its images come along, when they can be read.
        Assert.Equal("icon.png", Assert.Single(export.Images).Name);
        Assert.Equal("AQID", export.Images[0].Data);

        // Picks that no longer exist are skipped; with none left, there's nothing to export.
        Assert.Throws<ArgumentException>(() => EncounterExport.Create(store, new[] { Pick("Empty", "Kunark", "Venril"), Pick("", "Gone", "Nobody") }, "x", Day1, Read));
    }

    [Fact]
    public void AnExportReadsBackAndReplacesTheDataKeepingTheBlacklist()
    {
        var store = Recorded();
        var text = EncounterExport.Create(store, null, "All", Day1, Read).ToJson();
        Assert.Contains("\"format\": \"AugurACT encounters export\"", text);

        var export = EncounterExport.Parse(text);
        Assert.Equal(3, export.Encounters.Count);
        Assert.Equal(new[] { "Raids", "Empty" }, export.Folders); // all of it, empty folders too

        var other = new EncounterStore();
        other.Blacklist.Add(new EventTextRecord { Kind = "say", Text = "Mine" });
        var saved = new List<byte[]>();
        var imported = export.ToStore(other, bytes =>
        {
            saved.Add(bytes);
            return "0123456789abcdef0123456789abcdef.png";
        });

        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(saved));
        Assert.Equal("Mine", Assert.Single(imported.Blacklist).Text);
        var burn = imported.Encounters.Single(e => e.Name == "Venril").Effects.Single();
        Assert.Equal("0123456789abcdef0123456789abcdef.png", burn.Icon);
        Assert.Equal(new[] { "shot.png" }, burn.Screenshots); // not in the export: left as it was

        // Saved and loaded again, it's the encounters data.
        var path = Path.Combine(Path.GetTempPath(), "augur-import-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            imported.Save(path);
            var loaded = EncounterStore.Load(path);
            Assert.Equal(new[] { "Raids", "Empty" }, loaded.Folders);
            Assert.Equal(new[] { "", "Raids" }, loaded.Encounters.Single(e => e.Name == "Venril").Places);
            Assert.Equal("A drake", loaded.Encounters.Single(e => e.Name == "Venril").Adds.Single().Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExportingEverythingKeepsEmptyFoldersAndWorksWithNothingInIt()
    {
        var store = new EncounterStore();
        store.CreateFolder("Planned");
        var backup = EncounterExport.Parse(EncounterExport.Create(store, null, "Before import", Day1, Read).ToJson());

        Assert.Empty(backup.Encounters);
        Assert.Equal(new[] { "Planned" }, backup.Folders);
        Assert.Equal(new[] { "Planned" }, backup.ToStore(new EncounterStore(), _ => "").Folders);

        // Picked by hand, though, an export needs something in it.
        Assert.Throws<ArgumentException>(() => EncounterExport.Create(store, Array.Empty<ExportPick>(), "x", Day1, Read));
    }

    [Fact]
    public void ImportFromAddsThePickedEncountersMakesFoldersAndReplacesOnesItHas()
    {
        // The export: Venril (Raids and Unorganized), Trakanon (Raids), Seru (Unorganized), all with this export's look.
        var source = Recorded();
        source.Encounters.Single(e => e.Name == "Venril").Adds.Add(new NpcRecord { Name = "A new drake" });
        var export = EncounterExport.Parse(EncounterExport.Create(source, null, "Shared", Day1, Read).ToJson());

        // Mine: Venril in Unorganized and a folder "raids", and Vox, which the export doesn't have.
        var mine = new EncounterStore();
        mine.Update("Kunark", new[] { "Venril" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1);
        mine.Update("Velious", new[] { "Vox" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1);
        mine.CreateFolder("raids");
        mine.Place("Kunark", "Venril", "", "raids", copy: true);
        mine.CreateFolder("Mine");
        mine.Place("Kunark", "Venril", "", "Mine", copy: false);

        var result = export.MergeInto(mine, new[] { Pick("Raids", "Kunark", "Venril"), Pick("Raids", "kunark", "trakanon") }, _ => "saved.png");

        Assert.Equal(new[] { "Trakanon" }, result.Added);
        Assert.Equal(new[] { "Venril" }, result.Replaced);
        Assert.Equal(0, result.FoldersCreated); // "Raids" is my "raids"
        Assert.Equal(new[] { "raids", "Mine" }, mine.Folders);
        var venril = mine.Encounters.Single(e => e.Name == "Venril");
        Assert.Equal(2, venril.Adds.Count); // the export's version
        Assert.Equal("saved.png", venril.Effects.Single().Icon);
        Assert.Equal(new[] { "raids", "Mine" }, venril.Places); // where it was, and where it was picked
        Assert.Equal(new[] { "raids" }, mine.Encounters.Single(e => e.Name == "Trakanon").Places);
        Assert.Contains(mine.Encounters, e => e.Name == "Vox"); // untouched
        Assert.DoesNotContain(mine.Encounters, e => e.Name == "Seru"); // not picked

        // A folder I don't have is made.
        var other = new EncounterStore();
        Assert.Equal(1, export.MergeInto(other, new[] { Pick("Raids", "Kunark", "Trakanon") }, _ => "").FoldersCreated);
        Assert.Equal(new[] { "Raids" }, other.Folders);

        Assert.Throws<ArgumentException>(() => export.MergeInto(other, new[] { Pick("Nowhere", "Kunark", "Venril") }, _ => ""));
    }

    [Theory]
    [InlineData("""{"encounters":[]}""", "isn't an AugurACT export")]
    [InlineData("not json", "couldn't be read")]
    [InlineData("""{"format":"AugurACT encounters export","version":99}""", "newer AugurACT")]
    public void OtherFilesAreRefused(string text, string message)
    {
        Assert.Contains(message, Assert.Throws<ArgumentException>(() => EncounterExport.Parse(text)).Message);
    }
}
