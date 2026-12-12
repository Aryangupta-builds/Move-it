package com.moveit.companion

import java.security.MessageDigest
import java.security.SecureRandom

/*
 * Local Chat servers, GLOBAL transport, the small shared pieces (Phase 8D). Same text, same numbers and same test as the Windows app (ChatServerRelay.cs). Read the comment there.
 * room = hex(SHA-256("moveit-server-room-v1\n" + base64url(serverRoomKey))). The host keeps POOL_SIZE waiting connections in the room, each with "multi": true; members dial the room.
 * NOT here yet (8D, next step): the host's waiting connections and members' dialling in the engine, the server-room key being stored and handed to members.
 */
object ChatServerRelay {
    const val POOL_SIZE = 4
    const val MAX_MEMBERS_THROUGH_RELAY = 50

    fun newRoomKey(): ByteArray = ByteArray(32).also { SecureRandom().nextBytes(it) }

    /** the room on the relay for a server: 64 lower-case hex characters */
    fun room(roomKey: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(("moveit-server-room-v1\n" + ChatIdentity.b64(roomKey)).toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it.toInt() and 0xff) }

    /** the first line a device sends to the relay (without the line end). [multi] is only for the host's waiting connections ("listen"). */
    fun hello(room: String, role: String, multi: Boolean): String {
        require(room.length == 64 && room.all { it in '0'..'9' || it in 'a'..'f' }) { "The room is not valid." }
        require(role == "listen" || role == "dial") { "The role is not valid." }
        require(!multi || role == "listen") { "Only a listener can be multi." }
        return "{\"t\":\"relay\",\"v\":1,\"room\":\"" + room + "\",\"role\":\"" + role + "\"" + (if (multi) ",\"multi\":true" else "") + "}"
    }

    /** a fixed test (the numbers were computed with another program), the same as on Windows. false = the global transport must stay switched off. */
    fun selfTest(): Boolean = try {
        val key = ByteArray(32) { it.toByte() }
        val room = room(key)
        room == "9e7dfff82adf87da4e44d9630491e404c5a724d919348e242621958b3c224448" &&
            hello(room, "listen", true) == "{\"t\":\"relay\",\"v\":1,\"room\":\"$room\",\"role\":\"listen\",\"multi\":true}" &&
            hello(room, "dial", false) == "{\"t\":\"relay\",\"v\":1,\"room\":\"$room\",\"role\":\"dial\"}" &&
            runCatching { hello(room, "dial", true) }.isFailure &&
            runCatching { hello("ZZ", "dial", false) }.isFailure
    } catch (e: Exception) { false }
}
