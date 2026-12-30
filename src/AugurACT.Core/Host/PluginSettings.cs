using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using AugurACT.Core.Encounters;
using AugurACT.Core.Mechanics;

namespace AugurACT.Core.Host
{
    // The plugin's own settings, kept apart from the encounters data (ACT's Config\AugurACT.settings.json). For
    // now: how many stages each Untold dungeon's bands hold (UntoldStages). The mechanics change every few
    // stages, and how many differs by expansion, so it is asked the first time a dungeon's encounter is added
    // and kept here. Thread-safe.
    [DataContract]
    public sealed class PluginSettings
    {
        public const int MaxBandWidth = 100;

        private object gate = new object();

        [DataMember(Name = "untoldBands", Order = 0)]
        private List<UntoldBandSetting> untoldBands = new List<UntoldBandSetting>();

        public static PluginSettings Load(string path)
        {
            if (!File.Exists(path))
            {
                return new PluginSettings();
            }

            var settings = EncounterStore.FromJson<PluginSettings>(File.ReadAllText(path));
            settings.untoldBands ??= new List<UntoldBandSetting>();
            settings.untoldBands.RemoveAll(b => string.IsNullOrWhiteSpace(b.Zone) || b.Width < 1 || b.Width > MaxBandWidth);
            return settings;
        }

        public void Save(string path)
        {
            lock (gate)
            {
                EncounterStore.WriteFile(path, EncounterStore.ToJson(this));
            }
        }

        // The stages per band set for the dungeon (ACT's zone name, without a band), or null when not set yet.
        public int? BandWidth(string? zone)
        {
            var name = UntoldStages.BaseZone(zone);
            lock (gate)
            {
                return untoldBands.FirstOrDefault(b => string.Equals(b.Zone, name, StringComparison.OrdinalIgnoreCase))?.Width;
            }
        }

        public int BandWidthOrDefault(string? zone) => BandWidth(zone) ?? UntoldStages.DefaultBandSize;

        // False when it was already set to that.
        public bool SetBandWidth(string? zone, int width)
        {
            var name = UntoldStages.BaseZone(zone);
            if (name.Length == 0)
            {
                throw new ArgumentException("The dungeon needs a zone name.");
            }

            if (width < 1 || width > MaxBandWidth)
            {
                throw new ArgumentException($"Stages per band must be from 1 to {MaxBandWidth}.");
            }

            lock (gate)
            {
                var setting = untoldBands.FirstOrDefault(b => string.Equals(b.Zone, name, StringComparison.OrdinalIgnoreCase));
                if (setting?.Width == width)
                {
                    return false;
                }

                if (setting == null)
                {
                    untoldBands.Add(new UntoldBandSetting { Zone = name, Width = width });
                    untoldBands.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Zone, b.Zone));
                }
                else
                {
                    setting.Width = width;
                }

                return true;
            }
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            // The serializer skips constructors and field initializers.
            gate = new object();
        }
    }

    [DataContract]
    public sealed class UntoldBandSetting
    {
        [DataMember(Name = "zone", Order = 0)]
        public string Zone { get; set; } = "";

        [DataMember(Name = "width", Order = 1)]
        public int Width { get; set; }
    }
}
