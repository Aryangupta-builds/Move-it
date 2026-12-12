using System.Globalization;
using System.Text;

namespace MoveIt;

// Local Chat, groups (Phase 2). The model and the permission rules. Pure code: no network, no storage, so Windows and Android can follow the same rules.
// The owner is the single writer of a group: it signs the full membership state (ECDSA, its device key) every time something changes.
// A device that receives a state later (next step) accepts it only if the owner's signature is valid, the version is newer and Validate() passes.
// "Epoch" is the key version. It goes up when a device is added or removed or the owner rotates the key. Every epoch has its own random group key
// (ChatGroupKeys.cs): the epoch is signed here, the key itself is never part of the group state.

public static class GroupRole { public const string Owner = "owner", Admin = "admin", Member = "member"; }

public static class GroupPerm
{
    public const int SendMessages = 1, SendFiles = 2, CreateInvites = 4, ApproveDevices = 8, RemoveMembers = 16;
    public const int All = 31;
    public const int MemberDefault = SendMessages | SendFiles;   // a new member can chat and share files, nothing else
}

public enum GroupAction { SendMessage, SendFile, CreateInvite, ApproveDevice, RemoveMember, ChangeRoles, ChangePermissions, Rename, RotateKey, ToggleAdmins, ChangeTimerPolicy, ChangeServer }

// Public information only. Name, platform and key of a member are display data; the signed part is the ID, role and permissions (see Canonical).
public sealed record GroupMember(string Id, string Name, string Platform, string PublicKey, string Role, int Perms, long AddedAt);
// TtlMask (Phase 8D): which disappearing-message timers this group allows, one bit per GroupTtl.Options entry. 0 = no restriction (the state is then signed exactly as before).
// Server (Phase 8B): null = an ordinary group (signed exactly as before). Otherwise this group is a Local Chat SERVER: Mode is "local" or "global", HostNo is the number of the host (it only goes up,
// 8C uses it for failover), Relay is where a global server is reached (empty for local; the relay itself comes in 8D) and CoAdmins is the ORDER in which co-admins take over hosting.
// The owner is the server's admin. A co-admin is a member with the role "admin"; the list and the roles must always agree (see GroupRules.Validate).
public sealed record ServerInfo(string Mode, long HostNo, string Relay, List<string> CoAdmins);
public sealed record ChatGroup(string Id, string Name, string OwnerId, long Version, int Epoch, bool AdminsEnabled, List<GroupMember> Members, List<string> Revoked, long CreatedAt, string Signature, int TtlMask = 0, ServerInfo? Server = null);

/// the timers of disappearing messages in a group, and the owner's policy (a bit mask over [Options]). Pure code, the same on Android.
public static class GroupTtl
{
    public static readonly long[] Options = { 0, 30, 60, 300, 3600, 86400, 604800 };   // seconds; 0 = never. Index = bit number
    public static readonly string[] Labels = { "Never", "30 seconds", "1 minute", "5 minutes", "1 hour", "24 hours", "7 days" };
    public const int AllBits = 127;

    public static bool Known(long ttl) => Array.IndexOf(Options, ttl) >= 0;

    public static bool Allowed(int mask, long ttl)
    {
        if (mask == 0) return Known(ttl);
        var i = Array.IndexOf(Options, ttl);
        return i >= 0 && (mask & (1 << i)) != 0;
    }

    /// the timer that really applies on a receiving device. Not allowed by the group's policy: the longest allowed timer that is not longer than the one asked for (never = the longest of all),
    /// or the shortest allowed one. A sender can therefore not keep a message longer than the group allows, whatever its own copy of the policy says.
    public static long Effective(int mask, long asked)
    {
        var ttl = asked <= 0 ? 300 : asked;   // group messages always disappear
        if (mask == 0) return Known(ttl) ? ttl : 300;
        if (Allowed(mask, ttl)) return ttl;
        var finite = Options.Where((o, i) => o > 0 && (mask & (1 << i)) != 0).ToList();
        if (finite.Count == 0) return 300;
        var le = finite.Where(o => o <= ttl).ToList();
        return le.Count > 0 ? le.Max() : finite.Min();
    }
}

public static class GroupRules
{
    public const int MaxMembers = 50, MaxRevoked = 200, MaxCoAdmins = 3, MaxRelayLength = 200;
    public const string ModeLocal = "local", ModeGlobal = "global";

    public static GroupMember? Find(ChatGroup g, string id) => g.Members.FirstOrDefault(m => m.Id == id);

    /// may [actor] do [action] in this group? [target] is the device an action is about (remove, role, permissions).
    public static bool Can(ChatGroup g, string actor, GroupAction action, string? target = null)
    {
        var me = Find(g, actor);
        if (me == null || g.Revoked.Contains(actor)) return false;
        var t = target == null ? null : Find(g, target);

        if (me.Role == GroupRole.Owner && g.OwnerId == actor)
        {
            // the owner can do everything, except remove itself (it deletes the group instead) or change its own role / permissions
            if (action is GroupAction.RemoveMember or GroupAction.ChangeRoles or GroupAction.ChangePermissions)
                return t != null && t.Id != g.OwnerId;
            return true;
        }

        // everybody else is limited by the owner's switches. Roles, permissions, name, key and the admin switch are never theirs.
        return action switch
        {
            GroupAction.SendMessage => (me.Perms & GroupPerm.SendMessages) != 0,
            GroupAction.SendFile => (me.Perms & GroupPerm.SendFiles) != 0,
            GroupAction.CreateInvite => (me.Perms & GroupPerm.CreateInvites) != 0,
            GroupAction.ApproveDevice => (me.Perms & GroupPerm.ApproveDevices) != 0,
            // only plain members can be removed this way: an administrator or the owner can never be removed by somebody who is not the owner
            GroupAction.RemoveMember => (me.Perms & GroupPerm.RemoveMembers) != 0 && t != null && t.Role == GroupRole.Member && t.Id != actor,
            _ => false   // the timer policy is the owner's alone
        };
    }

    public static string CleanName(string? s)
    {
        var t = ChatPairing.Clean(s ?? "");
        if (t.Length > 0 && char.IsHighSurrogate(t[^1])) t = t[..^1].TrimEnd();   // never cut an emoji in half
        return t;
    }

    /// null when the group is well formed; otherwise a short reason. Run on every group that is loaded or received.
    public static string? Validate(ChatGroup g)
    {
        if (string.IsNullOrEmpty(g.Id) || g.Id.Length > 64) return "The group ID is not valid.";
        if (g.Name.Length == 0 || g.Name != CleanName(g.Name)) return "The group name is not valid.";
        if (g.Version < 1 || g.Epoch < 1) return "The group version is not valid.";
        if (g.Members.Count == 0 || g.Members.Count > MaxMembers) return "The group has a wrong number of devices.";
        if (g.Revoked.Count > MaxRevoked) return "The group has too many removed devices.";
        if (g.TtlMask < 0 || g.TtlMask > GroupTtl.AllBits) return "The timer policy is not valid.";
        if (g.Server != null)
        {
            var s = g.Server;
            if (s.Mode is not (ModeLocal or ModeGlobal)) return "The server mode is not valid.";
            if (s.HostNo < 1) return "The server host number is not valid.";
            if (s.Relay == null || s.Relay.Length > MaxRelayLength || s.Relay.Any(c => char.IsControl(c) || c is '|' or ',')) return "The server relay is not valid.";
            if (s.Mode == ModeLocal && s.Relay.Length > 0) return "A local server has no relay.";
            if (s.CoAdmins == null || s.CoAdmins.Count > MaxCoAdmins || s.CoAdmins.Distinct().Count() != s.CoAdmins.Count) return "The co-admin list is not valid.";
            if (!g.AdminsEnabled) return "A server needs co-admins switched on.";
            // the co-admin list and the members with the role "admin" are the same devices
            var admins = g.Members.Where(m => m.Role == GroupRole.Admin).Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!admins.SequenceEqual(s.CoAdmins.OrderBy(x => x, StringComparer.Ordinal))) return "The co-admin list does not match the members.";
        }
        var seen = new HashSet<string>();
        int owners = 0;
        foreach (var m in g.Members)
        {
            if (!seen.Add(m.Id)) return "A device is listed twice.";
            if (m.Perms < 0 || (m.Perms & ~GroupPerm.All) != 0) return "A permission value is not valid.";
            if (m.Platform is not ("android" or "windows")) return "A device has an unknown platform.";
            try { if (ChatId.IdOf(ChatId.Unb64(m.PublicKey)) != m.Id) return "A device ID does not match its key."; }
            catch { return "A device key is not valid."; }
            if (g.Revoked.Contains(m.Id)) return "A removed device is still listed.";
            switch (m.Role)
            {
                case GroupRole.Owner: owners++; if (m.Id != g.OwnerId || m.Perms != GroupPerm.All) return "The owner entry is not valid."; break;
                case GroupRole.Admin: if (!g.AdminsEnabled) return "Administrators are switched off."; break;
                case GroupRole.Member: break;
                default: return "A device has an unknown role.";
            }
        }
        return owners == 1 ? null : "A group needs exactly one owner.";
    }

    static string N(long v) => v.ToString(CultureInfo.InvariantCulture);

    /// the exact bytes the owner signs. Same text on Android. Members and removed devices are sorted by ID (ordinal), so the order of the lists never matters.
    public static byte[] Canonical(ChatGroup g)
    {
        var sb = new StringBuilder();
        sb.Append("moveit-group-v1\n").Append(g.Id).Append('\n').Append(g.Name).Append('\n').Append(g.OwnerId).Append('\n')
          .Append(N(g.Version)).Append('\n').Append(N(g.Epoch)).Append('\n').Append(g.AdminsEnabled ? '1' : '0').Append('\n').Append(N(g.Members.Count)).Append('\n');
        foreach (var m in g.Members.OrderBy(x => x.Id, StringComparer.Ordinal)) sb.Append(m.Id).Append('|').Append(m.Role).Append('|').Append(N(m.Perms)).Append('\n');
        sb.Append(N(g.Revoked.Count)).Append('\n');
        foreach (var r in g.Revoked.OrderBy(x => x, StringComparer.Ordinal)) sb.Append(r).Append('\n');
        if (g.TtlMask != 0) sb.Append("ttl|").Append(N(g.TtlMask)).Append('\n');   // only when a policy is set: a group without one is signed exactly as before
        if (g.Server != null) sb.Append("server|").Append(g.Server.Mode).Append('|').Append(N(g.Server.HostNo)).Append('|').Append(g.Server.Relay).Append('|').Append(string.Join(",", g.Server.CoAdmins)).Append('\n');   // only for a server; the co-admin ORDER is part of what is signed
        return Encoding.UTF8.GetBytes(sb.ToString());
    }
}
