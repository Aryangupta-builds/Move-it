package com.moveit.companion

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.Base64
import org.json.JSONObject

/** Our own profile: a name, a small photo (base64 of a JPEG, "" = none) and a version number that goes up with every change. */
data class ChatOwnProfile(val name: String, val photo: String, val ver: Long)

/** The profile another paired device told us. [kind] is "phone", "tablet", "laptop" or "" (not told). */
data class ChatPeerProfile(val name: String, val kind: String, val photo: String, val ver: Long)

/**
 * Local Chat, profiles (Phase 6b). Each device has an OWN profile (a name, a small photo and its kind: laptop, phone or tablet) that it tells every paired device over the
 * encrypted chat connection ({"t":"prof"}, only to a device that announced the "prof1" capability). The profile of another device is kept here too.
 * Rules: the name is at most 40 characters without control characters; the photo is a square JPEG of at most 40,000 bytes (made small BEFORE it is saved or sent); a profile with an
 * older version number never replaces a newer one; a profile is accepted only over the authenticated connection of that device. Both values are sealed (ChatVault) like the device list.
 * What the person types as a nickname for a contact always wins on this phone (see [nameOf]).
 */
object ChatProfiles {
    const val MAX_NAME = 40
    const val MAX_PHOTO = 40_000
    private const val FILE = "moveit_chat_profile"
    private val gate = Any()
    @Volatile private var ctx: Context? = null
    private var ownCache: ChatOwnProfile? = null
    private var peersCache: MutableMap<String, ChatPeerProfile>? = null
    private val bitmaps = HashMap<String, Bitmap>()

    fun init(c: Context) { ctx = c.applicationContext }

    /** "tablet" on a screen of 600 dp or more (the smallest side), else "phone" */
    fun ownKind(c: Context): String = if (c.resources.configuration.smallestScreenWidthDp >= 600) "tablet" else "phone"

    /** no control characters, trimmed, at most MAX_NAME characters (never cut in the middle of an emoji) */
    fun clean(s: String?): String {
        if (s.isNullOrEmpty()) return ""
        val sb = StringBuilder(s.length)
        for (ch in s) if (!Character.isISOControl(ch)) sb.append(ch)
        var t = sb.toString().trim()
        if (t.length > MAX_NAME) { var n = MAX_NAME; if (Character.isHighSurrogate(t[n - 1])) n--; t = t.substring(0, n).trimEnd() }
        return t
    }

    private fun validPhoto(b64: String): Boolean = try {
        if (b64.length > MAX_PHOTO / 3 * 4 + 8) false
        else {
            val b = Base64.decode(b64, Base64.DEFAULT)
            b.size in 8..MAX_PHOTO && b[0] == 0xFF.toByte() && b[1] == 0xD8.toByte() && b[2] == 0xFF.toByte()   // a JPEG, nothing else
        }
    } catch (e: Exception) { false }

    // ---- own profile
    fun own(): ChatOwnProfile = synchronized(gate) {
        ownCache?.let { return it }
        val c = ctx ?: return ChatOwnProfile("", "", 0)
        try {
            val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString("own", null)
            val p = if (raw == null) ChatOwnProfile("", "", 0) else {
                val o = JSONObject(ChatVault.openFromText("profile", "own", raw, BooleanArray(1)))
                val ph = o.optString("photo", "")
                ChatOwnProfile(clean(o.optString("name", "")), if (ph.isNotEmpty() && validPhoto(ph)) ph else "", o.optLong("ver", 0))
            }
            // nobody is asked for a name: a random one is made once and kept (the person can still change it in the profile)
            val q = if (p.name.isNotEmpty()) p else {
                val n = ChatOwnProfile(WebChat.anon(), p.photo, maxOf(System.currentTimeMillis(), p.ver + 1))
                val o = JSONObject().put("name", n.name).put("photo", n.photo).put("ver", n.ver)
                c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString("own", ChatVault.sealToText("profile", "own", o.toString())).commit()
                n
            }
            ownCache = q
            q
        } catch (e: Exception) { ChatOwnProfile("", "", 0) }   // locked or damaged: nothing is shown or sent, and nothing is cached
    }

    /** saves the own profile. [photo]: null = keep the photo, "" = remove it, otherwise a JPEG (base64). Throws when it cannot be saved. */
    fun setOwn(c: Context, name: String, photo: String?) {
        synchronized(gate) {
            init(c)
            val old = own()
            val ph = photo ?: old.photo
            require(ph.isEmpty() || validPhoto(ph)) { "The photo is not a valid small picture." }
            val next = ChatOwnProfile(clean(name), ph, maxOf(System.currentTimeMillis(), old.ver + 1))
            val o = JSONObject().put("name", next.name).put("photo", next.photo).put("ver", next.ver)
            c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString("own", ChatVault.sealToText("profile", "own", o.toString())).commit()
            ownCache = next
        }
    }

    /** the frame that tells a paired device who we are */
    fun frame(c: Context): JSONObject {
        val o = own()
        return JSONObject().put("t", "prof").put("v", 1).put("name", o.name).put("kind", ownKind(c)).put("ver", o.ver).put("photo", o.photo)
    }

    // ---- profiles of other devices
    private fun peers(): MutableMap<String, ChatPeerProfile> {
        peersCache?.let { return it }
        val c = ctx ?: return HashMap()
        return try {
            val raw = c.getSharedPreferences(FILE, Context.MODE_PRIVATE).getString("peers", null)
            val m = HashMap<String, ChatPeerProfile>()
            if (raw != null) {
                val o = JSONObject(ChatVault.openFromText("profile", "peers", raw, BooleanArray(1)))
                for (k in o.keys()) { val p = o.getJSONObject(k); m[k] = ChatPeerProfile(p.optString("name", ""), p.optString("kind", ""), p.optString("photo", ""), p.optLong("ver", 0)) }
            }
            peersCache = m
            m
        } catch (e: Exception) { HashMap() }   // locked or damaged: no profiles are shown, nothing is cached
    }

    private fun storePeers(c: Context, m: Map<String, ChatPeerProfile>) {
        val o = JSONObject()
        for ((k, p) in m) o.put(k, JSONObject().put("name", p.name).put("kind", p.kind).put("photo", p.photo).put("ver", p.ver))
        c.getSharedPreferences(FILE, Context.MODE_PRIVATE).edit().putString("peers", ChatVault.sealToText("profile", "peers", o.toString())).commit()
        peersCache = HashMap(m)
    }

    fun peer(id: String): ChatPeerProfile? = synchronized(gate) { peers()[id] }

    /** a profile that a paired device sent. true = it was new and is stored. Anything wrong with it (too long, not a JPEG, older version) is dropped. */
    fun acceptPeer(c: Context, id: String, name: String?, kind: String?, photo: String?, ver: Long): Boolean {
        if (id.isEmpty() || id.length > 64 || ver < 0) return false
        val k = if (kind == "phone" || kind == "tablet" || kind == "laptop") kind else ""
        val ph = if (photo.isNullOrEmpty() || !validPhoto(photo)) "" else photo
        return try {
            synchronized(gate) {
                init(c)
                val all = HashMap(peers())
                val old = all[id]
                if (old != null && old.ver >= ver) return false
                all[id] = ChatPeerProfile(clean(name), k, ph, ver)
                storePeers(c, all)
                true
            }
        } catch (e: Exception) { false }
    }

    fun forgetPeer(c: Context, id: String) {
        try { synchronized(gate) { init(c); val all = HashMap(peers()); if (all.remove(id) != null) storePeers(c, all) } } catch (e: Exception) { }
    }

    /** the name shown for a paired device: the nickname the person typed, else the name the device told us, else the name it paired with */
    fun nameOf(d: ChatDevice): String {
        if (d.nickname.isNotEmpty()) return d.nickname
        val n = peer(d.id)?.name
        return if (n != null && n.isNotEmpty()) n else d.name
    }

    /** a decoded photo; [key] names this picture version so it is decoded once. null = it cannot be shown. */
    fun photoBitmap(key: String, b64: String): Bitmap? = synchronized(gate) {
        if (b64.isEmpty()) return null
        bitmaps[key]?.let { return it }
        try {
            val b = Base64.decode(b64, Base64.DEFAULT)
            val bm = BitmapFactory.decodeByteArray(b, 0, b.size) ?: return null
            if (bitmaps.size > 64) bitmaps.clear()
            bitmaps[key] = bm
            bm
        } catch (e: Exception) { null }
    }
}
