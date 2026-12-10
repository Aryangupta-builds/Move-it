using System.Text.Json;

namespace MoveIt;

// Local Chat, devices the user has approved. Public information only (no private key, no secret). Stored in %LocalAppData%\MoveIt\chat\devices.json.
// Phase 10A+: the file is SEALED (ChatVault: AES-256-GCM, key wrapped by DPAPI, the file name context is authenticated). A hand-edited, copied-in or damaged file fails the check and is kept as
// devices.json.bad, so the list is empty (nobody is trusted) instead of silently accepting an added device. A file of an earlier version is plain text until it is read once, then it is saved sealed.
// Limit: a program running as the SAME Windows user can still ask DPAPI for the key, so this stops other users, copied files and casual edits, not a determined local attacker.
public sealed record ChatDevice(string Id, string Name, string Type, string Platform, string PublicKey, bool Approved, long LastSeen, string Nickname = "");

public static class ChatDevices
{
    static readonly object gate = new();
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoveIt", "chat");
    static string FilePath => Path.Combine(Dir, "devices.json");

    static List<ChatDevice> Load()
    {
        try
        {
            var json = ChatVault.ReadText(FilePath, "devices", "list", out var legacy);
            if (json == null) return new();
            var list = JsonSerializer.Deserialize<List<ChatDevice>>(json) ?? new();
            if (legacy) { try { Store(list); } catch { } }   // plain text from an earlier version: saved again, sealed
            return list;
        }
        catch (ChatVaultLockedException) { return new(); }   // locked: nobody is trusted, nothing is written, the file stays as it is
        catch
        {
            // unreadable file: keep it for inspection and start with an empty list, never crash and never delete it
            try { File.Move(FilePath, FilePath + ".bad", true); } catch { }
            return new();
        }
    }

    static void Store(List<ChatDevice> list)
    {
        ChatVault.WriteText(FilePath, "devices", "list", JsonSerializer.Serialize(list));   // sealed, through a temporary file: a crash cannot leave half a file
    }

    public static List<ChatDevice> All() { lock (gate) return Load(); }
    public static ChatDevice? Get(string id) { lock (gate) return Load().FirstOrDefault(d => d.Id == id); }

    public static void Save(ChatDevice d)
    {
        // the ID must really be the hash of the public key, so a stored entry cannot claim somebody else's ID
        if (ChatId.IdOf(ChatId.Unb64(d.PublicKey)) != d.Id) throw new InvalidOperationException("Device ID does not match its key.");
        lock (gate)
        {
            var list = Load();
            list.RemoveAll(x => x.Id == d.Id);
            list.Add(d);
            Store(list);
        }
    }

    public static void Remove(string id) { lock (gate) { var list = Load(); if (list.RemoveAll(x => x.Id == id) > 0) Store(list); } }
}
