using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using AugurACT.Core.Host;

namespace AugurACT.Core.Mechanics
{
    // The page's edits to a recorded encounter's own lists (web/app.js), registered in StoreEditSet.
    public static class EncounterRequests
    {
        public static readonly IReadOnlyList<IStoreEdit> All = new IStoreEdit[]
        {
            // An add seen in a later fight is recorded again.
            new StoreEdit<EncounterRequest>("remove-add", (r, store, today) =>
            {
                var encounter = store.FindByName(r.Zone, r.Name) ?? throw new ArgumentException("That encounter isn't in the encounters data.");
                var add = encounter.Adds.Find(a => string.Equals(a.Name, r.Add?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (add == null)
                {
                    return new StoreEditResult($"{encounter.Name} doesn't list {r.Add}.");
                }

                encounter.Adds.Remove(add);
                return new StoreEditResult($"{add.Name} removed from {encounter.Name}.");
            }),
            // The whole encounter, with its event texts, triggers, buffs and detrimentals.
            new StoreEdit<EncounterRequest>("remove-encounter", (r, store, today) =>
            {
                var encounter = store.FindByName(r.Zone, r.Name) ?? throw new ArgumentException("That encounter isn't in the encounters data.");
                store.Encounters.Remove(encounter);
                return new StoreEditResult($"{encounter.Name} removed from the encounters data.");
            }),
            // A mechanic's yes/no on one of the encounter's NPCs, set by hand. A later fight can still turn it on.
            new StoreEdit<EncounterRequest>("set-npc-flag", (r, store, today) =>
            {
                var encounter = store.FindByName(r.Zone, r.Name) ?? throw new ArgumentException("That encounter isn't in the encounters data.");
                var npc = encounter.Bosses.Concat(encounter.Adds).FirstOrDefault(n => string.Equals(n.Name, r.Npc?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"{encounter.Name} doesn't list {r.Npc}.");
                switch (r.Flag)
                {
                    case "releasesBarrage":
                        npc.ReleasesBarrage = r.Value;
                        break;
                    default:
                        throw new ArgumentException("Unknown flag: " + r.Flag);
                }

                return new StoreEditResult("");
            }),
            // Up or down within its zone. No notice: the list shows the move.
            new StoreEdit<EncounterRequest>("move-encounter", (r, store, today) =>
            {
                store.MoveEncounter(r.Zone, r.Name, r.Offset);
                return new StoreEditResult("");
            }),
        };
    }

    // The recorded encounter (zone and name, as in EncounterRecord), and for "remove-add" the add's name, for
    // "move-encounter" the offset, for "set-npc-flag" the NPC, the flag (NpcRecord's field name) and its value.
    [DataContract]
    public sealed class EncounterRequest
    {
        [DataMember(Name = "zone")]
        public string? Zone { get; set; }

        [DataMember(Name = "name")]
        public string? Name { get; set; }

        [DataMember(Name = "add")]
        public string? Add { get; set; }

        [DataMember(Name = "npc")]
        public string? Npc { get; set; }

        [DataMember(Name = "flag")]
        public string? Flag { get; set; }

        [DataMember(Name = "value")]
        public bool Value { get; set; }

        // For "move-encounter": -1 moves the encounter up a place in its zone, 1 down.
        [DataMember(Name = "offset")]
        public int Offset { get; set; }
    }
}
