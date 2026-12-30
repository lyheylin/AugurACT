using System;
using System.Text.RegularExpressions;

namespace AugurACT.Core.Eq2
{
    // "You have entered Keramos Caverns: Primordial Strata [Untold Heroic]." The zone name read here is the one fights
    // (FightSplitter), barrages and Untold stages (UntoldStages) are keyed by, so they all read it the same way.
    public static class ZoneEntry
    {
        private static readonly Regex Entered = new Regex(
            @"^You have entered (?::.+?:)?(?<zone>.+)\.$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // A cheap test on a raw line, before parsing it.
        public static bool MightBe(string rawLine) => rawLine.IndexOf("] You have entered ", StringComparison.Ordinal) >= 0;

        // The zone a line's body says was entered.
        public static bool TryRead(string body, out string zone)
        {
            var match = body.StartsWith("You have entered ", StringComparison.Ordinal) ? Entered.Match(body) : Match.Empty;
            zone = match.Success ? match.Groups["zone"].Value : "";
            return match.Success;
        }
    }
}
