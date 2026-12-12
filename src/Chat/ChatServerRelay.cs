using System.Security.Cryptography;
using System.Text;

namespace MoveIt;

// Local Chat servers, GLOBAL transport, the small shared pieces (Phase 8D). Same text, same numbers and same test on Android (ChatServerRelay.kt).
//
// A global server is reached through a relay (tools/relay/moveit-relay.js, version with "multi" rooms). Nobody on the relay sees a code or a server name:
//   serverRoomKey  32 random bytes, a secret of the SERVER (not the join code), given to a member when it joins. A reset of the join code does not change it, so members stay in.
//   room           hex(SHA-256("moveit-server-room-v1\n" + base64url(serverRoomKey))): the meeting place on the relay. The relay only ever sees this hash.
//   host           keeps PoolSize waiting connections in the room, each with "multi": true. Every member that dials gets its own pipe; the host parks a new connection at once.
//   members        dial the room. On top of the pipe runs the same signed handshake and the same encrypted channel as everywhere else: the relay never has a key.
//
// Limits to say plainly: the relay must be reachable (a Global server is not reachable from outside while it is down; Local keeps working on the same network). The relay sees IP addresses, times
// and amounts of data. Through a relay a server may have up to MaxMembersThroughRelay members online at once; files go over a direct connection until the relay's limits are verified (8E).
//
// NOT here yet (8D, next step): the host's waiting connections and members' dialling in the engine, the server-room key being stored and handed to members, and a ready-made relay run by Move It.
public static class ChatServerRelay
{
    public const int PoolSize = 4, MaxMembersThroughRelay = 50;

    public static byte[] NewRoomKey() => RandomNumberGenerator.GetBytes(32);

    /// the room on the relay for a server: 64 lower-case hex characters
    public static string Room(byte[] roomKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("moveit-server-room-v1\n" + ChatId.B64(roomKey)))).ToLowerInvariant();

    /// the first line a device sends to the relay (without the line end). [multi] is only for the host's waiting connections ("listen").
    public static string Hello(string room, string role, bool multi)
    {
        if (room.Length != 64 || room.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f'))) throw new ArgumentException("The room is not valid.");
        if (role is not ("listen" or "dial")) throw new ArgumentException("The role is not valid.");
        if (multi && role != "listen") throw new ArgumentException("Only a listener can be multi.");
        return "{\"t\":\"relay\",\"v\":1,\"room\":\"" + room + "\",\"role\":\"" + role + "\"" + (multi ? ",\"multi\":true" : "") + "}";
    }

    /// a fixed test (the numbers were computed with another program), the same on Android. false = the global transport must stay switched off.
    public static bool SelfTest()
    {
        try
        {
            var key = new byte[32]; for (var i = 0; i < 32; i++) key[i] = (byte)i;
            var room = Room(key);
            if (room != "9e7dfff82adf87da4e44d9630491e404c5a724d919348e242621958b3c224448") return false;
            if (Hello(room, "listen", true) != "{\"t\":\"relay\",\"v\":1,\"room\":\"" + room + "\",\"role\":\"listen\",\"multi\":true}") return false;
            if (Hello(room, "dial", false) != "{\"t\":\"relay\",\"v\":1,\"room\":\"" + room + "\",\"role\":\"dial\"}") return false;
            try { Hello(room, "dial", true); return false; } catch (ArgumentException) { }
            try { Hello("ZZ", "dial", false); return false; } catch (ArgumentException) { }
            return true;
        }
        catch { return false; }
    }
}
