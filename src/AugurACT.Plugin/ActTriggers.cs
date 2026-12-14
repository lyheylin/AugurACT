using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Advanced_Combat_Tracker;
using AugurACT.Core.EventTexts;
using AugurACT.Core.Host;

namespace AugurACT.Plugin
{
    // Hands an event text's trigger (EventTrigger, from the page) to ACT. Called on the UI thread.
    internal static class ActTriggers
    {
        // ACT's XML share format on the clipboard, to paste into ACT, a chat channel or a file.
        public static NoticeMessage Copy(EventTrigger? trigger)
        {
            try
            {
                var xml = Check(trigger).ToXml();
                Clipboard.SetText(xml);
                return new NoticeMessage { Text = "Trigger XML copied to the clipboard." };
            }
            catch (ArgumentException ex)
            {
                return new NoticeMessage { Text = ex.Message, Error = true };
            }
            catch (ExternalException ex)
            {
                // Another program has the clipboard open.
                return new NoticeMessage { Text = "Couldn't copy to the clipboard: " + ex.Message, Error = true };
            }
        }

        // Adds it to ACT's custom triggers, as importing its XML would. One with the same regex and category is
        // replaced. editedFrom is the saved trigger it was edited from: when that had another regex or category and
        // ACT still has it, the notice says so, since ACT keeps it as a separate trigger.
        public static NoticeMessage Import(EventTrigger? trigger, EventTrigger? editedFrom = null)
        {
            try
            {
                var t = Check(trigger);
                var act = ToAct(t);
                var main = ActGlobals.oFormActMain;
                var replaced = main.CustomTriggers.ContainsKey(act.Key);
                main.AddEditCustomTrigger(act);
                main.RebuildActiveCustomTriggers();
                var where = string.IsNullOrEmpty(t.Category) ? "" : $" under {t.Category}";
                var text = replaced ? $"Trigger updated in ACT{where}." : $"Trigger added to ACT{where}.";
                if (editedFrom != null && !string.IsNullOrWhiteSpace(editedFrom.Regex))
                {
                    var oldKey = ToAct(editedFrom).Key;
                    if (oldKey != act.Key && main.CustomTriggers.ContainsKey(oldKey))
                    {
                        text += " Its version from before the edit is still in ACT's custom triggers; remove it there if it isn't wanted.";
                    }
                }

                return new NoticeMessage { Text = text };
            }
            catch (ArgumentException ex)
            {
                return new NoticeMessage { Text = ex.Message, Error = true };
            }
            catch (Exception ex)
            {
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: trigger import failed");
                return new NoticeMessage { Text = "ACT couldn't add the trigger: " + ex.Message, Error = true };
            }
        }

        private static CustomTrigger ToAct(EventTrigger t) =>
            new CustomTrigger(t.Regex, t.Sound, t.SoundData ?? "", t.Timer, t.TimerName ?? "", t.ResultsTab)
            {
                Category = t.Category ?? "",
                RestrictToCategoryZone = t.RestrictToZone,
            };

        private static EventTrigger Check(EventTrigger? trigger) =>
            (trigger ?? throw new ArgumentException("The page sent no trigger.")).Checked();
    }
}
