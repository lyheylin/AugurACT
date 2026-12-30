using AugurACT.Core.Effects;
using AugurACT.Core.EventTexts;
using AugurACT.Core.Host;
using AugurACT.Core.Mechanics;

namespace AugurACT.Core.Tests;

public class EncounterInheritanceTests
{
    private const string Zone = "Keramos Caverns: Primordial Strata [Untold Heroic]";
    private const string Band1 = Zone + " (Stages 1-5)";
    private const string Band2 = Zone + " (Stages 6-10)";
    private const string Band3 = Zone + " (Stages 11-15)";

    private static EncounterRecord Record(string zone, string boss, string[]? texts = null, string[]? effects = null, bool barrage = false) => new()
    {
        Zone = zone,
        Bosses = { new NpcRecord { Name = boss, ReleasesBarrage = barrage } },
        EventTexts = (texts ?? Array.Empty<string>()).Select(t => new EventTextRecord { Kind = "emote", Text = t }).ToList(),
        Effects = (effects ?? Array.Empty<string>()).Select(e => new EffectRecord { Name = e }).ToList(),
        Places = { "" },
    };

    private static InheritedRecord Of(EncounterStore store, string zone, string name) =>
        EncounterInheritance.Build(store).Single(i => i.Zone == zone && i.Name == name);

    [Fact]
    public void ALaterBandGetsWhatTheSameBossHasInEarlierOnes()
    {
        var store = new EncounterStore
        {
            Encounters =
            {
                Record(Band1, "Molkyrn", new[] { "Molkyrn roars." }, new[] { "Molten Grip" }, barrage: true),
                Record(Band2, "Molkyrn"),
                Record(Band2, "Zevara T'Lev"),
            },
        };

        var inherited = Of(store, Band2, "Molkyrn");

        Assert.Equal(new[] { Band1 }, inherited.From);
        Assert.Equal("Molkyrn roars.", Assert.Single(inherited.EventTexts).Entry.Text);
        Assert.Equal("Molten Grip", Assert.Single(inherited.Effects).Entry.Name);
        Assert.Equal(("Molkyrn", true), (Assert.Single(inherited.Npcs).Entry.Name, inherited.Npcs[0].Entry.ReleasesBarrage));
        Assert.DoesNotContain(EncounterInheritance.Build(store), i => i.Name == "Zevara T'Lev" || i.Zone == Band1);
    }

    [Fact]
    public void OwnEntriesAndNearerBandsOverride()
    {
        var store = new EncounterStore
        {
            Encounters =
            {
                Record(Band1, "Molkyrn", new[] { "Shared text.", "Only in 1." }, new[] { "Grip", "Burn" }),
                Record(Band2, "Molkyrn", new[] { "Only in 1." }, new[] { "grip" }),
                Record(Band3, "Molkyrn", new[] { "Only in 3." }),
            },
        };
        store.Encounters[1].EventTexts.Add(new EventTextRecord { Kind = "emote", Text = "Shared text.", Description = "from 6-10" });

        var second = Of(store, Band2, "Molkyrn");
        Assert.Empty(second.EventTexts); // it lists both texts itself
        Assert.Equal(new[] { "Burn" }, second.Effects.Select(e => e.Entry.Name));

        var third = Of(store, Band3, "Molkyrn");
        Assert.Equal(new[] { Band2, Band1 }, third.From);
        var shared = third.EventTexts.Single(t => t.Entry.Text == "Shared text.");
        Assert.Equal((Band2, "from 6-10"), (shared.From, shared.Entry.Description));
        Assert.Equal(Band2, third.EventTexts.Single(t => t.Entry.Text == "Only in 1.").From);
        Assert.Equal(new[] { ("grip", Band2), ("Burn", Band1) }, third.Effects.Select(e => (e.Entry.Name, e.From)));
    }

    [Fact]
    public void OtherZonesAndBossesInheritNothing()
    {
        var store = new EncounterStore
        {
            Encounters =
            {
                Record("Other Zone [Untold Heroic] (Stages 1-5)", "Molkyrn", new[] { "Elsewhere." }),
                Record(Zone, "Zevara T'Lev", new[] { "Another boss's base." }),
                Record(Band2, "Molkyrn"),
            },
        };

        Assert.Empty(EncounterInheritance.Build(store));
    }

    [Fact]
    public void TheEncounterDataMessageCarriesIt()
    {
        var store = new EncounterStore { Encounters = { Record(Band1, "Molkyrn", new[] { "Molkyrn roars." }), Record(Band2, "Molkyrn") } };

        var json = HostMessages.ToJson(new EncounterDataMessage().With(store));

        Assert.Contains("\"inherited\":[{\"zone\":\"" + Band2, json);
        Assert.Contains("\"text\":\"Molkyrn roars.\"", json);
    }

    [Fact]
    public void EditingAnInheritedTextInALaterBandCopiesItThere()
    {
        var store = new EncounterStore { Encounters = { Record(Band1, "Molkyrn"), Record(Band2, "Molkyrn") } };
        var first = store.Encounters[0];
        first.EventTexts.Add(new EventTextRecord
        {
            Kind = "emote",
            Text = "Molkyrn roars.",
            Description = "Spread out.",
            Timer = new RecordedTimer { Mean = 30, Spread = 2, Intervals = 4 },
            Triggers = new List<EventTrigger> { new() { Regex = "Molkyrn roars", Sound = EventTrigger.SoundTts, SoundData = "spread" } },
        });
        var day = new DateTime(2026, 12, 30);

        store.SaveEventText(Band2, "Molkyrn", new EventTextEdit { Kind = "emote", Text = "Molkyrn roars.", Original = "Molkyrn roars.", Description = "Stack instead." }, day);

        var copy = Assert.Single(store.Encounters[1].EventTexts);
        Assert.Equal(("Stack instead.", 30.0), (copy.Description, copy.Timer!.Mean));
        Assert.Equal("spread", Assert.Single(copy.Triggers!).SoundData);
        Assert.Equal("Spread out.", Assert.Single(first.EventTexts).Description);
        Assert.Empty(Of(store, Band2, "Molkyrn").EventTexts);
    }

    [Fact]
    public void ATriggerForAnInheritedTextKeepsItsOtherTriggers()
    {
        var store = new EncounterStore { Encounters = { Record(Band1, "Molkyrn"), Record(Band2, "Molkyrn") } };
        store.Encounters[0].EventTexts.Add(new EventTextRecord
        {
            Kind = "emote",
            Text = "Molkyrn roars.",
            Description = "Spread out.",
            Triggers = new List<EventTrigger> { new() { Regex = "Molkyrn roars", Sound = EventTrigger.SoundTts, SoundData = "spread" } },
        });

        store.SaveTrigger(Band2, "Molkyrn", new EventTextEdit { Kind = "emote", Text = "Molkyrn roars." },
            new EventTrigger { Regex = "Molkyrn roars", Sound = EventTrigger.SoundTts, SoundData = "stack" }, new DateTime(2026, 12, 30));

        var copy = Assert.Single(store.Encounters[1].EventTexts);
        Assert.Equal("Spread out.", copy.Description);
        Assert.Equal(new[] { "spread", "stack" }, copy.Triggers!.Select(t => t.SoundData));
        Assert.Single(store.Encounters[0].EventTexts[0].Triggers!);
    }

    [Fact]
    public void EveryBandInheritsFromTheBaseBeforeItsEarlierBands()
    {
        var store = new EncounterStore
        {
            Encounters =
            {
                Record(Zone, "Molkyrn", new[] { "Base text.", "Shared text." }, new[] { "Grip" }, barrage: true),
                Record(Band1, "Molkyrn", new[] { "Shared text." }),
                Record(Band2, "Molkyrn"),
            },
        };

        var first = Of(store, Band1, "Molkyrn");
        Assert.Equal(new[] { Zone }, first.From);
        Assert.Equal(new[] { "Base text." }, first.EventTexts.Select(t => t.Entry.Text));
        Assert.Equal("Molkyrn", Assert.Single(first.Npcs).Entry.Name);

        var second = Of(store, Band2, "Molkyrn");
        Assert.Equal(new[] { Band1, Zone }, second.From);
        Assert.Equal(new[] { ("Shared text.", Band1), ("Base text.", Zone) }, second.EventTexts.Select(t => (t.Entry.Text, t.From)));
        Assert.Equal(Zone, Assert.Single(second.Effects).From);

        // The base itself inherits nothing.
        Assert.DoesNotContain(EncounterInheritance.Build(store), i => i.Zone == Zone);
    }

    [Fact]
    public void EveryEarlierNpcIsSentNearestFirstForItsFlags()
    {
        var store = new EncounterStore
        {
            Encounters =
            {
                Record(Zone, "Molkyrn", barrage: true),
                Record(Band1, "Molkyrn"),
                Record(Band2, "Molkyrn"),
            },
        };
        store.Encounters[1].Adds.Add(new NpcRecord { Name = "a slag add" });

        var npcs = Of(store, Band2, "Molkyrn").Npcs;

        // Band 1 says no and the base yes: the page takes the first "yes", as flags only ever turn on.
        Assert.Equal(new[] { ("Molkyrn", Band1, false), ("a slag add", Band1, false), ("Molkyrn", Zone, true) },
            npcs.Select(n => (n.Entry.Name, n.From, n.Entry.ReleasesBarrage)));
    }
}
