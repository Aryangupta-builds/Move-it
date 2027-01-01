"""Source checks for Upgrade Phase 3: Explorer "Sync Selected Folders" and Folder Sync groups.
Run: python -m unittest tools/test_folder_sync_groups.py
These read the source. They do not run the app (no .NET SDK or Windows here); they pin the safety rules and the wiring so they cannot drift silently."""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent


def read(p):
    return (ROOT / p).read_text(encoding="utf-8")


def code(p):
    return "\n".join(l for l in read(p).splitlines() if not l.strip().startswith("//"))


class Explorer(unittest.TestCase):
    def test_switches_match_on_every_side(self):
        dll, shell, app, iss = read("shellext/MoveItMenu.cpp"), read("src/App/ShellShare.cs"), read("src/App/App.xaml.cs"), read("installer/installer.iss")
        for sw in ("--sync", "--synccount", "--synctoolong"):
            self.assertIn(sw, dll)
        self.assertIn('SyncSwitch = "--sync"', shell)
        self.assertIn('SyncCountSwitch = "--synccount"', shell)
        self.assertIn('SyncTooLongSwitch = "--synctoolong"', shell)
        self.assertIn("ShellShare.SyncSwitch", app)            # early hand-off to a running Move It
        self.assertIn("QueueSync", shell)
        self.assertIn("QueueSync", app)

    def test_store_command_is_hidden_unless_two_or_more_folders_and_is_one_start(self):
        c = read("shellext/MoveItMenu.cpp")
        self.assertIn("count < 2", c)
        self.assertIn("Kind::Sync && !SeveralFolders", c)
        self.assertIn("SIATTRIBFLAGS_OR, SFGAO_STREAM", c)     # a .zip is not a folder to the person
        body = c[c.index("static HRESULT OpenSync"):c.index("// all chosen paths go in as few starts")]
        self.assertEqual(body.count("Start(exe"), 1)             # the WHOLE selection in ONE start: never split into several groups
        self.assertIn("--synctoolong", body)
        self.assertIn("std::to_wstring(count)", body)
        self.assertEqual(code("shellext/MoveItMenu.cpp").count("CreateProcessW"), 1)

    def test_direct_build_verb_has_player_model_and_quoted_path(self):
        iss = read("installer/installer.iss")
        self.assertIn("MoveIt.SyncFolders", iss)
        self.assertIn('--sync ""%1""', iss)
        self.assertRegex(iss, r'MoveIt\.SyncFolders"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"')
        self.assertRegex(iss, r'MoveIt\.SyncFolders"; ValueType: string; ValueName: "MUIVerb".*uninsdeletekey')   # uninstall removes it

    def test_store_gate_and_integration_table(self):
        self.assertRegex(read("src/App/StoreEdition.cs"), r"\[StoreFeature\.ExplorerSyncFolders\]\s*=\s*\(FeatureState\.Full,\s*FeatureState\.Full\)")
        self.assertIn("StoreFeature.ExplorerSyncFolders", read("src/App/ExplorerIntegration.cs"))

    def test_arrival_is_merged_validated_and_never_starts_a_sync(self):
        ui = read("src/Sync/SyncGroupUi.cs")
        q = ui[ui.index("public async void QueueSync"):ui.index("async void SyncGroups_Click")]
        self.assertIn("Task.Delay", q)                           # per-folder starts are merged into one page
        self.assertIn("SyncSetup", q)
        self.assertNotIn("RunGroupInteractive", q)               # arriving from Explorer only opens the setup page
        shell = read("src/App/ShellShare.cs")
        self.assertIn("Directory.Exists", shell[shell.index("SyncSwitch))   //"):shell.index("SyncSwitch))   //") + 400])


class Engine(unittest.TestCase):
    def setUp(self):
        self.eng = read("src/Sync/SyncGroupEngine.cs")
        self.ui = read("src/Sync/SyncGroupUi.cs")
        self.model = read("src/Sync/SyncGroupModel.cs")

    def test_no_cloud_or_network_in_group_sync(self):
        for f in ("src/Sync/SyncGroupEngine.cs", "src/Sync/SyncGroupModel.cs", "src/Sync/SyncGroupRunner.cs", "src/Sync/SyncGroupUi.cs"):
            c = code(f)
            for banned in ("HttpClient", "WebClient", "TcpClient", "Socket", "WebRequest"):
                self.assertNotIn(banned, c, f)

    def test_unreachable_or_unreadable_is_never_read_as_deleted(self):
        self.assertIn("GroupUnavailableException(missing)", self.eng)
        self.assertIn("IsUnknown(rel)", self.eng)               # files in a folder that could not be opened are not judged
        self.assertIn("plan.Skipped.Add(rel)", self.eng)
        self.assertIn("FileAttributes.ReparsePoint", self.eng)   # links and junctions are not followed
        self.assertIn("looksEmpty", self.eng)                    # a folder that suddenly looks empty blocks automatic deletion

    def test_deletion_safety(self):
        self.assertIn("approvedDeletes.Contains(d.Rel)", self.eng)
        self.assertIn("if (r.FirstRun) continue;", self.eng)
        self.assertIn("if (run.FirstRun) run.State.Files = new", self.eng)       # no baseline entries exist before the first sync
        self.assertIn("Trash(d.Rel, stamp", self.eng)                     # moved to .moveit-sync-trash, never erased
        for banned in ("File.Delete(", "Directory.Delete(", "Net.TryDelete"):
            self.assertNotIn(banned, code("src/Sync/SyncGroupEngine.cs").replace("File.Delete(t)", ""), banned)
        self.assertIn("DeletePolicy.AutoToTrash && !r.FirstRun && r.Group.Baselined && !r.Plan.DeleteNeedsApproval", self.eng)
        self.assertIn("Math.Max(10, state.Files.Count / 4)", self.eng)    # a large batch always needs a person

    def test_conflicts_are_never_guessed(self):
        self.assertIn('"delete-vs-edit"', self.eng)
        self.assertIn('c.Kind == "delete-vs-edit" ? "newer"', self.eng)   # a policy never deletes an edited file
        self.assertIn("changed again after it was checked", self.eng)     # a stale review cannot overwrite a newer edit
        self.assertIn("stamp, hereHash", self.eng)                        # a replaced version is saved in the same atomic swap

    def test_writes_are_atomic_and_checked(self):
        self.assertIn("to.Write(rel, r.Stream, r.Size, r.MTimeTicks, r.Sha", self.eng)   # LocalSide: temp file, checksum, replace
        self.assertIn(".moveit-tmp", self.eng)
        self.assertIn("FreeSpace()", self.eng)
        self.assertIn("File.Move(tmp, ListPath, true)", self.model)       # config and state are replaced in one step
        self.assertIn("SaveState(g.Id, st)", self.eng)

    def test_one_way_never_assumed_and_two_way_is_a_choice(self):
        s = self.ui[self.ui.index("var dir = new RadioButtons"):self.ui.index("source.SelectionChanged")]
        self.assertIsNone(re.search(r"dir\.SelectedIndex\s*=[^=]", s))                        # no default direction
        self.assertIn("Choose how the folders should sync.", self.ui)
        self.assertIn("One-way needs exactly one source folder.", self.eng)

    def test_confirmation_and_first_run_preview(self):
        i = self.ui.index("start.Click += async")
        block = self.ui[i:i + 4200]
        self.assertLess(block.index("bool yes = await Confirm("), block.index("SyncGroupStore.Add"))   # confirmed first, created second
        self.assertIn("Create this sync group?", block)
        self.assertIn("Start the first sync?", self.ui)
        self.assertIn("nothing is deleted", self.ui)
        # monitoring never starts before the first sync was done by the person
        self.assertIn("!g.Baselined", read("src/Sync/SyncGroupRunner.cs"))
        self.assertIn("!g.Baselined", read("src/Sync/SyncGroupRunner.cs")[read("src/Sync/SyncGroupRunner.cs").index("static async Task RunAuto"):])

    def test_folder_rules(self):
        self.assertIn("One folder is inside another", self.eng)
        self.assertIn("The same folder is in the list twice", self.eng)
        self.assertIn("Choose at least two folders.", self.eng)
        self.assertIn("BadFolder", self.eng)

    def test_management_controls_exist(self):
        for word in ("Sync now", "Pause", "Resume", "Stop syncing this group", "Recent activity and errors", "Change options", "Resolve", "Review"):
            self.assertIn(word, self.ui)
        r = read("src/Sync/SyncGroupRunner.cs")
        for api in ("public static void Pause", "public static void Resume", "public static void Remove", "public static void CancelRun", "public static void StartAll"):
            self.assertIn(api, r)
        self.assertIn("SyncGroupRunner.StartAll()", read("src/App/App.xaml.cs"))

    def test_persistence_types_are_registered_for_source_gen(self):
        j = read("src/Core/AppJson.cs")
        self.assertIn("List<SyncGroup>", j)
        self.assertIn("SyncGroupState", j)

    def test_entry_points_and_search(self):
        self.assertIn('Title="Sync groups (several folders)"', read("src/App/MainWindow.xaml"))
        self.assertIn('"Sync groups (several folders)"', read("src/Search/SettingsCatalog.cs"))
        self.assertIn("SyncGroups_Click", read("src/App/UtilitiesUi.cs"))
        self.assertIn("SyncGroups_Click", read("src/Sync/SyncDash.cs"))

    def test_old_pair_engine_is_untouched_except_visibility(self):
        f = read("src/Sync/FolderSync.cs")
        self.assertIn("internal static bool SameSig", f)


class Limitations(unittest.TestCase):
    """The first version listed these as limitations; these checks pin the fixes."""

    def test_store_has_its_own_top_level_command_for_folders_only(self):
        c, m = read("shellext/MoveItMenu.cpp"), read("store/Package.appxmanifest.template")
        self.assertIn("class __declspec(uuid", c)
        self.assertEqual(c.count("__declspec(uuid"), 2)
        self.assertIn("CoCreatableClass(SyncRoot);", c)
        self.assertIn("Sync Selected Folders with MOVE IT", c)
        self.assertIn("SeveralFolders(items) ? ECS_ENABLED : ECS_HIDDEN", c)
        self.assertIn("static const ULONG Count = 4;", c)            # no longer nested inside "Share with MOVE IT"
        i = m.index('Verb Id="MoveItSyncFolders"')
        self.assertIn('Type="Directory"', m[m.rfind("<desktop5:ItemType", 0, i):i])   # folders only, never files

    def test_interrupted_big_files_resume_and_locked_files_are_retried(self):
        side, eng = read("src/Sync/SyncSide.cs"), read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("public async Task WriteResumable", side)
        body = side[side.index("public async Task WriteResumable"):side.index("public Task<bool> Rename(string from")]
        self.assertIn("SequenceEqual", body)                              # the partial is compared with the current source before it is trusted
        self.assertIn("Checksum mismatch", body)                           # and the whole file is still checked at the end
        self.assertIn("ls.WriteResumable", eng)
        self.assertIn("Locked(ex)", eng)
        self.assertIn("TimeSpan.FromDays(3)", eng)                         # partial copies are kept long enough to resume
        r = read("src/Sync/SyncGroupRunner.cs")
        self.assertIn("ScheduleRetry(id, TimeSpan.FromMinutes(2), 5)", r)  # bounded
        self.assertIn("ScheduleRetry(id, TimeSpan.FromMinutes(5), 12)", r)
        self.assertIn("big2.bin.moveit-tmp", read("src/App/SelfTestSyncGroup.cs"))

    def test_folders_and_direction_can_be_changed_and_restart_from_a_first_sync(self):
        ui = read("src/Sync/SyncGroupUi.cs")
        self.assertIn("SyncGroup? edit = null", ui)
        self.assertIn("Change folders or direction", ui)
        blk = ui[ui.index("if (structural) { x.Baselined = false;"):][:400]
        self.assertIn("PendingConflicts = 0", blk)
        self.assertIn("SaveState(edit.Id, new SyncGroupState())", ui)      # the old baseline cannot turn an added folder into "everything deleted"
        self.assertIn("SyncGroupRunner.IsRunning(edit.Id)", ui)            # not while it is syncing

    def test_late_folders_join_the_open_setup_page(self):
        ui = read("src/Sync/SyncGroupUi.cs")
        self.assertIn("syncIntake(got, dec)", ui)
        self.assertIn("syncIntake == null && (Sending || dialogOpen || toolBusy)", ui)   # an open setup page takes the folder; only otherwise is the selection kept waiting
        self.assertIn("finally { syncIntake = null; }", ui)

    def test_automatic_sync_offers_to_start_with_windows(self):
        ui = read("src/Sync/SyncGroupUi.cs")
        self.assertIn("OfferStartupForSync", ui)
        self.assertIn("StartupReg.Explain(st)", ui)                        # Windows may forbid it: the reason is explained, never forced
        self.assertIn("Start with Windows", ui)
        self.assertIn("Not now", ui[ui.index("Keep automatic sync running?"):][:300])


class Remaining(unittest.TestCase):
    def test_direct_build_uses_the_counting_handler_when_the_dll_is_installed(self):
        iss, ci = read("installer/installer.iss"), read(".github/workflows/build.yml")
        self.assertIn('Source: "..\\shellext\\bin\\MoveItMenu.dll"', iss)
        self.assertIn("skipifsourcedoesntexist", iss)                      # optional: a missing DLL falls back to the plain verb
        self.assertIn("restartreplace", iss)                               # Explorer keeps the DLL loaded
        dll = re.findall(r'uuid\("([0-9A-F-]{36})"\)', read("shellext/MoveItMenu.cpp"))[1]
        self.assertIn("{{" + dll + "}", iss)
        self.assertRegex(iss, r'MoveIt\.SyncFolders"; ValueType: string; ValueName: "ExplorerCommandHandler".*Check: ShellDllPresent')
        self.assertRegex(iss, r'MoveIt\.SyncFolders\\command".*--sync ""%1"".*Check: not ShellDllPresent')   # never both at once
        self.assertIn("function ShellDllPresent: Boolean;", iss)
        self.assertLess(ci.index("Build the right-click helper DLL (shipped with the installer"), ci.index("Build the inner installer"))

    def test_automatic_groups_keep_move_it_running_in_the_tray(self):
        w = read("src/App/MainWindow.xaml.cs")
        i = w.index("SyncGroupRunner.HasAutomaticGroups()")
        self.assertIn("AppWindow.Hide()", w[i:i + 400])
        self.assertIn("!exitRequested", w[i - 80:i + 40])                   # Exit in the tray menu still really exits
        self.assertIn("public static bool HasAutomaticGroups", read("src/Sync/SyncGroupRunner.cs"))


if __name__ == "__main__":
    unittest.main()


class SafetyFixPhase7(unittest.TestCase):
    """Phase 7: pins the fixes for the source review (string literal, overwrite race, links, unreadable entries, failed deletions, overlapping groups)."""

    def test_no_unescaped_quotes_inside_the_change_folders_caption(self):
        ui = read("src/Sync/SyncGroupUi.cs")
        self.assertIn('changed with \\"Change folders or direction\\". Files', ui)
        self.assertNotIn('changed with "Change folders', ui)

    def test_a_file_that_appears_during_a_sync_is_never_overwritten(self):
        side, eng = read("src/Sync/SyncSide.cs"), read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("File.Move(tmp, dst, false)", side)                      # new target: Windows itself refuses to replace
        self.assertIn("bool mustBeNew = false, FileSig? replaces = null", side)
        self.assertIn("op.Seen[t] =", eng)                                     # the plan remembers what each target looked like
        self.assertIn("CopyOne(from, to, op.Rel, ct, fresh, fresh ? null : seen, stamp, keepHash)", eng)
        self.assertIn("CopyOne(from, to, op.Rel, ct, true)", eng)              # the rename fallback never overwrites either

    def test_links_are_checked_for_the_root_its_parents_and_the_sync_trash(self):
        side, eng = read("src/Sync/SyncSide.cs"), read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("public static string? LinkProblem", side)
        self.assertIn("SyncScan.EnsureNoLinks(root, t)", side)                 # trash path
        self.assertIn("SyncScan.EnsureNoLinks(root, full)", side)              # every other path
        self.assertIn("SyncScan.LinkProblem(f.Path)", eng)                     # setup page and Prepare
        self.assertIn("SyncScan.IsLink(root)", eng)                            # the scanner refuses a root that is a link

    def test_an_entry_that_cannot_be_inspected_is_unknown_not_deleted(self):
        eng = read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("UnknownEntries", eng)
        self.assertIn("r.UnknownEntries.Add(rel); continue;", eng)             # links and placeholders too
        self.assertNotIn("it is simply not part of this scan", eng)

    def test_a_failed_deletion_stays_pending_and_keeps_its_baseline(self):
        eng = read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("finishedDeletes", eng)
        self.assertIn("if (clean) { st.Files.Remove(d.Rel); finishedDeletes.Add(d.Rel); }", eng)
        self.assertIn("!finishedDeletes.Contains(d.Rel) || r.FirstRun", eng)

    def test_groups_cannot_overlap_each_other(self):
        eng, ui = read("src/Sync/SyncGroupEngine.cs"), read("src/Sync/SyncGroupUi.cs")
        self.assertIn("OverlapWithOtherGroups(g.Folders, g.Id)", eng)          # Prepare refuses a saved group that overlaps
        self.assertIn("OverlapWithOtherGroups(folders, edit?.Id)", ui)         # the setup page explains it


class SafetyFixPhase71(unittest.TestCase):
    """Phase 7.1: content check before replacing, and 'cannot be inspected' is never 'not there'."""

    def test_replacing_an_existing_file_needs_the_same_content_not_only_size_and_time(self):
        eng = read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("SeenHash", eng)
        self.assertIn("op.SeenHash[t] = await hash(t, op.Rel, ct)", eng)
        self.assertIn("could not be confirmed as the version that was checked", eng)
        self.assertLess(eng.index("could not be confirmed"), eng.index("CopyOne(from, to, op.Rel, ct, fresh, fresh ? null : seen, stamp, keepHash)"))   # the quick hash check comes first; the atomic swap re-verifies

    def test_stat_and_trash_tell_missing_from_inaccessible(self):
        side = read("src/Sync/SyncSide.cs")
        i = side.index("static bool Present(string p)")
        self.assertIn("FileNotFoundException or DirectoryNotFoundException", side[i:i + 400])
        stat = side[side.index("public Task<FileSig?> Stat(string rel"):side.index("public Task<SyncRead> OpenRead(string rel")]
        self.assertNotIn("catch {", stat)                                   # no catch-all that turns errors into "missing"
        self.assertNotIn("fi.Exists", stat)
        tail = side[side.index("public Task Archive(string rel"):side.index("public void Dispose() { }")]
        self.assertNotIn("File.Exists(p)", tail)                            # FileInfo/File.Exists hide access errors

    def test_self_test_covers_swapped_content_and_a_file_that_appears(self):
        t = read("src/App/SelfTestSyncGroup.cs")
        self.assertIn("same size, same time", t)
        self.assertIn("appeared during the sync was overwritten", t)


class SafetyFixPhase72(unittest.TestCase):
    """Phase 7.2: the replace is one atomic swap that is verified afterwards; leaf links and folders-in-the-way are refused."""

    def test_replacement_is_an_atomic_swap_verified_by_hash_and_undone_on_mismatch(self):
        side = read("src/Sync/SyncSide.cs")
        body = side[side.index("public async Task WriteResumable"):side.index("public Task<bool> Rename(string from")]
        self.assertIn("File.Replace(tmp, dst, arch, true)", body)
        self.assertIn("File.Replace(arch, dst, null, true)", body)          # undo
        self.assertIn("expectHash", body)
        eng = read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("CopyOne(from, to, op.Rel, ct, fresh, fresh ? null : seen, stamp, keepHash)", eng)
        i = eng.index("could not be confirmed as the version")
        self.assertNotIn("await to.Archive(op.Rel, stamp, ct);   // the version that is replaced", eng[i:i + 800])   # no separate, racy archive step

    def test_the_file_itself_may_not_be_a_link(self):
        side = read("src/Sync/SyncSide.cs")
        self.assertIn("public static void EnsureLeafNotLink", side)
        self.assertIn("SyncScan.EnsureLeafNotLink(full)", side)

    def test_a_folder_in_the_way_is_an_error_not_a_missing_file(self):
        side = read("src/Sync/SyncSide.cs")
        i = side.index("static bool Present(string p)")
        self.assertIn("A folder has the name of a file here", side[i:i + 500])

    def test_self_test_covers_the_undo_the_trash_copy_folders_and_links(self):
        t = read("src/App/SelfTestSyncGroup.cs")
        for s in ("must be put back", "verified swap must save the old version", "must not be read as a missing file", "a file that is a link must not be read"):
            self.assertIn(s, t)


class SafetyFixPhase73(unittest.TestCase):
    """Phase 7.3: no non-atomic replace, protected temp and archive files, unique archive names, conflicts use the same safe swap."""

    def body(self):
        side = read("src/Sync/SyncSide.cs")
        return side[side.index("public async Task WriteResumable"):side.index("public Task<bool> Rename(string from")]

    def test_no_fallback_replace_exists(self):
        b = self.body()
        self.assertNotIn("File.Copy(dst", b)
        self.assertNotIn("File.Move(tmp, dst, true)", b)
        self.assertNotIn("catch (IOException) when (File.Exists(tmp))", b)
        self.assertIn("throw new InvalidOperationException(\"Replacing a file needs", b)     # replace only with hash + archive name
        self.assertIn("File.Replace(tmp, dst, arch, true)", b)

    def test_temp_and_archive_files_are_protected(self):
        side = read("src/Sync/SyncSide.cs")
        b = self.body()
        self.assertIn("SafeFs.CreateTemp(tmp)", b)                               # CreateNew (see SafeFs), never a plain create
        self.assertIn("FileMode.CreateNew", read("src/Sync/SafeFs.cs"))
        self.assertIn("SyncScan.EnsureLeafNotLink(tmp)", b)
        self.assertIn("File.Exists(arch) || Directory.Exists(arch)", b)         # an archived version is never overwritten
        self.assertIn("SyncScan.EnsureLeafNotLink(t)", side)                    # archive / trash leaf
        self.assertIn("File.Copy(p, t, false)", side)
        self.assertIn("File.Move(p, t, false)", side)

    def test_archive_names_are_unique_per_operation(self):
        eng = read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("Guid.NewGuid().ToString(\"N\")", read("src/Sync/SafeFs.cs"))   # Phase 7.4: the whole GUID
        self.assertNotIn("[..8]", read("src/Sync/SafeFs.cs"))
        self.assertNotIn('string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");', eng)
        self.assertEqual(eng.count("NewStamp()"), 4)                              # definition + run + resolve + approved deletions

    def test_conflict_resolution_uses_the_same_safe_swap(self):
        eng = read("src/Sync/SyncGroupEngine.cs")
        core = eng[eng.index("static async Task ResolveCore"):eng.index("public static async Task ResolveConflict")]
        self.assertIn("CopyOne(sides[winner], to, c.Rel, ct, true)", core)
        self.assertIn("CopyOne(sides[winner], to, c.Rel, ct, false, here, stamp, hereHash)", core)
        self.assertNotIn("await CopyOne(sides[winner], to, c.Rel, ct);", core)

    def test_self_test_covers_archive_collision_rule_and_temp_link(self):
        t = read("src/App/SelfTestSyncGroup.cs")
        for x in ("existing archived version must never be overwritten", "no way to replace a file without the verified swap", "link at the temporary name must never be written through"):
            self.assertIn(x, t)


class SafetyFixPhase74(unittest.TestCase):
    """Phase 7.4: the remote receiver and the older two-folder route follow the same safety rules as the group engine."""

    side = read("src/Sync/SyncSide.cs")
    safe = read("src/Sync/SafeFs.cs")
    fs = read("src/Sync/FolderSync.cs")
    host = side[side.index("public static class SyncHost"):]
    put = host[host.index("static async Task<bool> Put"):]
    commit = side[side.index("internal void Commit"):side.index("public Task<bool> Rename(string from")]

    def test_receiver_has_no_overwrite_and_no_own_replace_logic(self):
        h = code("src/Sync/SyncSide.cs")
        h = h[h.index("public static class SyncHost"):]
        for bad in ("File.Move(tmp, path, true)", "File.Copy(p, tp, true)", "File.Move(p, tp, true)", "FileMode.Create,", "File.Move(a, b)", "Net.HashPrefix"):
            self.assertNotIn(bad, h)
        self.assertNotIn(", true)", "\n".join(l for l in h.splitlines() if "File." in l))   # no overwriting File.* call at all in the receiver
        self.assertIn("side.Commit(rel, tmp, intent)", h)                                      # the same commit as local sync
        self.assertIn("side.Archive(", h)
        self.assertIn("side.Trash(", h)
        self.assertIn("side.Rename(", h)

    def test_no_overwriting_file_call_anywhere_in_the_sync_write_path(self):
        for name in ("src/Sync/SyncSide.cs", "src/Sync/FolderSync.cs"):
            for line in code(name).splitlines():
                if "File.Move(" in line or "File.Copy(" in line:
                    self.assertNotRegex(line.replace("p + \".tmp\", p, true", ""), r"File\.(Move|Copy)\([^;]*,\s*true\)", line)   # (the app's own state file is the one exception)

    def test_receiver_requires_an_intent_and_refuses_old_senders(self):
        self.assertIn('mode == "new"', self.host)
        self.assertIn("return null;   // no mode (an older sender) = no write", self.host)
        self.assertIn("safe = 2", self.host)                                   # announced to the sender
        self.assertIn('"exists"', self.put)
        self.assertIn('"changed"', self.put)
        self.assertIn("SyncChangedException", self.put)
        # the sender refuses to write to a receiver that does not announce it
        self.assertIn("void RequireSafe()", self.side)
        for op in ("public async Task Write(", "public Task<bool> Rename(string from", "public async Task Archive(", "public async Task Trash("):
            i = self.side.index(op, self.side.index("public sealed class RemoteSide"))
            self.assertIn("RequireSafe();", self.side[i:i + 700], op)

    def test_receiver_temp_file_is_opened_once_exclusively_and_before_the_sender_is_told(self):
        p = self.put
        self.assertIn("SafeFs.CreateTemp(tmp)", p)
        self.assertIn("SafeFs.OpenPartial(tmp)", p)
        self.assertLess(p.index("SafeFs.OpenPartial(tmp)"), p.index("new { ok = true, off }"))   # the handle is held before \"off\" is sent
        self.assertLess(p.index("new { ok = true, off }"), p.index("side.Commit("))
        self.assertIn("SyncScan.PrepareTemp(tmp, false)", p)

    def test_temp_files_are_validated_on_the_open_handle(self):
        f = self.safe
        self.assertIn("FlagOpenReparsePoint", f)                                # a link is opened as a link, never followed
        self.assertIn("GetFileInformationByHandleEx", f)                        # the attributes are asked of the handle that is held
        self.assertIn("FileShare.None", f)                                      # nobody can swap a temp file while it is open
        self.assertIn("strictLeaf", f)
        w = self.side[self.side.index("public async Task WriteResumable"):self.side.index("internal void Commit")]
        self.assertIn("SafeFs.OpenPartial(tmp)", w)                             # existing partial: opened safely, not File.Exists + new FileStream
        self.assertIn("SafeFs.CreateTemp(tmp)", w)
        self.assertNotIn("new FileStream(tmp", w)
        self.assertNotIn("File.Exists(tmp)", w)
        self.assertIn("SafeFs.SetWriteTime(o, tmp, mtimeTicks)", w)             # the time is set through the handle, not by path
        self.assertIn("SafeFs.OpenRead(", self.side)                            # reads too

    def test_commit_is_shared_and_verified(self):
        c = self.commit
        self.assertIn("File.Move(tmp, dst, false)", c)
        self.assertIn("File.Replace(tmp, dst, arch, true)", c)
        self.assertIn("File.Replace(arch, dst, null, true)", c)                 # undo
        self.assertIn("File.Exists(arch) || Directory.Exists(arch)", c)         # an archive is never overwritten
        self.assertIn("SafeFs.IsLinkAt(dst)", c)                                # a link swapped in for the temp file is undone
        self.assertEqual(self.side.count("File.Replace(tmp, dst, arch, true)"), 1)   # one replace implementation for every route

    def test_archive_names_are_full_guids_and_survive_the_wire(self):
        self.assertIn('Guid.NewGuid().ToString("N")', self.safe)
        self.assertNotIn("[..8]", self.safe)
        self.assertIn("ch == '_'", self.safe)                                   # SafeStamp used to cut a stamp to 20 letters/digits
        self.assertIn("Take(64)", self.safe)
        self.assertIn("SafeFs.CleanStamp(", self.host)
        self.assertNotIn("Take(20)", self.side)
        eng = read("src/Sync/SyncGroupEngine.cs")
        self.assertIn("public static string NewStamp() => SafeFs.UniqueStamp();", eng)
        self.assertNotIn('DateTime.Now.ToString("yyyyMMdd_HHmmss");', self.fs)   # no timestamp-only archive names left

    def test_legacy_two_folder_route_uses_the_shared_safe_code(self):
        f = code("src/Sync/FolderSync.cs")
        self.assertNotIn("File.Copy", f)
        self.assertNotIn("static Dictionary<string, FileSig> Snapshot(string root)", f)
        self.assertIn("ApplyAsync(la, lb, plan, last, approvedDeletes, true, null, ct)", f)
        self.assertIn("PlanAsync(la, lb, last, twoWay, CancellationToken.None)", f)
        self.assertIn("FileSig? TargetSig", f)                                  # the plan remembers what a replaced file looked like
        self.assertIn("new WriteIntent(false, now, stamp, hash)", f)
        self.assertNotIn("to.Archive(", f)                                      # no separate, racy archive step: the swap archives
        self.assertIn("WriteIntent.New", f)
        ui = read("src/Sync/SyncUi.cs")
        self.assertIn("FolderSync.Apply(", ui)                                  # still the entry point; it is now the safe one

    def test_conflict_resolution_on_every_route_uses_the_verified_swap(self):
        f = code("src/Sync/FolderSync.cs")
        r = f[f.index("public static async Task<FileSig?> ResolveAsync"):]
        self.assertNotIn("File.Copy", r)
        self.assertEqual(r.count("CopyOne("), 3)
        self.assertIn("stamp", r)

    def test_remote_failure_does_not_end_the_connection_when_the_exchange_stayed_in_step(self):
        w = self.side[self.side.index("public async Task Write(string rel, Stream src"):self.side.index("async Task<bool> Simple")]
        self.assertIn("catch { broken = true; throw; }", w)                     # failures while bytes are in flight
        i = w.index("catch { broken = true; throw; }")
        self.assertIn("Explain(Err(done))", w[i:])                              # a refusal after the answer is an ordinary per-file error
        self.assertNotIn("broken", w[i + 40:])

    def test_self_test_covers_the_two_folder_route(self):
        t = read("src/App/SelfTestSyncGroup.cs")
        for x in ("a file that appeared after a two-folder plan was overwritten", "full-length unique archive name", "a plain overwrite must not exist on any route", "archive names must use the complete GUID"):
            self.assertIn(x, t)
