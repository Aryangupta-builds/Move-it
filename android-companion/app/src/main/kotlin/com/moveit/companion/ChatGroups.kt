package com.moveit.companion

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.security.SecureRandom

/*
 * Local Chat, groups (Phase 2). Same model, same rules and same signed bytes as the Windows app (ChatGroupRules.cs / ChatGroups.cs).
 * The owner is the single writer of a group: it signs the full membership state with its device key every time something changes.
 * "epoch" is the key version: it goes up when a device is removed or the owner rotates the key. The real group keys are attached to it in the
 * encryption step; until then it is only a counter and nothing here is encryption.
 */

object GroupRole { const val OWNER = "owner"; const val ADMIN = "admin"; const val MEMBER = "member" }

object GroupPerm {
    const val SEND_MESSAGES = 1; const val SEND_FILES = 2; const val CREATE_INVITES = 4; const val APPROVE_DEVICES = 8; const val REMOVE_MEMBERS = 16
    const val ALL = 31
    const val MEMBER_DEFAULT = SEND_MESSAGES or SEND_FILES   // a new member can chat and share files, nothing else
}

enum class GroupUpdate { UPDATED, CURRENT, REMOVED }

enum class GroupAction { SEND_MESSAGE, SEND_FILE, CREATE_INVITE, APPROVE_DEVICE, REMOVE_MEMBER, CHANGE_ROLES, CHANGE_PERMISSIONS, RENAME, ROTATE_KEY, TOGGLE_ADMINS, CHANGE_TIMER_POLICY, CHANGE_SERVER }

/** public information only. name, platform and key are display data; the signed part is the ID, role and permissions (see canonical) */
data class GroupMember(val id: String, val name: String, val platform: String, val publicKey: String, val role: String, val perms: Int, val addedAt: Long)

/** Server (Phase 8B), same as ServerInfo in ChatGroupRules.cs. null = an ordinary group. mode is "local" or "global"; coAdmins is the ORDER in which co-admins take over hosting (used from 8C). */
data class ServerInfo(val mode: String, val hostNo: Long, val relay: String, val coAdmins: List<String>)

data class ChatGroup(
    val id: String, val name: String, val ownerId: String, val version: Long, val epoch: Int, val adminsEnabled: Boolean,
    val members: List<GroupMember>, val revoked: List<String>, val createdAt: Long, val signature: String,
    val ttlMask: Int = 0,   // Phase 8D: which disappearing-message timers the group allows, one bit per GroupTtl.OPTIONS entry. 0 = no restriction (signed exactly as before)
    val server: ServerInfo? = null
)

/** the timers of disappearing messages in a group, and the owner's policy (a bit mask over [OPTIONS]). Same as GroupTtl in ChatGroupRules.cs. */
object GroupTtl {
    val OPTIONS = longArrayOf(0, 30, 60, 300, 3600, 86400, 604800)   // seconds; 0 = never. Index = bit number
    val LABELS = arrayOf("Never", "30 seconds", "1 minute", "5 minutes", "1 hour", "24 hours", "7 days")
    const val ALL_BITS = 127

    fun known(ttl: Long) = OPTIONS.contains(ttl)

    fun allowed(mask: Int, ttl: Long): Boolean {
        if (mask == 0) return known(ttl)
        val i = OPTIONS.indexOf(ttl)
        return i >= 0 && (mask and (1 shl i)) != 0
    }

    /** the timer that really applies on a receiving device. Not allowed by the policy: the longest allowed timer that is not longer than the one asked for (never = the longest of all), or the shortest allowed one. */
    fun effective(mask: Int, asked: Long): Long {
        val ttl = if (asked <= 0) 300L else asked   // group messages always disappear
        if (mask == 0) return if (known(ttl)) ttl else 300
        if (allowed(mask, ttl)) return ttl
        val finite = OPTIONS.filterIndexed { i, o -> o > 0 && (mask and (1 shl i)) != 0 }
        if (finite.isEmpty()) return 300
        val le = finite.filter { it <= ttl }
        return if (le.isNotEmpty()) le.maxOrNull()!! else finite.minOrNull()!!
    }
}

object GroupRules {
    const val MAX_MEMBERS = 50
    const val MAX_REVOKED = 200
    const val MAX_CO_ADMINS = 3
    const val MAX_RELAY_LENGTH = 200
    const val MODE_LOCAL = "local"
    const val MODE_GLOBAL = "global"

    fun find(g: ChatGroup, id: String): GroupMember? = g.members.firstOrNull { it.id == id }

    /** may [actor] do [action] in this group? [target] is the device an action is about (remove, role, permissions). */
    fun can(g: ChatGroup, actor: String, action: GroupAction, target: String? = null): Boolean {
        val me = find(g, actor)
        if (me == null || g.revoked.contains(actor)) return false
        val t = if (target == null) null else find(g, target)

        if (me.role == GroupRole.OWNER && g.ownerId == actor) {
            // the owner can do everything, except remove itself (it deletes the group instead) or change its own role / permissions
            if (action == GroupAction.REMOVE_MEMBER || action == GroupAction.CHANGE_ROLES || action == GroupAction.CHANGE_PERMISSIONS) return t != null && t.id != g.ownerId
            return true
        }

        // everybody else is limited by the owner's switches. Roles, permissions, name, key and the admin switch are never theirs.
        return when (action) {
            GroupAction.SEND_MESSAGE -> (me.perms and GroupPerm.SEND_MESSAGES) != 0
            GroupAction.SEND_FILE -> (me.perms and GroupPerm.SEND_FILES) != 0
            GroupAction.CREATE_INVITE -> (me.perms and GroupPerm.CREATE_INVITES) != 0
            GroupAction.APPROVE_DEVICE -> (me.perms and GroupPerm.APPROVE_DEVICES) != 0
            // only plain members can be removed this way: an administrator or the owner can never be removed by somebody who is not the owner
            GroupAction.REMOVE_MEMBER -> (me.perms and GroupPerm.REMOVE_MEMBERS) != 0 && t != null && t.role == GroupRole.MEMBER && t.id != actor
            else -> false
        }
    }

    fun cleanName(s: String?): String {
        var t = ChatPairing.clean(s ?: "")
        if (t.isNotEmpty() && Character.isHighSurrogate(t.last())) t = t.dropLast(1).trimEnd()   // never cut an emoji in half
        return t
    }

    /** null when the group is well formed; otherwise a short reason. Run on every group that is loaded or received. */
    fun validate(g: ChatGroup): String? {
        if (g.id.isEmpty() || g.id.length > 64) return "The group ID is not valid."
        if (g.name.isEmpty() || g.name != cleanName(g.name)) return "The group name is not valid."
        if (g.version < 1 || g.epoch < 1) return "The group version is not valid."
        if (g.members.isEmpty() || g.members.size > MAX_MEMBERS) return "The group has a wrong number of devices."
        if (g.revoked.size > MAX_REVOKED) return "The group has too many removed devices."
        if (g.ttlMask < 0 || g.ttlMask > GroupTtl.ALL_BITS) return "The timer policy is not valid."
        val sv = g.server
        if (sv != null) {
            if (sv.mode != MODE_LOCAL && sv.mode != MODE_GLOBAL) return "The server mode is not valid."
            if (sv.hostNo < 1) return "The server host number is not valid."
            if (sv.relay.length > MAX_RELAY_LENGTH || sv.relay.any { it.isISOControl() || it == '|' || it == ',' }) return "The server relay is not valid."
            if (sv.mode == MODE_LOCAL && sv.relay.isNotEmpty()) return "A local server has no relay."
            if (sv.coAdmins.size > MAX_CO_ADMINS || sv.coAdmins.toSet().size != sv.coAdmins.size) return "The co-admin list is not valid."
            if (!g.adminsEnabled) return "A server needs co-admins switched on."
            // the co-admin list and the members with the role "admin" are the same devices
            if (g.members.filter { it.role == GroupRole.ADMIN }.map { it.id }.sorted() != sv.coAdmins.sorted()) return "The co-admin list does not match the members."
        }
        val seen = HashSet<String>()
        var owners = 0
        for (m in g.members) {
            if (!seen.add(m.id)) return "A device is listed twice."
            if (m.perms < 0 || (m.perms and GroupPerm.ALL.inv()) != 0) return "A permission value is not valid."
            if (m.platform != "android" && m.platform != "windows") return "A device has an unknown platform."
            try { if (ChatIdentity.idOf(ChatIdentity.unb64(m.publicKey)) != m.id) return "A device ID does not match its key." }
            catch (e: Exception) { return "A device key is not valid." }
            if (g.revoked.contains(m.id)) return "A removed device is still listed."
            when (m.role) {
                GroupRole.OWNER -> { owners++; if (m.id != g.ownerId || m.perms != GroupPerm.ALL) return "The owner entry is not valid." }
                GroupRole.ADMIN -> if (!g.adminsEnabled) return "Administrators are switched off."
                GroupRole.MEMBER -> { }
                else -> return "A device has an unknown role."
            }
        }
        return if (owners == 1) null else "A group needs exactly one owner."
    }

    /** the exact bytes the owner signs. Same text on Windows. Members and removed devices are sorted by ID (ordinal), so the order of the lists never matters. */
    fun canonical(g: ChatGroup): ByteArray {
        val sb = StringBuilder()
        sb.append("moveit-group-v1\n").append(g.id).append('\n').append(g.name).append('\n').append(g.ownerId).append('\n')
            .append(g.version).append('\n').append(g.epoch).append('\n').append(if (g.adminsEnabled) '1' else '0').append('\n').append(g.members.size).append('\n')
        for (m in g.members.sortedBy { it.id }) sb.append(m.id).append('|').append(m.role).append('|').append(m.perms).append('\n')
        sb.append(g.revoked.size).append('\n')
        for (r in g.revoked.sorted()) sb.append(r).append('\n')
        if (g.ttlMask != 0) sb.append("ttl|").append(g.ttlMask).append('\n')   // only when a policy is set: a group without one is signed exactly as before
        g.server?.let { sb.append("server|").append(it.mode).append('|').append(it.hostNo).append('|').append(it.relay).append('|').append(it.coAdmins.joinToString(",")).append('\n') }   // only for a server; the co-admin ORDER is signed
        return sb.toString().toByteArray(Charsets.UTF_8)
    }
}

/**
 * The groups kept on this phone, in this app's private storage. Only the OWNER of a group changes it and every change is signed by the owner's device key.
 * A group whose signature or structure is wrong is reported as not intact: it is kept (never deleted by itself), never trusted, and can be deleted by the person.
 */
object ChatGroups {
    private const val FILE = "moveit_chat_groups"
    private const val KEY = "list"
    private const val SEEN = "seen"
    const val MAX_GROUPS = 20
    private val gate = Any()

    private fun memberJson(m: GroupMember) = JSONObject().put("id", m.id).put("name", m.name).put("platform", m.platform).put("publicKey", m.publicKey)
        .put("role", m.role).put("perms", m.perms).put("addedAt", m.addedAt)

    private fun groupJson(g: ChatGroup) = JSONObject().put("id", g.id).put("name", g.name).put("ownerId", g.ownerId).put("version", g.version).put("epoch", g.epoch)
        .put("adminsEnabled", g.adminsEnabled).put("createdAt", g.createdAt).put("signature", g.signature).put("ttlMask", g.ttlMask)
        .put("members", JSONArray().also { a -> g.members.forEach { a.put(memberJson(it)) } })
        .put("revoked", JSONArray().also { a -> g.revoked.forEach { a.put(it) } })
        .also { o -> g.server?.let { s -> o.put("server", JSONObject().put("mode", s.mode).put("hostNo", s.hostNo).put("relay", s.relay).put("coAdmins", JSONArray().also { a -> s.coAdmins.forEach { a.put(it) } })) } }

    private fun parse(o: JSONObject): ChatGroup {
        val ms = o.getJSONArray("members"); val rv = o.getJSONArray("revoked")
        return ChatGroup(o.getString("id"), o.getString("name"), o.getString("ownerId"), o.getLong("version"), o.getInt("epoch"), o.getBoolean("adminsEnabled"),
            List(ms.length()) { i -> ms.getJSONObject(i).let { m -> GroupMember(m.getString("id"), m.getString("name"), m.getString("platform"), m.getString("publicKey"), m.getString("role"), m.getInt("perms"), m.optLong("addedAt", 0L)) } },
            List(rv.length()) { i -> rv.getString(i) }, o.optLong("createdAt", 0L), o.getString("signature"), o.optInt("ttlMask", 0),
            o.optJSONObject("server")?.let { s -> val ca = s.getJSONArray("coAdmins"); ServerInfo(s.getString("mode"), s.getLong("hostNo"), s.optString("relay", ""), List(ca.length()) { i -> ca.getString(i) }) })
    }

    private fun load(c: Context): MutableList<ChatGroup> {
        val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(KEY, null) ?: return mutableListOf()
        return try {
            val lg = BooleanArray(1)   // Phase 10A+: the list is sealed by ChatVault (Keystore key). Plain text of an earlier version is saved sealed after it is read once.
            val a = JSONArray(ChatVault.openFromText("groups", "list", raw, lg))
            val l = MutableList(a.length()) { i -> parse(a.getJSONObject(i)) }
            if (lg[0]) { try { c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY, ChatVault.sealToText("groups", "list", a.toString())).commit() } catch (e: Exception) { } }
            l
        } catch (e: ChatVaultLockedException) { mutableListOf()   // locked: no group is shown or changed, the value stays as it is
        } catch (e: Exception) {
            c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY + ".bad", raw).commit()   // changed or damaged: kept, never used
            mutableListOf()
        }
    }

    private fun store(c: Context, list: List<ChatGroup>) {
        val a = JSONArray(); list.forEach { a.put(groupJson(it)) }
        c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(KEY, ChatVault.sealToText("groups", "list", a.toString())).commit()   // sealed. commit: it is on disk before the screen says "done"
        remember(c, list)   // AFTER the groups: a crash in between only makes the rollback check weaker, never wrongly locks a group
        ChatEngine.serverLinksChanged()   // runs on its own thread
    }

    // ---- rollback check. This phone remembers the highest version it ever stored for every group (signed with the device key). A group list that is put
    // back from an older copy then shows a group with a LOWER version than remembered: it is treated as not intact (locked).
    // Limit: it does not help when the whole app data is restored together, and the check is only as strong as this phone's own app storage.
    private fun seenBytes(lines: List<String>) = ("moveit-group-seen-v1\n" + lines.joinToString("\n")).toByteArray(Charsets.UTF_8)

    private fun loadSeen(c: Context): Map<String, Long> {
        return try {
            val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(SEEN, null) ?: return emptyMap()
            val lines = raw.split("\n").toMutableList()
            if (lines.isEmpty() || !lines.last().startsWith("sig ")) return emptyMap()
            val sig = lines.removeAt(lines.size - 1).substring(4)
            if (!ChatIdentity.verify(ChatIdentity.publicKey(), seenBytes(lines), ChatIdentity.unb64(sig))) return emptyMap()   // edited: not trusted, starts again
            val d = HashMap<String, Long>()
            for (l in lines) { val p = l.split(" "); if (p.size == 2) p[1].toLongOrNull()?.let { d[p[0]] = it } }
            d
        } catch (e: Exception) { emptyMap() }
    }

    private fun remember(c: Context, list: List<ChatGroup>) {
        try {
            val old = loadSeen(c)
            val lines = list.sortedBy { it.id }.map { it.id + " " + maxOf(it.version, old[it.id] ?: 0L) }
            val text = (lines + ("sig " + ChatIdentity.b64(ChatIdentity.sign(seenBytes(lines))))).joinToString("\n")
            c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString(SEEN, text).commit()
        } catch (e: Exception) { }   // the check is a help: a failure here must never stop a real change
    }

    private fun rolledBack(c: Context, g: ChatGroup): Boolean = (loadSeen(c)[g.id] ?: 0L) > g.version

    fun all(c: Context): List<ChatGroup> = synchronized(gate) {
        val l = load(c)
        if (l.isNotEmpty() && c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString(SEEN, null) == null) remember(c, l)   // groups made before the check existed
        l.sortedBy { it.name.lowercase() }
    }
    fun get(c: Context, id: String): ChatGroup? = synchronized(gate) { load(c).firstOrNull { it.id == id } }

    /** structure is valid, the owner's signature is valid, and it is not OLDER than a version this phone stored before (rollback) */
    fun intact(c: Context, g: ChatGroup): Boolean = intactCore(g) && !rolledBack(c, g)

    /** the group made sense on its own: valid structure and the owner's signature */
    private fun intactCore(g: ChatGroup): Boolean = try {
        val owner = GroupRules.find(g, g.ownerId)
        GroupRules.validate(g) == null && owner != null && ChatIdentity.verify(ChatIdentity.unb64(owner.publicKey), GroupRules.canonical(g), ChatIdentity.unb64(g.signature))
    } catch (e: Exception) { false }

    // ---- sharing a group with a device that joins it (the same JSON as on Windows)

    fun toJson(g: ChatGroup): JSONObject = groupJson(g)

    fun fromJson(o: JSONObject): ChatGroup? = try { parse(o) } catch (e: Exception) { null }

    /** this phone owns the group, it is intact, and the rules let the owner invite one more device */
    fun canInviteTo(c: Context, groupId: String): Boolean {
        val g = get(c, groupId) ?: return false
        val me = ChatIdentity.deviceId()
        return g.ownerId == me && intact(c, g) && GroupRules.can(g, me, GroupAction.CREATE_INVITE) && g.members.size < GroupRules.MAX_MEMBERS
    }

    /** this phone owns the group and it is intact: it may hand out the group state (group update) */
    fun ownsIntact(c: Context, groupId: String): Boolean {
        val g = get(c, groupId) ?: return false
        return g.ownerId == ChatIdentity.deviceId() && intact(c, g)
    }

    /**
     * a group state from its owner (received after joining, or by a group update). Kept only if: the owner is a device paired with this phone and the key in
     * the state is the key it was paired with, the owner's signature and the whole structure are valid, this phone is a member, and it is NEWER than what is
     * stored (an old or the same state changes nothing). A NEWER state that lists this phone as removed deletes the local copy (REMOVED).
     * The second value is the group now kept (null after REMOVED).
     */
    fun apply(c: Context, g: ChatGroup): Pair<GroupUpdate, ChatGroup?> = synchronized(gate) {
        val me = ChatIdentity.deviceId()
        if (g.ownerId == me) throw IllegalStateException("This phone owns that group already.")
        val owner = ChatDevices.get(c, g.ownerId)
        val entry = GroupRules.find(g, g.ownerId)
        if (owner == null || !owner.approved || entry == null || entry.publicKey != owner.publicKey) throw IllegalStateException("The group did not come from a paired device.")
        if (!intactCore(g)) throw IllegalStateException("The group could not be verified.")
        val list = load(c)
        val i = list.indexOfFirst { it.id == g.id }
        if (i >= 0 && list[i].ownerId != g.ownerId) throw IllegalStateException("A group with that ID already exists.")
        if (g.members.none { it.id == me }) {
            if (i >= 0 && g.revoked.contains(me) && g.version > list[i].version) { list.removeAt(i); store(c, list); ChatGroupKeys.delete(c, g.id); return@synchronized Pair(GroupUpdate.REMOVED, null) }
            if (i >= 0 && g.version <= list[i].version) return@synchronized Pair(GroupUpdate.CURRENT, list[i])
            throw IllegalStateException("This phone is not a member of that group.")
        }
        if (i >= 0) {
            if (list[i].version >= g.version) return@synchronized Pair(GroupUpdate.CURRENT, list[i])   // old or the same: ignored (no rollback)
            list[i] = g
        } else {
            if (list.size >= MAX_GROUPS) throw IllegalStateException("There are already $MAX_GROUPS groups on this phone.")
            list.add(g)
        }
        store(c, list)
        Pair(GroupUpdate.UPDATED, g)
    }

    /** the state that came with a new pairing: same checks as apply; being removed counts as an error here */
    fun accept(c: Context, g: ChatGroup): ChatGroup {
        val (r, stored) = apply(c, g)
        if (r == GroupUpdate.REMOVED) throw IllegalStateException("This phone is not a member of that group.")
        return stored!!
    }

    private fun seal(g: ChatGroup) = g.copy(signature = ChatIdentity.b64(ChatIdentity.sign(GroupRules.canonical(g))))

    private fun need(g: ChatGroup, me: String, a: GroupAction, target: String? = null) {
        if (!GroupRules.can(g, me, a, target)) throw IllegalStateException("This device is not allowed to do that in this group.")
    }

    private fun now() = System.currentTimeMillis()

    /** [server] null = an ordinary group; otherwise it is made as a Local Chat server (Phase 8B) with this device as its admin */
    fun create(c: Context, name: String, myName: String, server: ServerInfo? = null): ChatGroup {
        val n = GroupRules.cleanName(name)
        if (n.isEmpty()) throw IllegalStateException("Give the group a name.")
        val me = ChatIdentity.deviceId()
        val t = now()
        synchronized(gate) {
            val list = load(c)
            if (list.size >= MAX_GROUPS) throw IllegalStateException("There are already $MAX_GROUPS groups on this phone. Delete one first.")
            val owner = GroupMember(me, ChatPairing.clean(myName), "android", ChatIdentity.b64(ChatIdentity.publicKey()), GroupRole.OWNER, GroupPerm.ALL, t)
            val id = ChatIdentity.b64(ByteArray(16).also { SecureRandom().nextBytes(it) })
            val g = seal(ChatGroup(id, n, me, 1, 1, server != null, listOf(owner), emptyList(), t, "", 0, server))
            GroupRules.validate(g)?.let { throw IllegalStateException(it) }
            if (!ChatGroupKeys.ownerSync(c, g, null)) throw IllegalStateException("The key of this phone could not be opened, so the group key cannot be made. Nothing was created.")
            list.add(g); store(c, list)
            return g
        }
    }

    private fun keysMatter(a: ChatGroup, b: ChatGroup) = a.epoch != b.epoch || a.members.map { it.id }.sorted() != b.members.map { it.id }.sorted()

    // every change: the group must be intact, this device must be the owner, the rule must allow it, the version goes up, the owner signs, the result must validate
    private fun mutate(c: Context, id: String, change: (ChatGroup, String) -> ChatGroup): ChatGroup = synchronized(gate) {
        val list = load(c)
        val i = list.indexOfFirst { it.id == id }
        if (i < 0) throw IllegalStateException("This group no longer exists.")
        val g = list[i]; val me = ChatIdentity.deviceId()
        if (!intact(c, g)) throw IllegalStateException("This group was changed outside Move It, so it is locked. You can delete it.")
        if (g.ownerId != me) throw IllegalStateException("Only the owner of the group can change it.")
        val n = seal(change(g, me).copy(version = g.version + 1))
        GroupRules.validate(n)?.let { throw IllegalStateException(it) }
        // a new key version, or a device that joined or left: the group key is made / the member list of the keys is updated BEFORE the change is saved. If that is not possible
        // (key store locked) nothing changes: a removal that leaves the old key in use would not protect anything.
        if (keysMatter(g, n) && !ChatGroupKeys.ownerSync(c, n, g)) throw IllegalStateException("The key of this phone could not be opened, so the group key cannot be changed. Nothing was changed.")
        list[i] = n; store(c, list)
        n
    }

    fun rename(c: Context, id: String, name: String) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.RENAME)
        val n = GroupRules.cleanName(name)
        if (n.isEmpty()) throw IllegalStateException("Give the group a name.")
        g.copy(name = n)
    }

    /** the owner adds a device that is already paired with this phone. A device that was removed before is only added again by this explicit action. */
    fun addMember(c: Context, id: String, d: ChatDevice) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.APPROVE_DEVICE)
        if (!d.approved) throw IllegalStateException("Pair this device first.")
        if (g.members.any { it.id == d.id }) throw IllegalStateException("This device is already in the group.")
        if (g.members.size >= GroupRules.MAX_MEMBERS) throw IllegalStateException("A group can have at most ${GroupRules.MAX_MEMBERS} devices.")
        if (ChatIdentity.idOf(ChatIdentity.unb64(d.publicKey)) != d.id) throw IllegalStateException("Device ID does not match its key.")
        val mem = GroupMember(d.id, ChatPairing.clean(d.name), d.platform, d.publicKey, GroupRole.MEMBER, GroupPerm.MEMBER_DEFAULT, now())
        // the key version goes up too: the new device gets only the keys from this version on, so it cannot read what was written before it joined
        g.copy(members = g.members + mem, revoked = g.revoked.filter { it != d.id }, epoch = g.epoch + 1)
    }

    /** removes the device, writes it to the removed list (a stale copy of the group cannot bring it back) and raises the key version: a NEW group key is made and the removed device never gets it */
    fun removeMember(c: Context, id: String, deviceId: String) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.REMOVE_MEMBER, deviceId)
        val rev = (g.revoked.filter { it != deviceId } + deviceId).takeLast(GroupRules.MAX_REVOKED)
        g.copy(members = g.members.filter { it.id != deviceId }, revoked = rev, epoch = g.epoch + 1, server = g.server?.let { it.copy(coAdmins = it.coAdmins.filter { x -> x != deviceId }) })
    }

    fun setRole(c: Context, id: String, deviceId: String, role: String) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.CHANGE_ROLES, deviceId)
        if (role != GroupRole.ADMIN && role != GroupRole.MEMBER) throw IllegalStateException("Unknown role.")
        if (role == GroupRole.ADMIN && !g.adminsEnabled) throw IllegalStateException("Turn on administrators first.")
        // an administrator starts with every permission, a member goes back to the plain default; the owner can adjust it afterwards
        // in a server the co-admin list (the order of takeover) follows the roles: a new co-admin goes to the end of the list
        val server = g.server?.let { s -> s.copy(coAdmins = s.coAdmins.filter { x -> x != deviceId } + (if (role == GroupRole.ADMIN) listOf(deviceId) else emptyList())) }
        g.copy(members = g.members.map { if (it.id == deviceId) it.copy(role = role, perms = if (role == GroupRole.ADMIN) GroupPerm.ALL else GroupPerm.MEMBER_DEFAULT) else it }, server = server)
    }

    fun setPerms(c: Context, id: String, deviceId: String, perms: Int) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.CHANGE_PERMISSIONS, deviceId)
        if (perms < 0 || (perms and GroupPerm.ALL.inv()) != 0) throw IllegalStateException("Unknown permission.")
        g.copy(members = g.members.map { if (it.id == deviceId) it.copy(perms = perms) else it })
    }

    /** switching administrators off turns every administrator back into a member */
    fun setAdminsEnabled(c: Context, id: String, on: Boolean) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.TOGGLE_ADMINS)
        if (g.server != null && !on) throw IllegalStateException("A server always has co-admins switched on.")
        if (on) g.copy(adminsEnabled = true)
        else g.copy(adminsEnabled = false, members = g.members.map { if (it.role == GroupRole.ADMIN) it.copy(role = GroupRole.MEMBER, perms = GroupPerm.MEMBER_DEFAULT) else it })
    }

    /** which disappearing-message timers the group allows (owner only). Every bit set (or none) = no restriction. Signed with the rest of the group state. */
    fun setTimerPolicy(c: Context, id: String, mask: Int) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.CHANGE_TIMER_POLICY)
        if (mask < 0 || mask > GroupTtl.ALL_BITS) throw IllegalStateException("Unknown timer.")
        g.copy(ttlMask = if (mask == GroupTtl.ALL_BITS) 0 else mask)
    }

    /** the owner (the server's admin) changes how the server is reached. Local to Global keeps the join code. The relay itself comes in Phase 8D. */
    fun setServerMode(c: Context, id: String, mode: String, relay: String) = mutate(c, id) { g, me ->
        need(g, me, GroupAction.CHANGE_SERVER)
        val s = g.server ?: throw IllegalStateException("This group is not a server.")
        if (mode != GroupRules.MODE_LOCAL && mode != GroupRules.MODE_GLOBAL) throw IllegalStateException("Unknown server mode.")
        g.copy(server = s.copy(mode = mode, relay = if (mode == GroupRules.MODE_LOCAL) "" else relay.trim()))
    }

    fun rotateKey(c: Context, id: String) = mutate(c, id) { g, me -> need(g, me, GroupAction.ROTATE_KEY); g.copy(epoch = g.epoch + 1) }

    /** removes this phone's copy of the group (works for a locked group too). It never touches other devices. */
    fun delete(c: Context, id: String) { synchronized(gate) { val l = load(c); if (l.removeAll { it.id == id }) store(c, l) }; ChatGroupKeys.delete(c, id); try { ServerCodes.remove(c, id) } catch (e: Exception) { } }

    /** groups owned by this phone that contain [deviceId] */
    fun ownedWith(c: Context, deviceId: String): List<ChatGroup> {
        val me = ChatIdentity.deviceId()
        return all(c).filter { it.ownerId == me && it.members.any { m -> m.id == deviceId } }
    }

    /** an unpaired device must also lose its place in every group this phone owns. Returns how many groups were changed. */
    fun revokeEverywhere(c: Context, deviceId: String): Int {
        var n = 0
        for (g in ownedWith(c, deviceId)) try { removeMember(c, g.id, deviceId); n++ } catch (e: Exception) { }
        return n
    }
}
