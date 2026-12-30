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
    // base comes before the first band and inherits nothing itself. Nothing is copied into the
    // encounters data; it is worked out each time the data is sent, so what is added to an earlier band shows in
    // every later one.
    //
    // An encounter's own entries come first and override: an event text it lists itself (the same text) or an
    // effect of the same name hides the inherited one. Among earlier bands, the nearest wins. NPC flags only
    // inherit "yes", as flags only ever turn on.
    public static class EncounterInheritance
    {
        public static List<InheritedRecord> Build(EncounterStore store)
        {
            var all = Layers(store);
            return all.Where(e => e.First > 0).Select(own => For(own, all)).Where(i => i != null).Select(i => i!).ToList();
        }

        // What this encounter inherits, or null when it is in no band or nothing earlier has its bosses.
        public static InheritedRecord? For(EncounterStore store, EncounterRecord encounter)
        {
            var all = Layers(store);
            var own = all.FirstOrDefault(e => e.Record == encounter);
            return own.Record == null || own.First == 0 ? null : For(own, all);
        }

        // A copy of the event text the encounter inherits under that text, to start its own from: an edit made in a
        // later band keeps the description, timer and triggers it had. Null when it inherits no such text.
        public static EventTextRecord? CopyOfInheritedText(EncounterStore store, EncounterRecord encounter, string? text)
        {
            var entry = For(store, encounter)?.EventTexts.FirstOrDefault(t => string.Equals(t.Entry.Text, text?.Trim(), StringComparison.Ordinal))?.Entry;
            return entry == null ? null : EncounterStore.FromJson<EventTextRecord>(EncounterStore.ToJson(entry));
        }

        // Every encounter with its zone without the band and the band's first stage; 0 for one without a band,
        // which is the base of any bands its zone has.
        private static List<(EncounterRecord Record, string Zone, int First)> Layers(EncounterStore store) =>
            store.Encounters
                .Select(e =>
                {
                    UntoldStages.TryReadBand(e.Zone, out var zone, out var first);
                    return (e, zone, first);
                })
                .ToList();

        private static InheritedRecord? For((EncounterRecord Record, string Zone, int First) own, List<(EncounterRecord Record, string Zone, int First)> banded)
        {
            var bosses = new HashSet<string>(own.Record.Bosses.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
            var earlier = banded
                .Where(e => e.First < own.First
                    && string.Equals(e.Zone, own.Zone, StringComparison.OrdinalIgnoreCase)
                    && bosses.SetEquals(e.Record.Bosses.Select(b => b.Name)))
                .OrderByDescending(e => e.First)
                .Select(e => e.Record)
                .ToList();
            return earlier.Count == 0 ? null : Inherit(own.Record, earlier);
        }

        // earlier is nearest band first.
        private static InheritedRecord Inherit(EncounterRecord own, List<EncounterRecord> earlier)
        {
            var inherited = new InheritedRecord { Zone = own.Zone, Name = own.Name, From = earlier.Select(e => e.Zone).ToList() };

            var texts = new HashSet<string>(own.EventTexts.Select(t => t.Text), StringComparer.Ordinal);
            var effects = new HashSet<string>(own.Effects.Select(e => e.Name.Trim()), StringComparer.OrdinalIgnoreCase);
            var flagged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in earlier)
            {
                foreach (var text in source.EventTexts.Where(t => texts.Add(t.Text)))
                {
                    inherited.EventTexts.Add(new InheritedEventText { From = source.Zone, Entry = text });
                }

                foreach (var effect in source.Effects.Where(e => effects.Add(e.Name.Trim())))
                {
                    inherited.Effects.Add(new InheritedEffect { From = source.Zone, Entry = effect });
                }

                foreach (var npc in source.Bosses.Concat(source.Adds).Where(n => n.ReleasesBarrage && flagged.Add(n.Name)))
                {
                    inherited.Npcs.Add(new InheritedNpc { From = source.Zone, Entry = npc });
                }
            }

            return inherited;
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
        public List<InheritedEventText> EventTexts { get; set; } = new List<InheritedEventText>();

        [DataMember(Name = "effects", Order = 4)]
        public List<InheritedEffect> Effects { get; set; } = new List<InheritedEffect>();

        // NPCs flagged in an earlier band (only "yes" is inherited).
        [DataMember(Name = "npcs", Order = 5)]
        public List<InheritedNpc> Npcs { get; set; } = new List<InheritedNpc>();
    }

    [DataContract]
    public sealed class InheritedEventText
    {
        [DataMember(Name = "from", Order = 0)]
        public string From { get; set; } = "";

        [DataMember(Name = "entry", Order = 1)]
        public EventTextRecord Entry { get; set; } = new EventTextRecord();
    }

    [DataContract]
    public sealed class InheritedEffect
    {
        [DataMember(Name = "from", Order = 0)]
        public string From { get; set; } = "";

        [DataMember(Name = "entry", Order = 1)]
        public EffectRecord Entry { get; set; } = new EffectRecord();
    }

    [DataContract]
    public sealed class InheritedNpc
    {
        [DataMember(Name = "from", Order = 0)]
        public string From { get; set; } = "";

        [DataMember(Name = "entry", Order = 1)]
        public NpcRecord Entry { get; set; } = new NpcRecord();
    }
}
