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
            // With a place, out of that folder (or Unorganized) only; without, or out of its last place, the whole
            // encounter, with its event texts, triggers, buffs and detrimentals.
            new StoreEdit<EncounterRequest>("remove-encounter", (r, store, today) =>
            {
                var encounter = store.FindByName(r.Zone, r.Name) ?? throw new ArgumentException("That encounter isn't in the encounters data.");
                if (r.Place == null)
                {
                    store.Encounters.Remove(encounter);
                }
                else if (!store.RemoveFrom(r.Zone, r.Name, r.Place))
                {
                    return new StoreEditResult($"{encounter.Name} removed from {EncounterFolders.Describe(r.Place)}.");
                }

                return new StoreEditResult($"{encounter.Name} removed from the encounters data.");
            }),
            // Moves or copies an encounter, or with no name a zone's encounters, from one place to another.
            new StoreEdit<EncounterRequest>("place-encounter", (r, store, today) =>
            {
                var placed = store.Place(r.Zone, r.Name, r.From, r.To, r.Copy);
                var what = r.Name != null ? placed[0].Name : $"{Words.Count(placed.Count, "encounter")} of {placed[0].Zone}";
                return new StoreEditResult($"{what} {(r.Copy ? "copied" : "moved")} to {EncounterFolders.Describe(r.To ?? "")}.");
            }),
            new StoreEdit<FolderRequest>("create-folder", (r, store, today) =>
            {
                store.CreateFolder(r.Folder);
                return new StoreEditResult($"Folder {r.Folder?.Trim()} created.");
            }),
            new StoreEdit<FolderRequest>("rename-folder", (r, store, today) =>
            {
                store.RenameFolder(r.Folder, r.NewName);
                return new StoreEditResult($"Folder renamed to {r.NewName?.Trim()}.");
            }),
            // No notice: the list shows the move.
            new StoreEdit<FolderRequest>("move-folder", (r, store, today) =>
            {
                store.MoveFolder(r.Folder, r.Offset);
                return new StoreEditResult("");
            }),
            new StoreEdit<FolderRequest>("remove-folder", (r, store, today) =>
            {
                var moved = store.RemoveFolder(r.Folder);
                return new StoreEditResult(moved == 0
                    ? $"Folder {r.Folder} removed."
                    : $"Folder {r.Folder} removed; {Words.Count(moved, "encounter")} only in it went to Unorganized.");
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
                store.MoveEncounter(r.Zone, r.Name, r.Offset, r.Place);
                return new StoreEditResult("");
            }),
        };
    }

    // The recorded encounter (zone and name, as in EncounterRecord), and for "remove-add" the add's name, for
    // "move-encounter" the offset, for "set-npc-flag" the NPC, the flag (NpcRecord's field name) and its value.
    // Places are folder names, with "" for Unorganized: "remove-encounter" and "move-encounter" take the place
    // they were used in, "place-encounter" where from and to, and whether to copy (else move); its name may be
    // left out to place all the zone's encounters in that place.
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

        [DataMember(Name = "place")]
        public string? Place { get; set; }

        [DataMember(Name = "from")]
        public string? From { get; set; }

        [DataMember(Name = "to")]
        public string? To { get; set; }

        [DataMember(Name = "copy")]
        public bool Copy { get; set; }

        // For "move-encounter": -1 moves the encounter up a place in its zone, 1 down.
        [DataMember(Name = "offset")]
        public int Offset { get; set; }
    }

    // A folder by name, for "rename-folder" its new name, for "move-folder" the offset (-1 is up).
    [DataContract]
    public sealed class FolderRequest
    {
        [DataMember(Name = "folder")]
        public string? Folder { get; set; }

        [DataMember(Name = "newName")]
        public string? NewName { get; set; }

        [DataMember(Name = "offset")]
        public int Offset { get; set; }
    }
}
