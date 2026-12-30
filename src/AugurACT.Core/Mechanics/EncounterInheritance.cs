using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using AugurACT.Core.Effects;
using AugurACT.Core.Encounters;
using AugurACT.Core.EventTexts;

namespace AugurACT.Core.Mechanics
{
    // What an Untold dungeon encounter gets from the same bosses in the zone's earlier stage bands
    // (UntoldStages): "Zone (Stages 6-10)" inherits from "Zone (Stages 1-5)", and every band from the zone
    // without a band, the base (recorded before bands existed, or by choice for what all stages share). The
    // base comes before the first band and inherits nothing itself. Nothing is copied into the encounters data;
    // it is worked out each time the data is sent, so what is added to an earlier band shows in every later one.
    //
    // An encounter's own entries come first and override: an event text it lists itself (the same text) or an
    // effect of the same name hides the inherited one. Among earlier bands, the nearest wins. The earlier bands'
    // NPCs are all sent, nearest first, for the page to read their flags from: flags only ever turn on, so only a
    // "yes" there counts.
    public static class EncounterInheritance
    {
        public static List<InheritedRecord> Build(EncounterStore store)
        {
            var layers = store.Encounters.Select(e => new Layer(e)).ToList();
            return layers.Where(l => l.IsBand).Select(own => Inherit(own, layers)).Where(i => i != null).Select(i => i!).ToList();
        }

        // A copy of the event text the encounter inherits under that text, to start its own from: an edit made in a
        // later band keeps the description, timer and triggers it had. Null when it inherits no such text.
        public static EventTextRecord? CopyOfInheritedText(EncounterStore store, EncounterRecord encounter, string? text)
        {
            var own = new Layer(encounter);
            var entry = own.IsBand
                ? Inherit(own, store.Encounters.Select(e => new Layer(e)))?.EventTexts
                    .FirstOrDefault(t => string.Equals(t.Entry.Text, text?.Trim(), StringComparison.Ordinal))?.Entry
                : null;
            return entry == null ? null : EncounterStore.FromJson<EventTextRecord>(EncounterStore.ToJson(entry));
        }

        // What own gets from the layers before it with the same bosses, or null when none has them.
        private static InheritedRecord? Inherit(Layer own, IEnumerable<Layer> layers)
        {
            var bosses = new HashSet<string>(own.Record.Bosses.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
            var earlier = layers
                .Where(l => l.First < own.First && EncounterFolders.SameZone(l.Zone, own.Zone) && bosses.SetEquals(l.Record.Bosses.Select(b => b.Name)))
                .OrderByDescending(l => l.First)
                .Select(l => l.Record)
                .ToList();
            if (earlier.Count == 0)
            {
                return null;
            }

            var inherited = new InheritedRecord { Zone = own.Record.Zone, Name = own.Record.Name, From = earlier.Select(e => e.Zone).ToList() };
            var texts = new HashSet<string>(own.Record.EventTexts.Select(t => t.Text), StringComparer.Ordinal);
            var effects = new HashSet<string>(own.Record.Effects.Select(e => e.Name.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (var source in earlier)
            {
                inherited.EventTexts.AddRange(source.EventTexts.Where(t => texts.Add(t.Text)).Select(t => Inherited.From(source, t)));
                inherited.Effects.AddRange(source.Effects.Where(e => effects.Add(e.Name.Trim())).Select(e => Inherited.From(source, e)));
                inherited.Npcs.AddRange(source.Bosses.Concat(source.Adds).Select(n => Inherited.From(source, n)));
            }

            return inherited;
        }

        // An encounter, its zone without the band, and the band's first stage: 0 for the base, a zone without one.
        private sealed class Layer
        {
            public Layer(EncounterRecord record)
            {
                Record = record;
                UntoldStages.TryReadBand(record.Zone, out var zone, out var first);
                Zone = zone;
                First = first;
            }

            public EncounterRecord Record { get; }

            public string Zone { get; }

            public int First { get; }

            public bool IsBand => First > 0;
        }
    }

    [DataContract]
    public sealed class InheritedRecord
    {
        [DataMember(Name = "zone", Order = 0)]
        public string Zone { get; set; } = "";

        [DataMember(Name = "name", Order = 1)]
        public string Name { get; set; } = "";

        // The earlier bands' zones it inherits from, nearest first.
        [DataMember(Name = "from", Order = 2)]
        public List<string> From { get; set; } = new List<string>();

        [DataMember(Name = "eventTexts", Order = 3)]
        public List<Inherited<EventTextRecord>> EventTexts { get; set; } = new List<Inherited<EventTextRecord>>();

        [DataMember(Name = "effects", Order = 4)]
        public List<Inherited<EffectRecord>> Effects { get; set; } = new List<Inherited<EffectRecord>>();

        // Every NPC of the earlier bands, nearest first, for their flags.
        [DataMember(Name = "npcs", Order = 5)]
        public List<Inherited<NpcRecord>> Npcs { get; set; } = new List<Inherited<NpcRecord>>();
    }

    // An entry of an earlier band, and that band's zone.
    [DataContract]
    public sealed class Inherited<T>
        where T : class
    {
        [DataMember(Name = "from", Order = 0)]
        public string From { get; set; } = "";

        [DataMember(Name = "entry", Order = 1)]
        public T Entry { get; set; } = null!;
    }

    internal static class Inherited
    {
        public static Inherited<T> From<T>(EncounterRecord source, T entry)
            where T : class => new Inherited<T> { From = source.Zone, Entry = entry };
    }
}
