using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoveIt;

// Local Chat, groups (Phase 2). The groups kept on this laptop: %LocalAppData%\MoveIt\chat\groups.json. Public information only (no private key, no secret).
// Phase 10A+: the file is sealed by ChatVault (AES-256-GCM, key wrapped by DPAPI), so another Windows user, a copied file or a casual edit cannot read or change it. The owner's signatures inside it stay as they were.
// Only the OWNER of a group changes it, and every change is signed by the owner's device key. On load a group whose signature or structure is wrong is
// reported as not intact: it is kept for inspection (never deleted, never trusted) and the owner can delete it. Windows can protect the key from being read,
// but not from being used by another program of the same Windows user, so this check shows accidental or casual changes, not a determined local attacker.
public enum GroupUpdate { Updated, AlreadyCurrent, Removed }

public static class ChatGroups
{
    public const int MaxGroups = 20;
    static readonly object gate = new();
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat");
    static string FilePath => Path.Combine(Dir, "groups.json");
    static string SeenPath => Path.Combine(Dir, "groups.seen");
    static long Ms() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static List<ChatGroup> Load()
    {
        try
        {
            var json = ChatVault.ReadText(FilePath, "groups", "list", out var legacy);
            if (json == null) return new();
            var list = JsonSerializer.Deserialize<List<ChatGroup>>(json, J) ?? new();
            if (legacy) { try { ChatVault.WriteText(FilePath, "groups", "list", JsonSerializer.Serialize(list, J)); } catch { } }   // plain text from an earlier version: saved again, sealed
            return list;
        }
        catch (ChatVaultLockedException) { return new(); }   // locked: no group is shown or changed, the file stays as it is
        catch
        {
            try { File.Move(FilePath, FilePath + ".bad", true); } catch { }   // keep the unreadable file, never delete it
            return new();
        }
    }

    static void Store(List<ChatGroup> list)
    {
        ChatVault.WriteText(FilePath, "groups", "list", JsonSerializer.Serialize(list, J));   // sealed, through a temporary file: a crash cannot leave half a file
        Remember(list);                   // AFTER the groups: a crash in between only makes the rollback check weaker, never wrongly locks a group
        _ = Task.Run(ChatEngine.ServerLinksChanged);   // on another thread: the relay code reads the groups again
    }

    // ---- rollback check. This laptop remembers the highest version it ever stored for every group (groups.seen, signed with the device key).
    // A groups.json that is put back from an older copy then shows a group with a LOWER version than remembered: it is treated as not intact (locked).
    // Limit: it does not help when a whole old profile (both files) is restored together, and a program running as the same Windows user can still use the key.
    static byte[] SeenBytes(List<string> lines) => Encoding.UTF8.GetBytes("moveit-group-seen-v1\n" + string.Join("\n", lines));

    static Dictionary<string, long> LoadSeen()
    {
        var d = new Dictionary<string, long>();
        try
        {
            if (!File.Exists(SeenPath)) return d;
            var lines = File.ReadAllLines(SeenPath).ToList();
            if (lines.Count == 0 || !lines[^1].StartsWith("sig ")) return new();
            var sig = lines[^1][4..];
            lines.RemoveAt(lines.Count - 1);
            if (!ChatId.Verify(ChatId.PublicKey(), SeenBytes(lines), ChatId.Unb64(sig))) return new();   // edited by hand: not trusted, starts again
            foreach (var l in lines)
            {
                var p = l.Split(' ');
                if (p.Length == 2 && long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var v)) d[p[0]] = v;
            }
        }
        catch { return new(); }
        return d;
    }

    static void Remember(List<ChatGroup> list)
    {
        try
        {
            var old = LoadSeen();
            var lines = list.OrderBy(g => g.Id, StringComparer.Ordinal)
                .Select(g => g.Id + " " + Math.Max(g.Version, old.TryGetValue(g.Id, out var v) ? v : 0).ToString(CultureInfo.InvariantCulture)).ToList();
            var tmp = SeenPath + ".tmp";
            File.WriteAllLines(tmp, lines.Append("sig " + ChatId.B64(ChatId.Sign(SeenBytes(lines)))));
            File.Move(tmp, SeenPath, true);
        }
        catch { }   // the check is a help: a failure here must never stop a real change
    }

    static bool RolledBack(ChatGroup g) => LoadSeen().TryGetValue(g.Id, out var v) && g.Version < v;

    public static List<ChatGroup> All()
    {
        lock (gate)
        {
            var list = Load();
            if (list.Count > 0 && !File.Exists(SeenPath)) Remember(list);   // groups made before the check existed
            return list.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public static ChatGroup? Get(string id) { lock (gate) return Load().FirstOrDefault(g => g.Id == id); }

    /// structure is valid, the owner's signature is valid, and it is not OLDER than a version this laptop stored before (rollback)
    public static bool Intact(ChatGroup g) => IntactCore(g) && !RolledBack(g);

    /// the group made sense on its own: valid structure and the owner's signature
    static bool IntactCore(ChatGroup g)
    {
        try
        {
            if (GroupRules.Validate(g) != null) return false;
            var owner = GroupRules.Find(g, g.OwnerId);
            return owner != null && ChatId.Verify(ChatId.Unb64(owner.PublicKey), GroupRules.Canonical(g), ChatId.Unb64(g.Signature));
        }
        catch { return false; }
    }

    // ---- sharing a group with a device that joins it (the same JSON on Android)

    public static string ToJson(ChatGroup g) => JsonSerializer.Serialize(g, J);

    public static ChatGroup? FromJson(string text)
    {
        try
        {
            var g = JsonSerializer.Deserialize<ChatGroup>(text, J);
            return g != null && g.Id != null && g.Name != null && g.OwnerId != null && g.Members != null && g.Revoked != null && g.Signature != null ? g : null;
        }
        catch { return null; }
    }

    /// this laptop owns the group, it is intact, and the rules let the owner invite one more device
    public static bool CanInviteTo(string groupId)
    {
        var g = Get(groupId); var me = ChatId.DeviceId();
        return g != null && g.OwnerId == me && Intact(g) && GroupRules.Can(g, me, GroupAction.CreateInvite) && g.Members.Count < GroupRules.MaxMembers;
    }

    /// this laptop owns the group and it is intact: it may hand out the group state (group update)
    public static bool OwnsIntact(string groupId)
    {
        var g = Get(groupId);
        return g != null && g.OwnerId == ChatId.DeviceId() && Intact(g);
    }

    /// a group state from its owner (received after joining, or by a group update). Kept only if: the owner is a device paired with this laptop and the key
    /// in the state is the key it was paired with, the owner's signature and the whole structure are valid, this laptop is a member, and it is NEWER than what
    /// is stored (an old or the same state changes nothing). A NEWER state that lists this laptop as removed deletes the local copy (Removed).
    /// [stored] is the group now kept (null after Removed).
    public static GroupUpdate Apply(ChatGroup g, out ChatGroup? stored)
    {
        lock (gate)
        {
            stored = null;
            var me = ChatId.DeviceId();
            if (g.OwnerId == me) throw new InvalidOperationException("This laptop owns that group already.");
            var owner = ChatDevices.Get(g.OwnerId);
            var entry = GroupRules.Find(g, g.OwnerId);
            if (owner == null || !owner.Approved || entry == null || entry.PublicKey != owner.PublicKey) throw new InvalidOperationException("The group did not come from a paired device.");
            if (!IntactCore(g)) throw new InvalidOperationException("The group could not be verified.");
            var list = Load();
            var i = list.FindIndex(x => x.Id == g.Id);
            if (i >= 0 && list[i].OwnerId != g.OwnerId) throw new InvalidOperationException("A group with that ID already exists.");
            if (!g.Members.Any(m => m.Id == me))
            {
                if (i >= 0 && g.Revoked.Contains(me) && g.Version > list[i].Version) { list.RemoveAt(i); Store(list); ChatGroupKeys.Delete(g.Id); return GroupUpdate.Removed; }
                if (i >= 0 && g.Version <= list[i].Version) { stored = list[i]; return GroupUpdate.AlreadyCurrent; }
                throw new InvalidOperationException("This laptop is not a member of that group.");
            }
            if (i >= 0)
            {
                if (list[i].Version >= g.Version) { stored = list[i]; return GroupUpdate.AlreadyCurrent; }   // old or the same: ignored (no rollback)
                list[i] = g;
            }
            else
            {
                if (list.Count >= MaxGroups) throw new InvalidOperationException("There are already " + MaxGroups + " groups on this laptop.");
                list.Add(g);
            }
            Store(list);
            stored = g;
            return GroupUpdate.Updated;
        }
    }

    /// the state that came with a new pairing: same checks as Apply; being removed counts as an error here
    public static ChatGroup Accept(ChatGroup g)
    {
        if (Apply(g, out var stored) == GroupUpdate.Removed) throw new InvalidOperationException("This laptop is not a member of that group.");
        return stored!;
    }

    static ChatGroup Seal(ChatGroup g) => g with { Signature = ChatId.B64(ChatId.Sign(GroupRules.Canonical(g))) };

    static void Need(ChatGroup g, string me, GroupAction a, string? target = null)
    {
        if (!GroupRules.Can(g, me, a, target)) throw new InvalidOperationException("This device is not allowed to do that in this group.");
    }

    /// [server] null = an ordinary group; otherwise the group is made as a Local Chat server (Phase 8B) with this device as its admin
    public static ChatGroup Create(string name, string myName, ServerInfo? server = null)
    {
        var n = GroupRules.CleanName(name);
        if (n.Length == 0) throw new InvalidOperationException("Give the group a name.");
        var me = ChatId.DeviceId();
        var now = Ms();
        lock (gate)
        {
            var list = Load();
            if (list.Count >= MaxGroups) throw new InvalidOperationException("There are already " + MaxGroups + " groups on this laptop. Delete one first.");
            var owner = new GroupMember(me, ChatPairing.Clean(myName), "windows", ChatId.B64(ChatId.PublicKey()), GroupRole.Owner, GroupPerm.All, now);
            var g = Seal(new ChatGroup(ChatId.B64(RandomNumberGenerator.GetBytes(16)), n, me, 1, 1, server != null, new() { owner }, new(), now, "", 0, server));
            var err = GroupRules.Validate(g);
            if (err != null) throw new InvalidOperationException(err);
            if (!ChatGroupKeys.OwnerSync(g, null)) throw new InvalidOperationException("The key store of this Windows account is locked, so the group key cannot be made. Nothing was created.");
            list.Add(g); Store(list);
            return g;
        }
    }

    static bool KeysMatter(ChatGroup a, ChatGroup b) => a.Epoch != b.Epoch || !a.Members.Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(b.Members.Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal));

    // every change: the group must be intact, this device must be the owner, the rule must allow it, the version goes up, the owner signs, the result must validate
    static ChatGroup Mutate(string id, Func<ChatGroup, string, ChatGroup> change)
    {
        lock (gate)
        {
            var list = Load();
            var i = list.FindIndex(x => x.Id == id);
            if (i < 0) throw new InvalidOperationException("This group no longer exists.");
            var g = list[i]; var me = ChatId.DeviceId();
            if (!Intact(g)) throw new InvalidOperationException("This group was changed outside Move It, so it is locked. You can delete it.");
            if (g.OwnerId != me) throw new InvalidOperationException("Only the owner of the group can change it.");
            var n = Seal(change(g, me) with { Version = g.Version + 1 });
            var err = GroupRules.Validate(n);
            if (err != null) throw new InvalidOperationException(err);
            // a new key version, or a device that joined or left: the group key is made / the member list of the keys is updated BEFORE the change is saved. If that is not possible
            // (key store locked) nothing changes: a removal that leaves the old key in use would not protect anything.
            if (KeysMatter(g, n) && !ChatGroupKeys.OwnerSync(n, g)) throw new InvalidOperationException("The key store of this Windows account is locked, so the group key cannot be changed. Nothing was changed.");
            list[i] = n; Store(list);
            return n;
        }
    }

    public static ChatGroup Rename(string id, string name) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.Rename);
        var n = GroupRules.CleanName(name);
        if (n.Length == 0) throw new InvalidOperationException("Give the group a name.");
        return g with { Name = n };
    });

    /// the owner adds a device that is already paired with this laptop. A device that was removed before is only added again by this explicit action.
    public static ChatGroup AddMember(string id, ChatDevice d) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.ApproveDevice);
        if (!d.Approved) throw new InvalidOperationException("Pair this device first.");
        if (g.Members.Any(m => m.Id == d.Id)) throw new InvalidOperationException("This device is already in the group.");
        if (g.Members.Count >= GroupRules.MaxMembers) throw new InvalidOperationException("A group can have at most " + GroupRules.MaxMembers + " devices.");
        if (ChatId.IdOf(ChatId.Unb64(d.PublicKey)) != d.Id) throw new InvalidOperationException("Device ID does not match its key.");
        var mem = new GroupMember(d.Id, ChatPairing.Clean(d.Name), d.Platform, d.PublicKey, GroupRole.Member, GroupPerm.MemberDefault, Ms());
        // the key version goes up too: the new device gets only the keys from this version on, so it cannot read what was written before it joined
        return g with { Members = g.Members.Append(mem).ToList(), Revoked = g.Revoked.Where(r => r != d.Id).ToList(), Epoch = g.Epoch + 1 };
    });

    /// removes the device, writes it to the removed list (a stale copy of the group cannot bring it back) and raises the key version: a NEW group key is made and the removed device never gets it
    public static ChatGroup RemoveMember(string id, string deviceId) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.RemoveMember, deviceId);
        var rev = g.Revoked.Where(r => r != deviceId).Append(deviceId).TakeLast(GroupRules.MaxRevoked).ToList();
        return g with { Members = g.Members.Where(m => m.Id != deviceId).ToList(), Revoked = rev, Epoch = g.Epoch + 1, Server = g.Server == null ? null : g.Server with { CoAdmins = g.Server.CoAdmins.Where(x => x != deviceId).ToList() } };
    });

    public static ChatGroup SetRole(string id, string deviceId, string role) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.ChangeRoles, deviceId);
        if (role is not (GroupRole.Admin or GroupRole.Member)) throw new InvalidOperationException("Unknown role.");
        if (role == GroupRole.Admin && !g.AdminsEnabled) throw new InvalidOperationException("Turn on administrators first.");
        // an administrator starts with every permission, a member goes back to the plain default; the owner can adjust it afterwards
        var members = g.Members.Select(m => m.Id == deviceId ? m with { Role = role, Perms = role == GroupRole.Admin ? GroupPerm.All : GroupPerm.MemberDefault } : m).ToList();
        // in a server the co-admin list (the order of takeover) follows the roles: a new co-admin goes to the end of the list
        var server = g.Server == null ? null : g.Server with { CoAdmins = g.Server.CoAdmins.Where(x => x != deviceId).Concat(role == GroupRole.Admin ? new[] { deviceId } : Array.Empty<string>()).ToList() };
        return g with { Members = members, Server = server };
    });

    public static ChatGroup SetPerms(string id, string deviceId, int perms) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.ChangePermissions, deviceId);
        if (perms < 0 || (perms & ~GroupPerm.All) != 0) throw new InvalidOperationException("Unknown permission.");
        return g with { Members = g.Members.Select(m => m.Id == deviceId ? m with { Perms = perms } : m).ToList() };
    });

    /// switching administrators off turns every administrator back into a member
    public static ChatGroup SetAdminsEnabled(string id, bool on) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.ToggleAdmins);
        if (g.Server != null && !on) throw new InvalidOperationException("A server always has co-admins switched on.");
        if (on) return g with { AdminsEnabled = true };
        return g with { AdminsEnabled = false, Members = g.Members.Select(m => m.Role == GroupRole.Admin ? m with { Role = GroupRole.Member, Perms = GroupPerm.MemberDefault } : m).ToList() };
    });

    /// which disappearing-message timers the group allows (owner only). Every bit set (or none) = no restriction. Signed with the rest of the group state.
    public static ChatGroup SetTimerPolicy(string id, int mask) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.ChangeTimerPolicy);
        if (mask < 0 || mask > GroupTtl.AllBits) throw new InvalidOperationException("Unknown timer.");
        return g with { TtlMask = mask == GroupTtl.AllBits ? 0 : mask };
    });

    /// the owner (the server's admin) changes how the server is reached. Local to Global keeps the join code; only the way to the host changes. The relay itself comes in Phase 8D.
    public static ChatGroup SetServerMode(string id, string mode, string relay) => Mutate(id, (g, me) =>
    {
        Need(g, me, GroupAction.ChangeServer);
        if (g.Server == null) throw new InvalidOperationException("This group is not a server.");
        if (mode is not (GroupRules.ModeLocal or GroupRules.ModeGlobal)) throw new InvalidOperationException("Unknown server mode.");
        return g with { Server = g.Server with { Mode = mode, Relay = mode == GroupRules.ModeLocal ? "" : (relay ?? "").Trim() } };
    });

    public static ChatGroup RotateKey(string id) => Mutate(id, (g, me) => { Need(g, me, GroupAction.RotateKey); return g with { Epoch = g.Epoch + 1 }; });

    /// removes this laptop's copy of the group (works for a locked group too). It never touches other devices.
    public static void Delete(string id) { lock (gate) { var list = Load(); if (list.RemoveAll(x => x.Id == id) > 0) Store(list); } ChatGroupKeys.Delete(id); try { ServerCodes.Remove(id); } catch { } }

    /// groups owned by this laptop that contain [deviceId]
    public static List<ChatGroup> OwnedWith(string deviceId)
    {
        var me = ChatId.DeviceId();
        return All().Where(g => g.OwnerId == me && g.Members.Any(m => m.Id == deviceId)).ToList();
    }

    /// an unpaired device must also lose its place in every group this laptop owns. Returns how many groups were changed.
    public static int RevokeEverywhere(string deviceId)
    {
        int n = 0;
        foreach (var g in OwnedWith(deviceId))
            try { RemoveMember(g.Id, deviceId); n++; } catch { }
        return n;
    }
}
