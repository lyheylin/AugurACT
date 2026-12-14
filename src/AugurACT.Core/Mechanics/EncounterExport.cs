using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using AugurACT.Core.Effects;

namespace AugurACT.Core.Mechanics
{
    // An export of the encounters data, saved as a .aug file: the encounters data's own JSON (folders and
    // encounters) with a "format" line that marks it as an export, its name, and the images its buffs and
    // detrimentals use, so it carries them to another PC. The event text blacklist isn't part of it.
    //
    // What's exported is picked per place: an encounter picked in one folder is exported in that folder only, not
    // in the others it is in too.
    [DataContract]
    public sealed class EncounterExport
    {
        public const string FormatName = "AugurACT encounters export";
        public const int CurrentVersion = 1;
        public const string Extension = ".aug";

        [DataMember(Name = "format", Order = 0)]
        public string? Format { get; set; }

        [DataMember(Name = "version", Order = 1)]
        public int Version { get; set; }

        [DataMember(Name = "name", Order = 2)]
        public string? Name { get; set; }

        [DataMember(Name = "exported", Order = 3)]
        public string? Exported { get; set; }

        [DataMember(Name = "folders", Order = 4)]
        public List<string> Folders { get; set; } = new List<string>();

        [DataMember(Name = "encounters", Order = 5)]
        public List<EncounterRecord> Encounters { get; set; } = new List<EncounterRecord>();

        [DataMember(Name = "images", Order = 6)]
        public List<ExportImage> Images { get; set; } = new List<ExportImage>();

        // The picked encounters, each in the places it was picked in. With picks null, all of the store, empty
        // folders too, even when there's nothing in it (the backup before an import). readImage gives an image
        // file's bytes, or null when it's missing.
        public static EncounterExport Create(EncounterStore store, IEnumerable<ExportPick>? picks, string? name, DateTime today, Func<string, byte[]?> readImage)
        {
            var places = new Dictionary<EncounterRecord, List<string>>();
            if (picks == null)
            {
                foreach (var record in store.Encounters)
                {
                    places[record] = record.Places.ToList();
                }
            }
            else
            {
                foreach (var pick in picks)
                {
                    var record = store.FindByName(pick.Zone, pick.Name);
                    var place = pick.Place ?? EncounterFolders.Unorganized;
                    if (record == null || !record.Places.Contains(place))
                    {
                        continue;
                    }

                    if (!places.TryGetValue(record, out var list))
                    {
                        places[record] = list = new List<string>();
                    }

                    if (!list.Contains(place))
                    {
                        list.Add(place);
                    }
                }
            }

            if (places.Count == 0 && picks != null)
            {
                throw new ArgumentException("Choose at least one encounter to export.");
            }

            var export = new EncounterExport
            {
                Format = FormatName,
                Version = CurrentVersion,
                Name = string.IsNullOrWhiteSpace(name) ? "AugurACT encounters" : name!.Trim(),
                Exported = today.ToString("yyyy-MM-dd"),
            };

            // In the store's order; a copy of each, so the store's own records keep their places.
            foreach (var record in store.Encounters.Where(places.ContainsKey))
            {
                var copy = EncounterStore.FromJson<EncounterRecord>(EncounterStore.ToJson(record));
                copy.Places = places[record];
                export.Encounters.Add(copy);
            }

            var used = export.Encounters.SelectMany(e => e.Places).ToList();
            export.Folders = store.Folders.Where(f => picks == null || used.Contains(f)).ToList();

            var images = new EncounterStore { Encounters = export.Encounters }.ImagesInUse();
            foreach (var image in images.OrderBy(i => i, StringComparer.Ordinal))
            {
                var bytes = readImage(image);
                if (bytes != null)
                {
                    export.Images.Add(new ExportImage { Name = image, Data = Convert.ToBase64String(bytes) });
                }
            }

            return export;
        }

        public string ToJson() => EncounterStore.ToJson(this);

        // Reads a .aug file's text. Throws ArgumentException, with a message for the user, when it isn't an export.
        public static EncounterExport Parse(string text)
        {
            EncounterExport? export;
            try
            {
                export = EncounterStore.FromJson<EncounterExport>(text);
            }
            catch (Exception ex) when (ex is SerializationException || ex is FormatException || ex is ArgumentException || ex is InvalidCastException)
            {
                throw new ArgumentException("That file isn't an AugurACT export: it couldn't be read.");
            }

            if (export == null || export.Format != FormatName)
            {
                throw new ArgumentException("That file isn't an AugurACT export.");
            }

            if (export.Version > CurrentVersion)
            {
                throw new ArgumentException("That export was made by a newer AugurACT. Update the plugin to import it.");
            }

            export.Folders = export.Folders?.Where(f => f != null).Select(f => f.Trim()).ToList() ?? new List<string>();
            export.Encounters = export.Encounters?.Where(e => e != null).ToList() ?? new List<EncounterRecord>();
            export.Images ??= new List<ExportImage>();
            // Lists a hand-edited file may leave out; with no places, an encounter is in Unorganized.
            foreach (var record in export.Encounters)
            {
                record.Bosses ??= new List<NpcRecord>();
                record.Adds ??= new List<NpcRecord>();
                record.EventTexts ??= new List<EventTexts.EventTextRecord>();
                record.Effects ??= new List<EffectRecord>();
                foreach (var effect in record.Effects)
                {
                    effect.Screenshots ??= new List<string>();
                }

                record.Places = record.Places?.Where(p => p != null).Select(p => p.Trim()).Distinct().ToList() ?? new List<string>();
                if (record.Places.Count == 0)
                {
                    record.Places.Add(EncounterFolders.Unorganized);
                }
            }

            return export;
        }

        // The encounters data the import replaces the current one with: the export's folders and encounters, and
        // the current blacklist. saveImage stores an image's bytes and returns its file name; records are pointed
        // at the names it gives. Load the saved result again to tidy it (EncounterStore.Load).
        public EncounterStore ToStore(EncounterStore current, Func<byte[], string> saveImage)
        {
            SaveImages(Encounters, saveImage);
            return new EncounterStore { Folders = Folders, Encounters = Encounters, Blacklist = current.Blacklist };
        }

        // "Import from": adds the picked encounters (each in the places picked, as in Create) to store. Folders it
        // doesn't have yet are made. An encounter it already has (same zone and bosses) is replaced by the
        // export's, keeping the places it was in as well. Load the saved result again to tidy it.
        public MergeResult MergeInto(EncounterStore store, IEnumerable<ExportPick> picks, Func<byte[], string> saveImage)
        {
            var places = new Dictionary<EncounterRecord, List<string>>();
            foreach (var pick in picks)
            {
                var place = pick.Place ?? EncounterFolders.Unorganized;
                var record = Encounters.FirstOrDefault(e => EncounterFolders.SameZone(e.Zone, pick.Zone)
                    && string.Equals(e.Name, pick.Name?.Trim(), StringComparison.OrdinalIgnoreCase)
                    && e.Places.Contains(place));
                if (record == null)
                {
                    continue;
                }

                if (!places.TryGetValue(record, out var list))
                {
                    places[record] = list = new List<string>();
                }

                if (!list.Contains(place))
                {
                    list.Add(place);
                }
            }

            if (places.Count == 0)
            {
                throw new ArgumentException("Choose at least one encounter to add.");
            }

            // Folders by name, ignoring case; new ones after the store's own, in the export's order.
            var result = new MergeResult();
            var folderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [EncounterFolders.Unorganized] = EncounterFolders.Unorganized };
            var picked = places.Values.SelectMany(p => p).ToList();
            foreach (var folder in Folders.Concat(picked).Where(f => f.Length > 0 && picked.Contains(f)).Distinct())
            {
                var have = store.Folders.FirstOrDefault(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
                if (have == null)
                {
                    store.Folders.Add(have = folder.Trim());
                    result.FoldersCreated++;
                }

                folderNames[folder] = have;
            }

            var copies = new List<EncounterRecord>();
            foreach (var record in Encounters.Where(places.ContainsKey))
            {
                var copy = EncounterStore.FromJson<EncounterRecord>(EncounterStore.ToJson(record));
                copy.Places = places[record].Select(p => folderNames[p]).Distinct().ToList();
                copies.Add(copy);
            }

            SaveImages(copies, saveImage);
            foreach (var copy in copies)
            {
                var existing = store.Find(copy.Zone, copy.Bosses.Select(b => b.Name));
                if (existing == null)
                {
                    store.Encounters.Add(copy);
                    result.Added.Add(copy.Name);
                    continue;
                }

                copy.Places = existing.Places.Concat(copy.Places).Distinct().ToList();
                store.Encounters[store.Encounters.IndexOf(existing)] = copy;
                result.Replaced.Add(copy.Name);
            }

            return result;
        }

        // Stores the images these records use (from this export) and points the records at the names they're
        // stored under. An image the export doesn't carry is left as named.
        private void SaveImages(List<EncounterRecord> records, Func<byte[], string> saveImage)
        {
            var used = new EncounterStore { Encounters = records }.ImagesInUse();
            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in Images)
            {
                if (image?.Name == null || image.Data == null || !used.Contains(image.Name))
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(image.Data);
                }
                catch (FormatException)
                {
                    continue;
                }

                renamed[image.Name] = saveImage(bytes);
            }

            foreach (var effect in records.SelectMany(e => e.Effects))
            {
                if (effect.Icon != null && renamed.TryGetValue(effect.Icon, out var icon))
                {
                    effect.Icon = icon;
                }

                effect.Screenshots = effect.Screenshots.Select(s => renamed.TryGetValue(s, out var n) ? n : s).ToList();
            }
        }
    }

    // What "Import from" did: the names of the encounters added and of those replaced, and how many folders it made.
    public sealed class MergeResult
    {
        public List<string> Added { get; } = new List<string>();

        public List<string> Replaced { get; } = new List<string>();

        public int FoldersCreated { get; set; }
    }

    [DataContract]
    public sealed class ExportImage
    {
        [DataMember(Name = "name", Order = 0)]
        public string? Name { get; set; }

        // The file's bytes, base64.
        [DataMember(Name = "data", Order = 1)]
        public string? Data { get; set; }
    }

    // One encounter picked for export, in one place (a folder, or "" for Unorganized).
    [DataContract]
    public sealed class ExportPick
    {
        [DataMember(Name = "place")]
        public string? Place { get; set; }

        [DataMember(Name = "zone")]
        public string? Zone { get; set; }

        [DataMember(Name = "name")]
        public string? Name { get; set; }
    }
}
