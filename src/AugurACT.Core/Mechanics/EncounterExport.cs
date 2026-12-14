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

            export.Folders ??= new List<string>();
            export.Encounters ??= new List<EncounterRecord>();
            export.Images ??= new List<ExportImage>();
            return export;
        }

        // The encounters data the import replaces the current one with: the export's folders and encounters, and
        // the current blacklist. saveImage stores an image's bytes and returns its file name; records are pointed
        // at the names it gives. Load the saved result again to tidy it (EncounterStore.Load).
        public EncounterStore ToStore(EncounterStore current, Func<byte[], string> saveImage)
        {
            var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var image in Images)
            {
                if (image?.Name == null || image.Data == null)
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

            foreach (var effect in Encounters.SelectMany(e => e.Effects ?? new List<EffectRecord>()))
            {
                if (effect.Icon != null && renamed.TryGetValue(effect.Icon, out var icon))
                {
                    effect.Icon = icon;
                }

                effect.Screenshots = (effect.Screenshots ?? new List<string>()).Select(s => renamed.TryGetValue(s, out var n) ? n : s).ToList();
            }

            return new EncounterStore { Folders = Folders, Encounters = Encounters, Blacklist = current.Blacklist };
        }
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
