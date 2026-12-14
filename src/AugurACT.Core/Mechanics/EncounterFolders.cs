using System;
using System.Collections.Generic;
using System.Linq;

namespace AugurACT.Core.Mechanics
{
    // Folders organize the encounters data for the user, like expansions; they don't change what an encounter is.
    // An encounter (zone and bosses, unique in the store) can be in several places at once: folders, and
    // Unorganized, where new encounters go. Every place shows the same record, so a change shows in all of them.
    // An encounter is always in at least one place; taken out of its last one, it leaves the encounters data.
    //
    // EncounterStore.Folders holds the folders in the user's order; each record's Places names the folders it is
    // in, with Unorganized as "".
    public static class EncounterFolders
    {
        public const string Unorganized = "";

        public static void CreateFolder(this EncounterStore store, string? name)
        {
            var folder = CheckName(store, name);
            store.Folders.Add(folder);
        }

        public static void RenameFolder(this EncounterStore store, string? folder, string? newName)
        {
            var old = FolderName(store, folder);
            var name = CheckName(store, newName, except: old);
            store.Folders[store.Folders.IndexOf(old)] = name;
            foreach (var record in store.Encounters)
            {
                var at = record.Places.IndexOf(old);
                if (at >= 0)
                {
                    record.Places[at] = name;
                }
            }
        }

        public static bool MoveFolder(this EncounterStore store, string? folder, int offset)
        {
            var name = FolderName(store, folder);
            return ListOrder.Move(store.Folders, f => f == name, offset);
        }

        // Deletes the folder, never an encounter: encounters that were only in it go to Unorganized. Returns how many.
        public static int RemoveFolder(this EncounterStore store, string? folder)
        {
            var name = FolderName(store, folder);
            store.Folders.Remove(name);
            var moved = 0;
            foreach (var record in store.Encounters)
            {
                if (record.Places.Remove(name) && record.Places.Count == 0)
                {
                    record.Places.Add(Unorganized);
                    moved++;
                }
            }

            return moved;
        }

        // Moves or copies encounters from one place to another: the named encounter, or with no name, every
        // encounter of the zone in that place. Returns the encounters it put there (already there counts too).
        public static List<EncounterRecord> Place(this EncounterStore store, string? zone, string? name, string? from, string? to, bool copy)
        {
            var source = PlaceName(store, from);
            var target = PlaceName(store, to);
            if (source == target)
            {
                throw new ArgumentException("That's where it is already.");
            }

            List<EncounterRecord> records;
            if (name != null)
            {
                var record = store.FindByName(zone, name) ?? throw new ArgumentException("That encounter isn't in the encounters data.");
                records = record.Places.Contains(source) ? new List<EncounterRecord> { record } : new List<EncounterRecord>();
            }
            else
            {
                records = store.Encounters.Where(r => SameZone(r.Zone, zone) && r.Places.Contains(source)).ToList();
            }

            if (records.Count == 0)
            {
                throw new ArgumentException($"Nothing of that is in {Describe(source)} any more.");
            }

            foreach (var record in records)
            {
                if (!copy)
                {
                    record.Places.Remove(source);
                }

                if (!record.Places.Contains(target))
                {
                    record.Places.Add(target);
                }
            }

            return records;
        }

        // Takes the encounter out of one place; out of its last place, it leaves the encounters data. True when it
        // left the encounters data.
        public static bool RemoveFrom(this EncounterStore store, string? zone, string? name, string? place)
        {
            var record = store.FindByName(zone, name) ?? throw new ArgumentException("That encounter isn't in the encounters data.");
            var where = PlaceName(store, place);
            if (!record.Places.Contains(where))
            {
                throw new ArgumentException($"{record.Name} isn't in {Describe(where)} any more.");
            }

            if (record.Places.Count > 1)
            {
                record.Places.Remove(where);
                return false;
            }

            store.Encounters.Remove(record);
            return true;
        }

        public static string Describe(string place) => place == Unorganized ? "Unorganized" : place;

        // On load: older files have no places, so everything starts in Unorganized; places naming no folder go.
        internal static void Normalize(EncounterStore store)
        {
            var folders = new List<string>();
            foreach (var folder in store.Folders.Select(f => f?.Trim() ?? ""))
            {
                if (folder.Length > 0 && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                {
                    folders.Add(folder);
                }
            }

            store.Folders.Clear();
            store.Folders.AddRange(folders);
            foreach (var record in store.Encounters)
            {
                var places = (record.Places ?? new List<string>())
                    .Select(p => p == Unorganized ? p : folders.FirstOrDefault(f => string.Equals(f, p?.Trim(), StringComparison.OrdinalIgnoreCase)))
                    .Where(p => p != null)
                    .Select(p => p!)
                    .Distinct()
                    .ToList();
                record.Places = places.Count > 0 ? places : new List<string> { Unorganized };
            }
        }

        internal static bool SameZone(string a, string? b) =>
            string.Equals(a, string.IsNullOrWhiteSpace(b) ? EncounterStore.UnknownZone : b!.Trim(), StringComparison.OrdinalIgnoreCase);

        // A folder's name as stored, or "" for Unorganized.
        private static string PlaceName(EncounterStore store, string? place) =>
            string.IsNullOrEmpty(place) ? Unorganized : FolderName(store, place);

        // A folder's name as stored, found ignoring case.
        internal static string FolderName(EncounterStore store, string? folder) =>
            store.Folders.FirstOrDefault(f => string.Equals(f, folder?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"There's no folder called {folder}.");

        private static string CheckName(EncounterStore store, string? name, string? except = null)
        {
            var folder = name?.Trim() ?? "";
            if (folder.Length == 0)
            {
                throw new ArgumentException("Give the folder a name.");
            }

            if (string.Equals(folder, "Unorganized", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Unorganized is where encounters without a folder are; choose another name.");
            }

            if (store.Folders.Any(f => f != except && string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"There's already a folder called {folder}.");
            }

            return folder;
        }
    }
}
