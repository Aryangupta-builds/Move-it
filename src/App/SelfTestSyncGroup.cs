namespace MoveIt;

// Upgrade Phase 3 checks for "MoveIt.exe --selftest": the Folder Sync group engine on real temporary folders.
// It touches only a temporary folder under the user's profile (not AppData, which sync groups refuse) and one temporary group entry that is removed again.
// Written, NOT compiled, NOT run yet: the first run on Windows is the first time these checks execute.
public static partial class SelfTest
{
    static async Task SyncGroupCheck(CancellationToken ct)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".moveit-selftest-" + Guid.NewGuid().ToString("N")[..8]);
        string A = Path.Combine(root, "A"), B = Path.Combine(root, "B"), C = Path.Combine(root, "C"), D = Path.Combine(root, "D"), E = Path.Combine(root, "E"), F = Path.Combine(root, "F"), G = Path.Combine(root, "G");
        foreach (var d in new[] { A, B, C, D, E, F, G }) Directory.CreateDirectory(d);
        var made = new List<string>();
        string Sub(string f, params string[] p) => Path.Combine(new[] { f }.Concat(p).ToArray());
        string Text(string path) => File.ReadAllText(path);
        try
        {
            // ---- three folders, two-way, patterns, Unicode names, first sync
            File.WriteAllText(Sub(A, "a.txt"), "one");
            Directory.CreateDirectory(Sub(B, "sub")); File.WriteAllText(Sub(B, "sub", "b ünï ☃.txt"), "two");
            File.WriteAllText(Sub(C, "skip.tmp"), "temp");
            var g = SyncGroupStore.Add(new SyncGroup { Name = "selftest", Mode = GroupMode.TwoWay, Exclude = new() { "*.tmp" }, Folders = new() { new() { Path = A }, new() { Path = B }, new() { Path = C } } });
            made.Add(g.Id);
            using (var run = await SyncGroupEngine.Prepare(g, null, ct))
            {
                Need(run.FirstRun, "a new group must start as a first run");
                Need(run.Plan.Deletes.Count == 0 && run.Plan.Conflicts.Count == 0, "the first sync must never plan a deletion or a conflict here");
                Need(run.Plan.Copies.Sum(c => c.TargetIds.Count) == 4, "first sync should plan 4 copies, planned " + run.Plan.Copies.Sum(c => c.TargetIds.Count));
                var res = await SyncGroupEngine.Execute(run, null, null, ct);
                Need(res.Errors.Count == 0 && !res.Cancelled, "first sync had errors: " + string.Join("; ", res.Errors));
            }
            Need(Text(Sub(C, "a.txt")) == "one" && Text(Sub(A, "sub", "b ünï ☃.txt")) == "two" && Text(Sub(C, "sub", "b ünï ☃.txt")) == "two", "first sync did not copy everything");
            Need(!File.Exists(Sub(A, "skip.tmp")) && !File.Exists(Sub(B, "skip.tmp")), "an excluded file was copied");
            g = SyncGroupStore.Find(g.Id)!; Need(g.Baselined, "the first sync did not set the baseline");

            // ---- a change is copied; a deletion waits for approval (Ask) and nothing is erased
            File.WriteAllText(Sub(B, "a.txt"), "one changed and longer");
            File.Delete(Sub(C, "sub", "b ünï ☃.txt"));
            using (var run = await SyncGroupEngine.Prepare(g, null, ct))
            {
                Need(!run.FirstRun && run.Plan.Deletes.Count == 1 && run.Plan.Conflicts.Count == 0, "second plan should hold exactly one deletion and no conflict");
                Need(run.Plan.Copies.Count == 1 && run.Plan.Copies[0].TargetIds.Count == 2, "the changed file should go to the other two folders");
                var res = await SyncGroupEngine.Execute(run, null, null, ct);
                Need(res.Errors.Count == 0, "second sync had errors: " + string.Join("; ", res.Errors));
            }
            Need(Text(Sub(A, "a.txt")) == "one changed and longer" && Text(Sub(C, "a.txt")) == "one changed and longer", "the change was not copied");
            Need(File.Exists(Sub(A, "sub", "b ünï ☃.txt")) && File.Exists(Sub(B, "sub", "b ünï ☃.txt")), "a deletion was applied without approval");
            Need(SyncGroupStore.Find(g.Id)!.PendingDeletions == 1, "the deletion should wait for review");
            var del = SyncGroupStore.LoadState(g.Id).Deletions.ToList();
            var (n, errs) = await SyncGroupEngine.ApplyDeletes(g.Id, del, ct);
            Need(errs.Count == 0 && n == 2, "approved deletion should move 2 copies to the trash");
            Need(!File.Exists(Sub(A, "sub", "b ünï ☃.txt")) && Directory.Exists(Sub(A, ".moveit-sync-trash")), "the approved file should be in the trash, not erased");

            // ---- a conflict is never guessed (Ask), then resolved with "keep both"
            File.WriteAllText(Sub(A, "a.txt"), "AAAA-1"); File.WriteAllText(Sub(B, "a.txt"), "BBBBBBBB-2");
            using (var run = await SyncGroupEngine.Prepare(g, null, ct))
            {
                Need(run.Plan.Conflicts.Count == 1, "same file changed in two folders must be one conflict");
                await SyncGroupEngine.Execute(run, null, null, ct);
            }
            Need(Text(Sub(A, "a.txt")) == "AAAA-1" && Text(Sub(B, "a.txt")) == "BBBBBBBB-2", "a conflict was overwritten without a decision");
            var conflict = SyncGroupStore.LoadState(g.Id).Conflicts.Single();
            await SyncGroupEngine.ResolveConflict(g.Id, conflict, "both", ct);
            var final = new[] { Text(Sub(A, "a.txt")), Text(Sub(B, "a.txt")), Text(Sub(C, "a.txt")) };
            Need(final.Distinct().Count() == 1, "after resolving, all folders must have the same a.txt");
            Need(new[] { A, B, C }.Sum(f => Directory.GetFiles(f, "a (conflict copy*").Length) >= 1, "keep both must leave a conflict copy");

            // ---- an unplugged folder is "not available", never "everything was deleted"
            var gone = C + "_gone"; Directory.Move(C, gone);
            try
            {
                var threw = false;
                try { using var r = await SyncGroupEngine.Prepare(SyncGroupStore.Find(g.Id)!, null, ct); } catch (GroupUnavailableException) { threw = true; }
                Need(threw, "a missing folder must stop the run");
                Need(File.Exists(Sub(A, "a.txt")) && File.Exists(Sub(B, "a.txt")), "files were touched while a folder was missing");
            }
            finally { Directory.Move(gone, C); }

            // ---- one-way: only the source is copied; extras and edits in the destination are left alone
            File.WriteAllText(Sub(D, "x.txt"), "from source"); File.WriteAllText(Sub(E, "only-here.txt"), "mine");
            var g2 = SyncGroupStore.Add(new SyncGroup { Name = "selftest one-way", Mode = GroupMode.OneWay, Folders = new() { new() { Path = D, IsSource = true }, new() { Path = E } } });
            made.Add(g2.Id);
            using (var run = await SyncGroupEngine.Prepare(g2, null, ct)) { var res = await SyncGroupEngine.Execute(run, null, null, ct); Need(res.Errors.Count == 0, "one-way first sync had errors"); }
            Need(Text(Sub(E, "x.txt")) == "from source" && !File.Exists(Sub(D, "only-here.txt")), "one-way copied the wrong direction");
            File.WriteAllText(Sub(E, "x.txt"), "edited in destination, longer");
            g2 = SyncGroupStore.Find(g2.Id)!;
            using (var run = await SyncGroupEngine.Prepare(g2, null, ct)) Need(run.Plan.Pending == 0, "an edit in a one-way destination must be left alone");

            // ---- a big file continues from a matching partial copy; a partial copy that does not match is discarded; both end up correct
            var big = new byte[(int)(Net.ResumeMin + 1_000_000)]; new Random(7).NextBytes(big);
            File.WriteAllBytes(Sub(F, "big.bin"), big); File.WriteAllBytes(Sub(F, "big2.bin"), big);
            File.WriteAllBytes(Sub(G, "big.bin.moveit-tmp"), big.AsSpan(0, 30_000_000).ToArray());                 // a true start of the file
            var junk = new byte[30_000_000]; new Random(8).NextBytes(junk); File.WriteAllBytes(Sub(G, "big2.bin.moveit-tmp"), junk);   // not the start of the file
            var g3 = SyncGroupStore.Add(new SyncGroup { Name = "selftest resume", Mode = GroupMode.TwoWay, Folders = new() { new() { Path = F }, new() { Path = G } } });
            made.Add(g3.Id);
            using (var run = await SyncGroupEngine.Prepare(g3, null, ct)) { var res = await SyncGroupEngine.Execute(run, null, null, ct); Need(res.Errors.Count == 0, "big file copy had errors: " + string.Join("; ", res.Errors)); }
            var want = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(big));
            foreach (var name in new[] { "big.bin", "big2.bin" })
            {
                using var fs = File.OpenRead(Sub(G, name));
                Need(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)) == want, name + " is not identical after resuming");
                Need(!File.Exists(Sub(G, name + ".moveit-tmp")), "a partial file was left behind for " + name);
            }

            // ---- Phase 7.1: a destination swapped for other content of the same size and time after the plan is never replaced
            string H = Sub(root, "H"), I = Sub(root, "I"); Directory.CreateDirectory(H); Directory.CreateDirectory(I);
            File.WriteAllText(Sub(H, "s.txt"), "aaaa"); File.WriteAllText(Sub(I, "s.txt"), "aaaa");
            var same = File.GetLastWriteTimeUtc(Sub(H, "s.txt")); File.SetLastWriteTimeUtc(Sub(I, "s.txt"), same);
            var g4 = SyncGroupStore.Add(new SyncGroup { Name = "selftest-sig", Mode = GroupMode.TwoWay, Folders = new() { new() { Path = H }, new() { Path = I } } });
            made.Add(g4.Id);
            using (var run0 = await SyncGroupEngine.Prepare(g4, null, ct)) await SyncGroupEngine.Execute(run0, null, null, ct);
            g4 = SyncGroupStore.Find(g4.Id)!;
            File.WriteAllText(Sub(H, "s.txt"), "bbbbb");
            using (var run = await SyncGroupEngine.Prepare(g4, null, ct))
            {
                Need(run.Plan.Copies.Count == 1 && run.Plan.Copies[0].TargetIds.Count == 1, "the changed file should be planned for one destination");
                File.WriteAllText(Sub(I, "s.txt"), "cccc"); File.SetLastWriteTimeUtc(Sub(I, "s.txt"), same);   // other content, same size, same time
                var res = await SyncGroupEngine.Execute(run, null, null, ct);
                Need(res.Errors.Count == 1 && Text(Sub(I, "s.txt")) == "cccc", "a destination with swapped content was replaced or not reported");
            }
            // a file that appears after the plan is never overwritten
            File.WriteAllText(Sub(H, "t.txt"), "new file");
            using (var run = await SyncGroupEngine.Prepare(g4, null, ct))
            {
                File.WriteAllText(Sub(I, "t.txt"), "someone else");
                var res = await SyncGroupEngine.Execute(run, null, null, ct);
                Need(Text(Sub(I, "t.txt")) == "someone else" && res.Errors.Count >= 1, "a file that appeared during the sync was overwritten");
            }

            // ---- Phase 7.2: swap is atomic and verified; folders and links in the way are refused
            {
                var ls = new LocalSide(H);
                File.WriteAllText(Sub(H, "r.txt"), "xxxx"); var rfi = new FileInfo(Sub(H, "r.txt")); var rsig = new FileSig(rfi.Length, rfi.LastWriteTimeUtc.Ticks);
                byte[] nb = System.Text.Encoding.UTF8.GetBytes("new!"); string nbSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(nb));
                bool refused = false;
                try { using var ms = new MemoryStream(nb); await ls.WriteResumable("r.txt", ms, nb.Length, DateTime.UtcNow.Ticks, () => Task.FromResult<string?>(nbSha), ct, false, rsig, "20000101_000000", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("yyyy")))); }
                catch (IOException) { refused = true; }
                Need(refused && Text(Sub(H, "r.txt")) == "xxxx", "a replaced file that was not the inspected version must be put back");
                using (var ms2 = new MemoryStream(nb)) await ls.WriteResumable("r.txt", ms2, nb.Length, DateTime.UtcNow.Ticks, () => Task.FromResult<string?>(nbSha), ct, false, new FileSig(new FileInfo(Sub(H, "r.txt")).Length, new FileInfo(Sub(H, "r.txt")).LastWriteTimeUtc.Ticks), "20000102_000000", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("xxxx"))));
                Need(Text(Sub(H, "r.txt")) == "new!" && Text(Sub(H, ".moveit-sync-trash", "20000102_000000", "r.txt")) == "xxxx", "the verified swap must save the old version in the sync trash");
                Directory.CreateDirectory(Sub(H, "d.txt")); bool dirThrew = false;
                try { await ls.Stat("d.txt", ct); } catch (IOException) { dirThrew = true; }
                Need(dirThrew, "a folder with a file's name must not be read as a missing file");
                File.WriteAllText(Sub(root, "outside.txt"), "outside"); bool linkMade = false;
                try { File.CreateSymbolicLink(Sub(H, "lnk.txt"), Sub(root, "outside.txt")); linkMade = true; } catch { /* no permission to make links on this PC: this part is skipped */ }
                if (linkMade) { bool linkThrew = false; try { await ls.Hash("lnk.txt", ct); } catch (IOException) { linkThrew = true; } Need(linkThrew, "a file that is a link must not be read"); }
            }

            // ---- Phase 7.3: an existing archive is never overwritten; a link at the temporary name is never followed
            {
                var ls = new LocalSide(H);
                var cur = new FileInfo(Sub(H, "r.txt")); string curSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Sub(H, "r.txt"))));
                Directory.CreateDirectory(Sub(H, ".moveit-sync-trash", "20000103_000000")); File.WriteAllText(Sub(H, ".moveit-sync-trash", "20000103_000000", "r.txt"), "old archive");
                byte[] nb2 = System.Text.Encoding.UTF8.GetBytes("newer"); bool archRefused = false;
                try { using var ms = new MemoryStream(nb2); await ls.WriteResumable("r.txt", ms, nb2.Length, DateTime.UtcNow.Ticks, () => Task.FromResult<string?>(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(nb2))), ct, false, new FileSig(cur.Length, cur.LastWriteTimeUtc.Ticks), "20000103_000000", curSha); }
                catch (IOException) { archRefused = true; }
                Need(archRefused && Text(Sub(H, "r.txt")) == "new!" && Text(Sub(H, ".moveit-sync-trash", "20000103_000000", "r.txt")) == "old archive", "an existing archived version must never be overwritten");
                bool noRule = false;
                try { using var ms = new MemoryStream(nb2); await ls.WriteResumable("r.txt", ms, nb2.Length, DateTime.UtcNow.Ticks, () => Task.FromResult<string?>(null), ct); }
                catch (InvalidOperationException) { noRule = true; }
                Need(noRule && Text(Sub(H, "r.txt")) == "new!", "there must be no way to replace a file without the verified swap");
                bool tmpLink = false; try { File.CreateSymbolicLink(Sub(H, "q.txt.moveit-tmp"), Sub(root, "outside.txt")); tmpLink = true; } catch { }
                if (tmpLink)
                {
                    bool refusedTmp = false;
                    try { using var ms = new MemoryStream(nb2); await ls.WriteResumable("q.txt", ms, nb2.Length, DateTime.UtcNow.Ticks, () => Task.FromResult<string?>(null), ct, true); }
                    catch (IOException) { refusedTmp = true; }
                    Need(refusedTmp && Text(Sub(root, "outside.txt")) == "outside" && !File.Exists(Sub(H, "q.txt")), "a link at the temporary name must never be written through");
                }
            }

            // ---- Phase 7.4: the older two-folder route (and, through the same LocalSide code, the receiver for the other laptop) follows the same safe rules
            {
                string J = Sub(root, "J"), K = Sub(root, "K"); Directory.CreateDirectory(J); Directory.CreateDirectory(K);
                File.WriteAllText(Sub(J, "m.txt"), "v1"); File.Copy(Sub(J, "m.txt"), Sub(K, "m.txt")); File.SetLastWriteTimeUtc(Sub(K, "m.txt"), File.GetLastWriteTimeUtc(Sub(J, "m.txt")));
                var (s1, e1) = FolderSync.Apply(J, K, FolderSync.Plan(J, K, null, true), null, null, ct);
                Need(e1.Count == 0, "the first two-folder sync had errors: " + string.Join("; ", e1));
                File.WriteAllText(Sub(J, "m.txt"), "v2 is longer"); File.SetLastWriteTimeUtc(Sub(J, "m.txt"), DateTime.UtcNow.AddMinutes(1));
                File.WriteAllText(Sub(J, "o.txt"), "from J");
                var p2 = FolderSync.Plan(J, K, s1, true);
                Need(p2.Copies.Any(c => c.Kind == ChangeKind.Modified && c.Rel == "m.txt" && c.TargetSig != null), "the plan must remember what the replaced file looked like");
                File.WriteAllText(Sub(K, "o.txt"), "someone else");   // appears after the plan was made
                var (s2, e2) = FolderSync.Apply(J, K, p2, s1, null, ct);
                Need(Text(Sub(K, "o.txt")) == "someone else" && e2.Count >= 1, "a file that appeared after a two-folder plan was overwritten");
                Need(Text(Sub(K, "m.txt")) == "v2 is longer", "the modified file was not replaced in the two-folder route");
                var stamps = Directory.GetDirectories(Sub(K, ".moveit-sync-trash"));
                Need(stamps.Length == 1 && Path.GetFileName(stamps[0]).Length >= 48 && Text(Path.Combine(stamps[0], "m.txt")) == "v1", "the replaced version must be kept under a full-length unique archive name");
                Need(SyncGroupEngine.NewStamp() != SyncGroupEngine.NewStamp() && SyncGroupEngine.NewStamp().Length >= 48, "archive names must use the complete GUID");
                // a write without a way to prove what it replaces is refused (this is the same rule the receiver applies to an older sender)
                using var side = new LocalSide(K); bool noIntent = false;
                try { using var ms = new MemoryStream(new byte[] { 1 }); await side.Write("m.txt", ms, 1, DateTime.UtcNow.Ticks, () => Task.FromResult<string?>(null), null, new WriteIntent(false), ct); }
                catch (InvalidOperationException) { noIntent = true; }
                Need(noIntent && Text(Sub(K, "m.txt")) == "v2 is longer", "a plain overwrite must not exist on any route");
            }

            // ---- bad setups are refused
            Need(SyncGroupRules.Validate(new List<SyncGroupFolder> { new() { Path = A }, new() { Path = Sub(A, "x") } }, GroupMode.TwoWay) != null, "a folder inside another must be refused");
            Need(SyncGroupRules.Validate(new List<SyncGroupFolder> { new() { Path = A } }, GroupMode.TwoWay) != null, "one folder is not a group");
            Need(SyncGroupRules.Validate(new List<SyncGroupFolder> { new() { Path = A }, new() { Path = B } }, GroupMode.OneWay) != null, "one-way without a source must be refused");
            Need(new SyncFilter(true, null, new[] { "*.tmp", "node_modules", "docs/drafts" }).AllowsFile("a/b.txt") && !new SyncFilter(true, null, new[] { "*.tmp", "node_modules", "docs/drafts" }).AllowsFile("x/node_modules/y.js")
                && !new SyncFilter(true, null, new[] { "docs/drafts" }).AllowsFile("docs/drafts/z.txt") && !new SyncFilter(false, null, null).AllowsFile("sub/a.txt"), "pattern or subfolder filter is wrong");
        }
        finally
        {
            foreach (var id in made) { try { SyncGroupRunner.Remove(id); } catch { } }
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
