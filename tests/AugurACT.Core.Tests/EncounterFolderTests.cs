using AugurACT.Core.Host;
using AugurACT.Core.Mechanics;

namespace AugurACT.Core.Tests;

// Folders organize encounters; an encounter can be in several at once, and in Unorganized ("").
public class EncounterFolderTests
{
    private static readonly DateTime Day1 = new(2026, 11, 1);

    private static StoreEditResult Run(EncounterStore store, string json)
    {
        var type = HostMessages.ParseRequest(json)!.Type;
        Assert.True(StoreEditSet.TryGet(type, out var edit), $"no edit registered for {type}");
        return edit.Apply(json, store, Day1);
    }

    // Kunark: Venril and Trakanon; Luclin: Seru. All in Unorganized, as new encounters are.
    private static EncounterStore Recorded()
    {
        var store = new EncounterStore();
        foreach (var (zone, boss) in new[] { ("Kunark", "Venril"), ("Kunark", "Trakanon"), ("Luclin", "Seru") })
        {
            store.Update(zone, new[] { boss }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1);
        }

        return store;
    }

    private static string[] In(EncounterStore store, string place) =>
        store.Encounters.Where(e => e.Places.Contains(place)).Select(e => e.Name).ToArray();

    [Fact]
    public void FoldersAreCreatedRenamedOrderedAndChecked()
    {
        var store = Recorded();
        Assert.Equal("Folder Classic created.", Run(store, """{"type":"create-folder","folder":" Classic "}""").Notice);
        Run(store, """{"type":"create-folder","folder":"Expansions"}""");
        Assert.Equal(new[] { "Classic", "Expansions" }, store.Folders);

        Assert.Contains("already a folder", Assert.Throws<ArgumentException>(() => Run(store, """{"type":"create-folder","folder":"classic"}""")).Message);
        Assert.Contains("choose another name", Assert.Throws<ArgumentException>(() => Run(store, """{"type":"create-folder","folder":"Unorganized"}""")).Message);
        Assert.Contains("Give the folder a name", Assert.Throws<ArgumentException>(() => Run(store, """{"type":"create-folder","folder":"  "}""")).Message);

        Run(store, """{"type":"move-folder","folder":"Expansions","offset":-1}""");
        Assert.Equal(new[] { "Expansions", "Classic" }, store.Folders);

        Run(store, """{"type":"place-encounter","zone":"Kunark","name":"Venril","from":"","to":"Classic","copy":true}""");
        Run(store, """{"type":"rename-folder","folder":"classic","newName":"Kunark era"}""");
        Assert.Equal(new[] { "Expansions", "Kunark era" }, store.Folders);
        Assert.Equal(new[] { "", "Kunark era" }, store.Encounters.Single(e => e.Name == "Venril").Places);
        // Renaming to its own name in another case is fine; to another folder's name isn't.
        Run(store, """{"type":"rename-folder","folder":"Kunark era","newName":"KUNARK ERA"}""");
        Assert.Throws<ArgumentException>(() => Run(store, """{"type":"rename-folder","folder":"KUNARK ERA","newName":"expansions"}"""));
    }

    [Fact]
    public void MovingTakesItOutOfWhereItWasAndCopyingLeavesItThere()
    {
        var store = Recorded();
        store.CreateFolder("Expansions");
        store.CreateFolder("Raids");

        Assert.Equal("Venril moved to Expansions.", Run(store, """{"type":"place-encounter","zone":"Kunark","name":"Venril","from":"","to":"Expansions"}""").Notice);
        Assert.Equal(new[] { "Trakanon", "Seru" }, In(store, ""));
        Assert.Equal(new[] { "Venril" }, In(store, "Expansions"));

        Assert.Equal("Venril copied to Raids.", Run(store, """{"type":"place-encounter","zone":"Kunark","name":"Venril","from":"Expansions","to":"Raids","copy":true}""").Notice);
        Assert.Equal(new[] { "Expansions", "Raids" }, store.Encounters.Single(e => e.Name == "Venril").Places);

        // A whole zone: every encounter of it in that place (in Unorganized, only Trakanon is left of Kunark).
        Assert.Equal("1 encounter of Kunark copied to Raids.", Run(store, """{"type":"place-encounter","zone":"kunark","from":"","to":"Raids","copy":true}""").Notice);
        Assert.Equal(new[] { "Venril", "Trakanon" }, In(store, "Raids"));
        Assert.Equal("2 encounters of Kunark moved to Expansions.", Run(store, """{"type":"place-encounter","zone":"Kunark","from":"Raids","to":"Expansions"}""").Notice);
        Assert.Empty(In(store, "Raids"));
        Assert.Equal(new[] { "Venril", "Trakanon" }, In(store, "Expansions"));
        Assert.Throws<ArgumentException>(() => Run(store, """{"type":"place-encounter","zone":"Kunark","from":"Raids","to":"Raids"}"""));
        Assert.Throws<ArgumentException>(() => Run(store, """{"type":"place-encounter","zone":"Kunark","from":"","to":"Nowhere"}"""));
    }

    [Fact]
    public void RemovingFromOnePlaceKeepsTheOthersAndFromTheLastRemovesIt()
    {
        var store = Recorded();
        store.CreateFolder("Raids");
        store.Place("Kunark", "Venril", "", "Raids", copy: true);

        Assert.Equal("Venril removed from Raids.", Run(store, """{"type":"remove-encounter","zone":"Kunark","name":"Venril","place":"Raids"}""").Notice);
        Assert.Equal(new[] { "" }, store.Encounters.Single(e => e.Name == "Venril").Places);
        Assert.Equal("Venril removed from the encounters data.", Run(store, """{"type":"remove-encounter","zone":"Kunark","name":"Venril","place":""}""").Notice);
        Assert.DoesNotContain(store.Encounters, e => e.Name == "Venril");

        // Without a place, from everywhere.
        store.Place("Kunark", "Trakanon", "", "Raids", copy: true);
        Run(store, """{"type":"remove-encounter","zone":"Kunark","name":"Trakanon"}""");
        Assert.Equal(new[] { "Seru" }, store.Encounters.Select(e => e.Name));
    }

    [Fact]
    public void RemovingAFolderSendsWhatWasOnlyThereToUnorganized()
    {
        var store = Recorded();
        store.CreateFolder("Raids");
        store.Place("Kunark", "Venril", "", "Raids", copy: false);
        store.Place("Kunark", "Trakanon", "", "Raids", copy: true);

        Assert.Equal("Folder Raids removed; 1 encounter only in it went to Unorganized.", Run(store, """{"type":"remove-folder","folder":"Raids"}""").Notice);
        Assert.Empty(store.Folders);
        Assert.All(store.Encounters, e => Assert.Equal(new[] { "" }, e.Places));
    }

    [Fact]
    public void ArrowsInAPlaceMovePastTheNextEncounterShownThere()
    {
        var store = Recorded();
        store.Update("Kunark", new[] { "Talendor" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1);
        store.CreateFolder("Raids");
        store.Place("Kunark", "Venril", "", "Raids", copy: true);
        store.Place("Kunark", "Talendor", "", "Raids", copy: true);

        // In Raids, Talendor is right after Venril, though Trakanon is between them overall.
        Run(store, """{"type":"move-encounter","zone":"Kunark","name":"Talendor","offset":-1,"place":"Raids"}""");
        Assert.Equal(new[] { "Talendor", "Trakanon", "Venril", "Seru" }, store.Encounters.Select(e => e.Name));
    }

    [Fact]
    public void AFightCanBeAddedStraightToAFolder()
    {
        var store = Recorded();
        store.CreateFolder("Raids");

        var added = store.Update("Velious", new[] { "Vulak" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1, "raids");
        Assert.True(added.IsNew);
        Assert.Equal("Raids", added.Folder);
        Assert.Equal(new[] { "Raids" }, store.Encounters.Single(e => e.Name == "Vulak").Places);

        // Already recorded: it's put in the folder too, and stays where it was.
        var again = store.Update("Kunark", new[] { "Venril" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1, "Raids");
        Assert.False(again.IsNew);
        Assert.Equal(new[] { "", "Raids" }, store.Encounters.Single(e => e.Name == "Venril").Places);

        // A folder that's gone changes nothing.
        Assert.Throws<ArgumentException>(() => store.Update("Luclin", new[] { "Seru" }, Array.Empty<string>(), Array.Empty<BarrageCast>(), Day1, "Gone"));
        Assert.Equal(1, store.Encounters.Single(e => e.Name == "Seru").Updates);
    }

    [Fact]
    public void FoldersAndPlacesSurviveSavingAndLoadingAndOldFilesStartUnorganized()
    {
        var path = Path.Combine(Path.GetTempPath(), "augur-folders-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{"encounters":[{"zone":"Kunark","name":"Venril","bosses":[{"name":"Venril"}],"adds":[]}]}""");
            var old = EncounterStore.Load(path);
            Assert.Equal(new[] { "" }, old.Encounters[0].Places);
            Assert.Empty(old.Folders);

            old.CreateFolder("Raids");
            old.Place("Kunark", "Venril", "", "Raids", copy: true);
            old.Save(path);
            var loaded = EncounterStore.Load(path);
            Assert.Equal(new[] { "Raids" }, loaded.Folders);
            Assert.Equal(new[] { "", "Raids" }, loaded.Encounters[0].Places);

            // A place naming no folder is dropped; one left with none goes to Unorganized.
            File.WriteAllText(path, """{"folders":["Raids"],"encounters":[{"zone":"Kunark","name":"Venril","bosses":[{"name":"Venril"}],"adds":[],"places":["raids","Gone"]},{"zone":"Kunark","name":"Trakanon","bosses":[{"name":"Trakanon"}],"adds":[],"places":["Gone"]}]}""");
            var odd = EncounterStore.Load(path);
            Assert.Equal(new[] { "Raids" }, odd.Encounters.Single(e => e.Name == "Venril").Places);
            Assert.Equal(new[] { "" }, odd.Encounters.Single(e => e.Name == "Trakanon").Places);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
