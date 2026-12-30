using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Advanced_Combat_Tracker;
using AugurACT.Core.Effects;
using AugurACT.Core.Encounters;
using AugurACT.Core.Host;
using AugurACT.Core.Mechanics;
using AugurACT.Ui;

namespace AugurACT.Plugin
{
    // Connects ACT's encounter list to the page: lists encounters, analyzes them on one background thread,
    // and records fights into the encounter store when the user asks.
    //
    // Fields here hold only reference types. ACT calls GetTypes() before the assembly resolver exists, and a
    // value-type field of a Core type would make that fail (see docs/ARCHITECTURE.md).
    internal sealed class EncounterBridge : IDisposable
    {
        private readonly Action<string> post;
        private readonly Action<string> setStatus;
        private readonly string storePath;
        private readonly EffectImages images;
        private readonly object gate = new object();
        // User requests go first; background analysis fills in the list's counts when nothing else is waiting.
        private readonly Queue<Action> urgentJobs = new Queue<Action>();
        private readonly Queue<Action> backgroundJobs = new Queue<Action>();
        private readonly Dictionary<string, WeakReference> encounters = new Dictionary<string, WeakReference>();
        private readonly Dictionary<string, EncounterSummary> summaries = new Dictionary<string, EncounterSummary>();
        private readonly Thread worker;
        // Untold dungeon stages, from ACT's lines as it reads them and from the log file it was reading already.
        private readonly UntoldStages stages = new UntoldStages();
        private readonly UntoldStages.Reader liveStages;
        // Each Untold dungeon's stages per band. Read by every thread; changed only when an encounter is added.
        private readonly string settingsPath;
        private readonly PluginSettings settings;
        private EncounterStore? store;
        private ScanOptions? scanOptions;
        private bool stopping;
        // The file "Import from" opened, until its "merge-import" arrives. Worker thread only.
        private string? pendingToken;
        private string? pendingText;

        public EncounterBridge(Action<string> post, Action<string> setStatus, string storePath, string settingsPath, EffectImages images)
        {
            this.settingsPath = settingsPath;
            settings = LoadSettings(settingsPath);
            this.post = post;
            this.setStatus = setStatus;
            this.storePath = storePath;
            this.images = images;
            liveStages = stages.NewReader();
            worker = new Thread(Work) { IsBackground = true, Name = "AugurACT analysis", Priority = ThreadPriority.BelowNormal };
            worker.Start();
            new Thread(ReadStagesFromLog) { IsBackground = true, Name = "AugurACT stages", Priority = ThreadPriority.BelowNormal }.Start();
        }

        // Called on ACT's parse thread with every line it reads, live or imported.
        public void OnLogLine(string line)
        {
            liveStages.Feed(line);
        }

        // Fights ACT parsed before the plugin was enabled had their stage committed before it could see the lines, so
        // the log ACT is reading is read once for them. The list is sent again when that finds a stage.
        private void ReadStagesFromLog()
        {
            try
            {
                var path = ActGlobals.oFormActMain.LogFilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return;
                }

                var reader = stages.NewReader();
                var found = false;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var text = new StreamReader(stream))
                {
                    string? line;
                    while ((line = text.ReadLine()) != null && !stopping)
                    {
                        found |= reader.Feed(line);
                    }
                }

                if (found && !stopping)
                {
                    OnUiThread(SendList);
                }
            }
            catch (Exception ex)
            {
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: reading Untold stages from the log failed");
            }
        }

        // Called on the UI thread with a message from the page.
        public void OnPageMessage(string json)
        {
            var request = HostMessages.ParseRequest(json);
            switch (request?.Type)
            {
                case HostMessages.Ready:
                    post(HostMessages.ToJson(new PageConfigMessage()));
                    SendList();
                    Enqueue(SendEncounterData, urgent: true);
                    break;
                case HostMessages.List:
                    SendList();
                    Enqueue(SendEncounterData, urgent: true);
                    break;
                case HostMessages.Analyze when request.Id != null:
                    var id = request.Id;
                    Enqueue(() => Analyze(id, force: true), urgent: true);
                    break;
                case HostMessages.EncounterNpcs when request.Id != null:
                    var npcsId = request.Id;
                    Enqueue(() => SendEncounterNpcs(npcsId), urgent: true);
                    break;
                case HostMessages.UpdateEncounter when request.Id != null:
                    var updateId = request.Id;
                    var bosses = request.Bosses ?? new List<string>();
                    var folder = request.Folder;
                    var toBase = request.Base;
                    var bandWidth = request.BandWidth;
                    Enqueue(() => UpdateEncounter(updateId, bosses, folder, toBase, bandWidth), urgent: true);
                    break;
                // On the UI thread: the clipboard and ACT's trigger list belong to it.
                case HostMessages.CopyTrigger:
                    post(HostMessages.ToJson(ActTriggers.Copy(request.Trigger)));
                    break;
                case HostMessages.ImportTrigger:
                    post(HostMessages.ToJson(ActTriggers.Import(request.Trigger)));
                    break;
                // Built on the worker thread, which owns the store; the file dialogs run on the UI thread.
                case HostMessages.ExportData:
                    var exportName = request.Name;
                    var picks = request.Picks ?? new List<ExportPick>();
                    Enqueue(() => Export(exportName, picks), urgent: true);
                    break;
                case HostMessages.ImportData:
                    ChooseImport(from: false);
                    break;
                case HostMessages.RevertImport:
                    Enqueue(RevertImport, urgent: true);
                    break;
                case HostMessages.ImportFrom:
                    ChooseImport(from: true);
                    break;
                case HostMessages.MergeImport:
                    var token = request.Token;
                    var mergePicks = request.Picks ?? new List<ExportPick>();
                    Enqueue(() => MergeImport(token, mergePicks), urgent: true);
                    break;
                // OCR blocks, so it runs on the worker thread with the user's other requests.
                case HostMessages.AddEffectImage:
                    var imageRequest = request;
                    Enqueue(() => AddEffectImage(imageRequest), urgent: true);
                    break;
                // Edits to the encounters data that features declare in Core (StoreEditSet).
                case var type when StoreEditSet.TryGet(type, out var edit):
                    Enqueue(() => EditStore(edit, json), urgent: true);
                    break;
            }
        }

        // Called on ACT's parse thread when an encounter ends.
        public void OnCombatEnd(EncounterData encounter)
        {
            var info = Describe(encounter);
            if (info == null)
            {
                return;
            }

            lock (gate)
            {
                encounters[info.Id] = new WeakReference(encounter);
            }

            post(HostMessages.ToJson(new EncounterListMessage { Replace = false, Items = { info } }));
            var id = info.Id;
            Enqueue(() => Analyze(id, force: false), urgent: true);
        }

        public void Dispose()
        {
            lock (gate)
            {
                stopping = true;
                urgentJobs.Clear();
                backgroundJobs.Clear();
                Monitor.PulseAll(gate);
            }
        }

        private void SendList()
        {
            var list = new EncounterListMessage { Replace = true };
            var found = new Dictionary<string, WeakReference>();
            foreach (var encounter in AllEncounters())
            {
                var info = Describe(encounter);
                if (info != null && !found.ContainsKey(info.Id))
                {
                    found[info.Id] = new WeakReference(encounter);
                    list.Items.Add(info);
                }
            }

            list.Items.Sort((a, b) => b.Start.CompareTo(a.Start));
            lock (gate)
            {
                encounters.Clear();
                foreach (var pair in found)
                {
                    encounters[pair.Key] = pair.Value;
                }

                foreach (var gone in summaries.Keys.Where(k => !found.ContainsKey(k)).ToList())
                {
                    summaries.Remove(gone);
                }
            }

            post(HostMessages.ToJson(list));

            // Fill in barrage counts for the whole list, newest first, without holding up user requests.
            lock (gate)
            {
                backgroundJobs.Clear();
            }

            foreach (var info in list.Items)
            {
                var id = info.Id;
                Enqueue(() => Analyze(id, force: false), urgent: false);
            }

            setStatus($"{list.Items.Count} encounters listed");
        }

        private void Analyze(string id, bool force)
        {
            var message = new AnalysisMessage { Id = id };
            try
            {
                var encounter = Lookup(id);
                var cached = encounter == null ? null : Cached(id, encounter);

                // Background passes skip what's current; a click always answers, from the cache if it can.
                if (cached != null && !force)
                {
                    return;
                }

                message.Summary = cached ?? (encounter == null ? null : Summarize(id, encounter));
                if (message.Summary == null)
                {
                    message.Error = "ACT no longer has this encounter. Refresh the list.";
                }
            }
            catch (Exception ex)
            {
                message.Error = "Analysis failed: " + ex.Message;
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: encounter analysis failed");
            }

            post(HostMessages.ToJson(message));
        }

        // A summary is only current while ACT hasn't added lines to the encounter since it was made.
        private EncounterSummary? Cached(string id, EncounterData encounter)
        {
            lock (gate)
            {
                return summaries.TryGetValue(id, out var summary) && summary.TotalLines == encounter.LogLines.Count
                    ? summary
                    : null;
            }
        }

        private EncounterSummary Summarize(string id, EncounterData encounter)
        {
            var lines = CopyLines(encounter);
            var self = string.IsNullOrEmpty(encounter.CharName) ? ActGlobals.charName : encounter.CharName;
            var summary = EncounterSummary.Build(encounter.Title, encounter.ZoneName, lines, self, Allies(encounter), Options());
            lock (gate)
            {
                summaries[id] = summary;
            }

            // ACT keeps adding lines after it reports combat end, especially while importing. Look again once
            // the queue is clear; the line count shows whether anything changed.
            if (encounter.LogLines.Count != lines.Count)
            {
                Enqueue(() => Analyze(id, force: false), urgent: false);
            }

            return summary;
        }

        // ACT appends to LogLines on its parse thread. An enumerator throws when that happens, so copy by index
        // up to the count seen at the start; entries already there don't change.
        private static List<string> CopyLines(EncounterData encounter)
        {
            var source = encounter.LogLines;
            var count = source.Count;
            var lines = new List<string>(count);
            for (var i = 0; i < count && i < source.Count; i++)
            {
                lines.Add(source[i].LogLine);
            }

            return lines;
        }

        private void SendEncounterNpcs(string id)
        {
            var message = new EncounterNpcsMessage { Id = id };
            try
            {
                var encounter = Lookup(id);
                var summary = encounter == null ? null : Cached(id, encounter) ?? Summarize(id, encounter);
                if (encounter == null || summary == null)
                {
                    message.Error = "ACT no longer has this encounter. Refresh the list.";
                }
                else
                {
                    message.Zone = ZoneOf(encounter);
                    if (UntoldStages.IsUntold(encounter.ZoneName))
                    {
                        message.Untold = new UntoldChoice
                        {
                            BaseZone = UntoldStages.BaseZone(encounter.ZoneName),
                            Stage = stages.StageAt(encounter.ZoneName, Epoch(encounter.StartTime)),
                            BandWidth = settings.BandWidth(encounter.ZoneName),
                        };
                    }
                    message.Npcs = EncounterNpcsMessage.Collect(Enemies(encounter), summary.Barrages);
                }
            }
            catch (Exception ex)
            {
                message.Error = "Couldn't list this encounter's NPCs: " + ex.Message;
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: listing NPCs failed");
            }

            post(HostMessages.ToJson(message));
        }

        // toBase and bandWidth are the "Add encounter" dialog's choices for an Untold dungeon's fight (UntoldChoice).
        private void UpdateEncounter(string id, List<string> bosses, string? folder, bool toBase, int? bandWidth)
        {
            var message = new EncounterDataMessage { UpdatedId = id, Path = storePath };
            try
            {
                var encounter = Lookup(id);
                var summary = encounter == null ? null : Cached(id, encounter) ?? Summarize(id, encounter);
                if (encounter == null || summary == null)
                {
                    message.Error = "ACT no longer has this encounter. Refresh the list.";
                }
                else if (bosses.Count == 0)
                {
                    message.Error = "Choose at least one main NPC.";
                }
                else
                {
                    var npcs = EncounterNpcsMessage.Collect(Enemies(encounter), summary.Barrages).Select(n => n.Name);
                    var relabel = false;
                    if (UntoldStages.IsUntold(encounter.ZoneName) && bandWidth != null && settings.BandWidth(encounter.ZoneName) == null)
                    {
                        // The first encounter of a dungeon sets its stages per band; later ones keep it.
                        relabel = settings.SetBandWidth(encounter.ZoneName, bandWidth.Value);
                        settings.Save(settingsPath);
                    }

                    var zone = toBase && UntoldStages.IsUntold(encounter.ZoneName) ? UntoldStages.BaseZone(encounter.ZoneName) : ZoneOf(encounter);
                    var current = Store();
                    message.Result = current.Update(zone, bosses, npcs, summary.Barrages, DateTime.Now, folder);
                    current.Save(storePath);
                    if (relabel)
                    {
                        // Fights of the dungeon are listed under bands of the new width.
                        OnUiThread(SendList);
                    }

                    setStatus(message.Result.IsNew ? $"Encounter added: {message.Result.Name}" : $"Fight added to {message.Result.Name}");
                }
            }
            catch (ArgumentException ex)
            {
                // Like a folder deleted since the dialog opened.
                message.Error = ex.Message;
            }
            catch (Exception ex)
            {
                message.Error = "Adding the encounter failed: " + ex.Message;
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: encounters data update failed");
            }

            message.With(Store());
            post(HostMessages.ToJson(message));
        }

        // Runs one StoreEditSet edit, saves, and answers with the encounters data. An edit that changes the scan
        // options (like the event text blacklist) makes every encounter be analyzed again.
        private void EditStore(IStoreEdit edit, string json)
        {
            var message = new EncounterDataMessage { Path = storePath };
            StoreEditResult? result = null;
            try
            {
                var current = Store();
                result = edit.Apply(json, current, DateTime.Now);
                current.Save(storePath);
                message.Notice = result.Notice;
                if (result.ChangesScanOptions)
                {
                    message.Reanalyzing = true;
                    Reanalyze();
                }
            }
            catch (ArgumentException ex)
            {
                message.Error = ex.Message;
            }
            catch (Exception ex)
            {
                message.Error = "Saving the encounters data failed: " + ex.Message;
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: encounters data edit failed (" + edit.Type + ")");
            }

            message.With(Store());
            if (result?.Import == null || message.Error != null)
            {
                post(HostMessages.ToJson(message));
                return;
            }

            // "Save & Import": on the UI thread, which ACT's trigger list belongs to; one notice says both.
            var trigger = result.Import;
            var replaces = result.ImportReplaces;
            try
            {
                ActGlobals.oFormActMain.BeginInvoke(new Action(() =>
                {
                    var imported = ActTriggers.Import(trigger, replaces);
                    if (imported.Error)
                    {
                        message.Error = $"{message.Notice} {imported.Text}";
                    }
                    else
                    {
                        message.Notice = $"{message.Notice} {imported.Text}";
                    }

                    post(HostMessages.ToJson(message));
                }));
            }
            catch (InvalidOperationException)
            {
                // ACT's window is closing.
            }
        }

        private void AddEffectImage(PageRequest request)
        {
            EffectImageMessage message;
            try
            {
                message = EffectImageReader.Add(images, request.RequestId, request.Data, request.AsIcon);
            }
            catch (Exception ex)
            {
                message = new EffectImageMessage { RequestId = request.RequestId, Error = "Saving the image failed: " + ex.Message };
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: effect image failed");
            }

            post(HostMessages.ToJson(message));
        }

        // ---- export and import (.aug files, EncounterExport) ----

        private void Export(string? name, List<ExportPick> picks)
        {
            EncounterExport export;
            string json;
            try
            {
                export = EncounterExport.Create(Store(), picks, name, DateTime.Now, ReadImage);
                json = export.ToJson();
            }
            catch (Exception ex)
            {
                // Like an image file that can't be read.
                post(HostMessages.ToJson(new NoticeMessage { Text = ex is ArgumentException ? ex.Message : "Exporting failed: " + ex.Message, Error = true }));
                return;
            }

            OnUiThread(() =>
            {
                using (var dialog = new SaveFileDialog
                {
                    Title = "Export encounters data",
                    Filter = "AugurACT export (*.aug)|*.aug",
                    DefaultExt = "aug",
                    AddExtension = true,
                    FileName = FileNameOf(export.Name!) + EncounterExport.Extension,
                })
                {
                    if (dialog.ShowDialog(ActGlobals.oFormActMain) != DialogResult.OK)
                    {
                        return;
                    }

                    try
                    {
                        File.WriteAllText(dialog.FileName, json);
                        var count = export.Encounters.Count;
                        post(HostMessages.ToJson(new NoticeMessage
                        {
                            Text = $"Exported {Words.Count(count, "encounter")} to {dialog.FileName}.",
                        }));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        post(HostMessages.ToJson(new NoticeMessage { Text = "Couldn't write the export: " + ex.Message, Error = true }));
                    }
                }
            });
        }

        // On the UI thread (the page's message arrives there): the user picks the file, then the worker imports it,
        // or for "Import from" reads it for the page to pick from.
        private void ChooseImport(bool from)
        {
            string path;
            string text;
            using (var dialog = new OpenFileDialog
            {
                Title = from ? "Add encounters from an export" : "Import encounters data",
                Filter = "AugurACT export (*.aug)|*.aug",
                CheckFileExists = true,
            })
            {
                if (dialog.ShowDialog(ActGlobals.oFormActMain) != DialogResult.OK)
                {
                    return;
                }

                path = dialog.FileName;
            }

            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                post(HostMessages.ToJson(new NoticeMessage { Text = "Couldn't read that file: " + ex.Message, Error = true }));
                return;
            }

            if (from)
            {
                Enqueue(() => OfferImport(path, text), urgent: true);
            }
            else
            {
                Enqueue(() => Import(path, text), urgent: true);
            }
        }

        private void OfferImport(string path, string text)
        {
            try
            {
                var export = EncounterExport.Parse(text);
                pendingToken = Guid.NewGuid().ToString("N");
                pendingText = text;
                post(HostMessages.ToJson(new ImportPickMessage
                {
                    Token = pendingToken,
                    File = path,
                    Name = export.Name,
                    Exported = export.Exported,
                    Folders = export.Folders,
                    Encounters = export.Encounters,
                }));
            }
            catch (ArgumentException ex)
            {
                post(HostMessages.ToJson(new NoticeMessage { Text = ex.Message, Error = true }));
            }
        }

        // Adds the picked encounters of the file "Import from" opened, after saving the current data as for an
        // import, so "revert" undoes it too.
        private void MergeImport(string? token, List<ExportPick> picks) => ChangeData("Adding the encounters failed", message =>
        {
            if (token == null || token != pendingToken || pendingText == null)
            {
                throw new ArgumentException("Choose the file again: the one picked from is no longer open.");
            }

            var export = EncounterExport.Parse(pendingText);
            var current = Store();
            var backup = Backup(current);
            var result = export.MergeInto(current, picks, images.Save);
            EncounterStore.WriteFile(BackupPath, backup);
            current.Save(storePath);
            store = null;
            pendingToken = pendingText = null;

            var parts = new List<string>();
            if (result.Added.Count > 0)
            {
                parts.Add($"{result.Added.Count} added");
            }

            if (result.Replaced.Count > 0)
            {
                parts.Add($"{result.Replaced.Count} replaced");
            }

            if (result.FoldersCreated > 0)
            {
                parts.Add($"{Words.Count(result.FoldersCreated, "new folder")}");
            }

            message.Notice = $"Encounters from {export.Name}: {string.Join(", ", parts)}. The data before it is saved in {BackupPath}.";
            message.Revertable = true;
            setStatus("Encounters imported");
        });

        // All of the encounters data as it was before the last import, with its images.
        private string BackupPath => Path.Combine(Path.GetDirectoryName(storePath) ?? "", "AugurACT.before-import" + EncounterExport.Extension);

        // All of current as an export, for BackupPath.
        private string Backup(EncounterStore current) =>
            EncounterExport.Create(current, null, "Before import " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"), DateTime.Now, ReadImage).ToJson();

        // Replaces the encounters data with the export's, after saving all of the current data (with its images)
        // as an export (BackupPath), which "revert" or importing that file brings back.
        private void Import(string path, string text) => ChangeData("Importing failed", message =>
        {
            var export = EncounterExport.Parse(text);
            var current = Store();
            EncounterStore.WriteFile(BackupPath, Backup(current));
            message.Notice = $"Imported {export.Name ?? Path.GetFileName(path)}: {Replace(export, current)}. The data it replaced is saved in {BackupPath}.";
            message.Revertable = true;
            setStatus("Encounters data imported");
        });

        // Puts back what was saved before the last import, without saving the imported data in its place.
        private void RevertImport() => ChangeData("Reverting the import failed", message =>
        {
            if (!File.Exists(BackupPath))
            {
                throw new ArgumentException("There's no import to revert: " + BackupPath + " isn't there.");
            }

            message.Notice = $"Import reverted: the encounters data is back as it was before it ({Replace(EncounterExport.Parse(File.ReadAllText(BackupPath)), Store())}).";
            setStatus("Import reverted");
        });

        // Runs a change that replaces or adds to the encounters data, and answers with the data. An ArgumentException
        // is a message for the user; anything else is logged, and the data is read again from the file, which a
        // failed change leaves as it was.
        private void ChangeData(string failed, Action<EncounterDataMessage> change)
        {
            var message = new EncounterDataMessage { Path = storePath };
            try
            {
                change(message);
            }
            catch (ArgumentException ex)
            {
                message.Error = ex.Message;
            }
            catch (Exception ex)
            {
                store = null;
                message.Error = failed + ": " + ex.Message;
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: " + failed);
            }

            message.With(Store());
            post(HostMessages.ToJson(message));
        }

        // Saves the export's data as the encounters data and loads it again. Says what's there now.
        private string Replace(EncounterExport export, EncounterStore current)
        {
            export.ToStore(current, images.Save).Save(storePath);
            store = null;
            var loaded = Store();
            return Words.Count(loaded.Encounters.Count, "encounter")
                + (loaded.Folders.Count > 0 ? $" in {Words.Count(loaded.Folders.Count, "folder")}" : "");
        }

        private byte[]? ReadImage(string name)
        {
            var file = Path.Combine(images.Folder, name);
            return EffectImages.IsValidName(name) && File.Exists(file) ? File.ReadAllBytes(file) : null;
        }

        private static string FileNameOf(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            return clean.Length > 0 ? clean : "AugurACT encounters";
        }

        private static void OnUiThread(Action action)
        {
            try
            {
                ActGlobals.oFormActMain.BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // ACT's window is closing.
            }
        }

        private void Reanalyze()
        {
            scanOptions = null;
            List<string> ids;
            lock (gate)
            {
                summaries.Clear();
                backgroundJobs.Clear();
                ids = encounters.Keys.ToList();
            }

            foreach (var id in ids)
            {
                Enqueue(() => Analyze(id, force: false), urgent: false);
            }
        }

        private ScanOptions Options() => scanOptions ??= ScanOptions.From(Store());

        private void SendEncounterData()
        {
            var message = new EncounterDataMessage { Path = storePath };
            try
            {
                message.With(Store());
            }
            catch (Exception ex)
            {
                message.Error = "Couldn't read encounters data: " + ex.Message;
            }

            post(HostMessages.ToJson(message));
        }

        // Loaded on first use; only the worker thread touches it.
        private EncounterStore Store()
        {
            if (store == null)
            {
                try
                {
                    store = EncounterStore.Load(storePath);
                }
                catch (Exception ex)
                {
                    // Keep the unreadable file for the user rather than overwriting it on the next save.
                    var aside = storePath + ".unreadable-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    File.Move(storePath, aside);
                    setStatus("Encounters data file was unreadable; moved to " + Path.GetFileName(aside));
                    ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: encounters data unreadable");
                    store = new EncounterStore();
                }

                PruneImages(store);
            }

            return store;
        }

        // Images added to an effect dialog but never saved with an effect, or left behind by a removed one. A day's
        // grace keeps those of a dialog that is still open.
        private void PruneImages(EncounterStore current)
        {
            try
            {
                images.Prune(current, DateTime.UtcNow.AddDays(-1));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: pruning effect images failed");
            }
        }

        // ACT's allies decide whose deaths count. ACT changes the list on its parse thread, so a failed read
        // falls back to working it out from the log.
        private static List<string>? Allies(EncounterData encounter)
        {
            try
            {
                return encounter.GetAllies().Select(c => c.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is NullReferenceException)
            {
                return null;
            }
        }

        // Combatants ACT doesn't count as allies, that took part in the fight.
        private static List<EncounterNpc> Enemies(EncounterData encounter)
        {
            var allies = new HashSet<string>(encounter.GetAllies().Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            return encounter.Items.Values
                .Where(c => !allies.Contains(c.Name)
                    && !string.IsNullOrWhiteSpace(c.Name)
                    && !string.Equals(c.Name, "Unknown", StringComparison.OrdinalIgnoreCase)
                    && (c.Damage > 0 || c.DamageTaken > 0))
                .Select(c => new EncounterNpc { Name = c.Name, DamageTaken = c.DamageTaken })
                .ToList();
        }

        private EncounterData? Lookup(string id)
        {
            lock (gate)
            {
                if (encounters.TryGetValue(id, out var weak) && weak.Target is EncounterData known)
                {
                    return known;
                }
            }

            foreach (var encounter in AllEncounters())
            {
                if (Id(encounter) == id)
                {
                    return encounter;
                }
            }

            return null;
        }

        // ACT adds to these lists on its parse thread, so a copy can fail mid-way; try again a few times.
        private static List<EncounterData> AllEncounters()
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var result = new List<EncounterData>();
                    foreach (var zone in ActGlobals.oFormActMain.ZoneList.ToArray())
                    {
                        result.AddRange(zone.Items.ToArray());
                    }

                    return result;
                }
                catch (Exception ex) when (attempt < 3 && (ex is InvalidOperationException || ex is ArgumentException))
                {
                    Thread.Sleep(20);
                }
            }
        }

        private EncounterInfo? Describe(EncounterData encounter)
        {
            // Each zone's merged "All" entry repeats its encounters; the active one is still being parsed.
            if (encounter.Active || string.Equals(encounter.Title, "All", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var lines = encounter.LogLines?.Count ?? 0;
            if (lines == 0)
            {
                return null;
            }

            return new EncounterInfo
            {
                Id = Id(encounter),
                Title = encounter.Title ?? "",
                Zone = ZoneOf(encounter),
                Stage = stages.StageAt(encounter.ZoneName, Epoch(encounter.StartTime)),
                Start = Epoch(encounter.StartTime),
                End = Epoch(encounter.EndTime),
                Lines = lines,
            };
        }

        // ACT's zone name, with the Untold dungeon's stage band behind it (UntoldStages). The list, the encounters data and the
        // page's matching between them all use this; the analysis keeps ACT's name, which the boss catalog knows.
        private string ZoneOf(EncounterData encounter) =>
            stages.Label(encounter.ZoneName, Epoch(encounter.StartTime), settings.BandWidthOrDefault(encounter.ZoneName));

        // A settings file that can't be read is kept aside, so the plugin still starts; it is written again on change.
        private static PluginSettings LoadSettings(string path)
        {
            try
            {
                return PluginSettings.Load(path);
            }
            catch (Exception ex)
            {
                ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: reading the settings failed");
                try
                {
                    File.Copy(path, path + ".unreadable", overwrite: true);
                }
                catch (IOException)
                {
                }

                return new PluginSettings();
            }
        }

        private static string Id(EncounterData encounter)
        {
            var zoneStart = encounter.Parent?.StartTime.Ticks ?? 0;
            return $"{zoneStart:x}-{encounter.StartTime.Ticks:x}-{encounter.EncId}";
        }

        private static long Epoch(DateTime time) =>
            time == DateTime.MinValue ? 0 : new DateTimeOffset(time).ToUnixTimeSeconds();

        private void Enqueue(Action job, bool urgent)
        {
            lock (gate)
            {
                if (stopping)
                {
                    return;
                }

                (urgent ? urgentJobs : backgroundJobs).Enqueue(job);
                Monitor.Pulse(gate);
            }
        }

        private void Work()
        {
            while (true)
            {
                Action job;
                lock (gate)
                {
                    while (urgentJobs.Count == 0 && backgroundJobs.Count == 0 && !stopping)
                    {
                        Monitor.Wait(gate);
                    }

                    if (stopping)
                    {
                        return;
                    }

                    job = urgentJobs.Count > 0 ? urgentJobs.Dequeue() : backgroundJobs.Dequeue();
                }

                try
                {
                    job();
                }
                catch (Exception ex)
                {
                    ActGlobals.oFormActMain.WriteExceptionLog(ex, "AugurACT: background job failed");
                }
            }
        }
    }
}
