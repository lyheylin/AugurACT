using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using AugurACT.Core.Eq2;

namespace AugurACT.Core.Encounters
{
    // Which stage an Untold dungeon's fights were at. The group commits to a stage (1 to 5) with Porcelayne the
    // Poppet Master after entering a new instance, and the log says, without naming the zone:
    //
    //   \#FF0DF9The decision is unanimous! The stage has been set to 1!
    //
    // The stage belongs to the instance: leaving and re-entering it doesn't repeat the line, so it holds for the
    // zone until the next commit. A zone reset charge means the next entry is a new instance, whose stage is
    // unknown until it is committed. ACT doesn't know any of this, so its zone names don't have the stage.
    //
    // The mechanics change every few stages (every 20 last expansion, every 5 in this one), so fights are grouped
    // into bands, as many stages each as the dungeon's band width (PluginSettings, DefaultBandSize until set).
    // Label puts the band behind the zone name, "Zone [Untold Heroic] (Stages 1-5)", and that is the zone the
    // encounter list, the encounters data and the page's matching use; the exact stage is shown beside it. The zone
    // without a band is the dungeon's base (EncounterInheritance). The page reads the same format from
    // UntoldBandConfig, so it is only defined here.
    //
    // Lines come through Readers, one per sequential stream (a log file, or ACT's live lines), since the stage
    // line is tied to the zone last entered in the same stream. What they find is kept here, ordered by time, so
    // the same line read twice (a rescan, an import) changes nothing. Thread-safe.
    public sealed class UntoldStages
    {
        public const int DefaultBandSize = 5;
        public const int MaxBandSize = 100;

        // The band behind the zone name, and how it is read back.
        internal const string RangeLabel = "Stages {first}-{last}";
        internal const string SingleLabel = "Stage {first}";
        internal const string UntoldPattern = @"\[Untold\b";
        internal const string BandPattern = @"^(?<zone>.+) \(Stages? (?<first>\d+)(?:-\d+)?\)$";

        private static readonly Regex StageSet = new Regex(
            @"The stage has been set to (?<stage>\d+)!", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ResetCharge = new Regex(
            @"^You use a zone reset charge to reset your entrance timer for (?<zone>.+)\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UntoldTag = new Regex(UntoldPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex Band = new Regex(BandPattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly object gate = new object();

        // Zone -> when its stage was set (or cleared, as null), in time order.
        private readonly Dictionary<string, List<StageMark>> marks = new Dictionary<string, List<StageMark>>(StringComparer.OrdinalIgnoreCase);

        // A cheap test before parsing: only zone entries, stage commits and reset charges matter.
        public static bool MightMatter(string rawLine) =>
            ZoneEntry.MightBe(rawLine)
            || rawLine.IndexOf("The stage has been set to ", StringComparison.Ordinal) >= 0
            || rawLine.IndexOf("zone reset charge", StringComparison.Ordinal) >= 0;

        public Reader NewReader() => new Reader(this);

        // The stage the zone was at when at (epoch seconds), or null when none was committed there.
        public int? StageAt(string? zone, long at)
        {
            if (string.IsNullOrWhiteSpace(zone))
            {
                return null;
            }

            lock (gate)
            {
                if (!marks.TryGetValue(zone!.Trim(), out var list))
                {
                    return null;
                }

                int? stage = null;
                foreach (var mark in list)
                {
                    if (mark.At > at)
                    {
                        break;
                    }

                    stage = mark.Stage;
                }

                return stage;
            }
        }

        // The zone fights are grouped under: an Untold dungeon's with its band behind it, when a stage was committed.
        public string Label(string? zone, long at, int bandSize = DefaultBandSize)
        {
            var name = zone?.Trim() ?? "";
            var stage = IsUntold(name) ? StageAt(name, at) : null;
            return stage == null ? name : WithBand(name, stage.Value, bandSize);
        }

        // An Untold dungeon's zone, by its tag: "[Untold Heroic]".
        public static bool IsUntold(string? zone) => zone != null && UntoldTag.IsMatch(zone);

        // "Zone (Stages 6-10)" is "Zone" from stage 6; false for a zone without a band.
        public static bool TryReadBand(string? zone, out string baseZone, out int first)
        {
            var match = zone == null ? Match.Empty : Band.Match(zone.Trim());
            baseZone = match.Success ? match.Groups["zone"].Value : zone?.Trim() ?? "";
            first = match.Success ? int.Parse(match.Groups["first"].Value) : 0;
            return match.Success;
        }

        // The zone as ACT and the game name it, without the band.
        public static string BaseZone(string? zone)
        {
            TryReadBand(zone, out var baseZone, out _);
            return baseZone;
        }

        public static string WithBand(string zone, int stage, int bandSize)
        {
            var first = (Math.Max(stage, 1) - 1) / bandSize * bandSize + 1;
            var band = (bandSize == 1 ? SingleLabel : RangeLabel)
                .Replace("{first}", first.ToString()).Replace("{last}", (first + bandSize - 1).ToString());
            return $"{zone} ({band})";
        }

        // False when the same mark is already known.
        private bool Add(string zone, long at, int? stage)
        {
            lock (gate)
            {
                if (!marks.TryGetValue(zone, out var list))
                {
                    list = new List<StageMark>();
                    marks[zone] = list;
                }

                var index = list.Count;
                while (index > 0 && list[index - 1].At > at)
                {
                    index--;
                }

                // Same time: a commit and a reset in one second keep the order they were read in.
                for (var i = index - 1; i >= 0 && list[i].At == at; i--)
                {
                    if (list[i].Stage == stage)
                    {
                        return false;
                    }
                }

                list.Insert(index, new StageMark(at, stage));
                return true;
            }
        }

        // Reads one stream of lines in order, remembering the zone last entered.
        public sealed class Reader
        {
            private readonly UntoldStages stages;
            private string? zone;

            internal Reader(UntoldStages stages)
            {
                this.stages = stages;
            }

            // True when the line set or cleared a stage not known before.
            public bool Feed(string rawLine)
            {
                if (!MightMatter(rawLine) || !Eq2LogLine.TryParse(rawLine, out var line))
                {
                    return false;
                }

                var body = line!.Body;
                if (ZoneEntry.TryRead(body, out var entered))
                {
                    zone = entered;
                    return false;
                }

                var reset = ResetCharge.Match(body);
                if (reset.Success)
                {
                    return stages.Add(reset.Groups["zone"].Value.Trim(), line.EpochSeconds, null);
                }

                var set = StageSet.Match(body);
                if (set.Success && zone != null && int.TryParse(set.Groups["stage"].Value, out var stage))
                {
                    return stages.Add(zone, line.EpochSeconds, stage);
                }

                return false;
            }
        }

        private sealed class StageMark
        {
            public StageMark(long at, int? stage)
            {
                At = at;
                Stage = stage;
            }

            public long At { get; }

            public int? Stage { get; }
        }
    }

    // The stage band format, for the page (PageConfigMessage): it builds the same zone names while the user types a
    // dungeon's band width, and reads them back.
    [DataContract]
    public sealed class UntoldBandConfig
    {
        [DataMember(Name = "untoldPattern", Order = 0)]
        public string UntoldPattern { get; private set; } = UntoldStages.UntoldPattern;

        [DataMember(Name = "bandPattern", Order = 1)]
        public string BandPattern { get; private set; } = UntoldStages.BandPattern;

        [DataMember(Name = "rangeLabel", Order = 2)]
        public string RangeLabel { get; private set; } = UntoldStages.RangeLabel;

        [DataMember(Name = "singleLabel", Order = 3)]
        public string SingleLabel { get; private set; } = UntoldStages.SingleLabel;

        [DataMember(Name = "defaultWidth", Order = 4)]
        public int DefaultWidth { get; private set; } = UntoldStages.DefaultBandSize;

        [DataMember(Name = "maxWidth", Order = 5)]
        public int MaxWidth { get; private set; } = UntoldStages.MaxBandSize;
    }
}
