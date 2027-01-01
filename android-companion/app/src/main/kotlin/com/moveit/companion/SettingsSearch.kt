package com.moveit.companion

// Upgrade Phase 2: settings search for Android. Pure logic (no views), so it can be checked without a device.
// The index is built from the REAL settings rows on the screen (MainActivity.showSettingsCategories), so a setting that is not shown can never be found.
// ALIASES only adds words people type for a real setting. Each key must be the exact title of a real row; tools/test_settings_search.py checks this.
// Written, NOT compiled, NOT tested on a device.
object SettingsSearch {

    class Entry(val category: Int, val title: String, val allText: String)
    class Hit(val entry: Entry, val score: Int)

    val ALIASES: Map<String, String> = mapOf(
        "Backup full device" to "backup whole phone everything contacts calls calendar texts",
        "Backup one file" to "backup single file copy drive folder",
        "Restore from a backup" to "restore recover put back",
        "MOVE IT branding" to "brand logo name shared link footer",
        "Transfer finished notification" to "notification alert finished done toast",
        "File name in the progress notification" to "notification privacy file name progress",
        "Background and battery" to "battery background optimization keep running killed",
        "Permission setup" to "permission allow notification camera qr onboarding intro welcome access setup",
        "App permissions" to "permission allow storage camera access",
        "Connection log" to "log connection problem receiving not starting",
        "Folder for received files" to "download downloads destination where saved location",
        "Privacy Policy" to "privacy policy data terms",
        "Auto updater" to "update version new release automatic",
        "Check for a new version" to "update upgrade version release",
    )

    // chips shown when nothing matches: each word must find at least one real row
    val SUGGESTIONS = listOf("notification", "backup", "battery", "folder", "update")

    private val STOP = setOf("a", "an", "the", "my", "to", "of", "in", "on", "for", "how", "do", "i", "is", "me", "can")

    private val SAME = mapOf(
        "dark" to "theme", "light" to "theme", "night" to "theme", "appearance" to "theme", "colour" to "theme", "color" to "theme",
        "alert" to "notification", "notify" to "notification", "toast" to "notification",
        "download" to "folder", "downloads" to "folder", "destination" to "folder", "location" to "folder", "directory" to "folder",
        "upgrade" to "update", "version" to "update", "release" to "update",
        "rename" to "name", "nickname" to "name",
        "recover" to "restore",
        "wifi" to "network", "internet" to "network",
        "privacy" to "security", "private" to "security", "encrypt" to "security", "encryption" to "security",
    )

    fun words(text: String): List<String> =
        text.lowercase().split(Regex("[^a-z0-9]+")).filter { it.isNotEmpty() && it !in STOP }.map { norm(it) }

    private fun norm(w: String): String {
        val s = SAME[w] ?: w
        if (SAME.containsValue(s)) return s
        return if (s.length > 3 && s.endsWith("s") && !s.endsWith("ss")) s.dropLast(1) else s
    }

    // one typo is forgiven for words of five letters or more (insertion, deletion or one changed letter)
    private fun oneTypo(a: String, b: String): Boolean {
        if (a.length < 5 || b.length < 5 || Math.abs(a.length - b.length) > 1) return false
        var i = 0; var j = 0; var diff = 0
        while (i < a.length && j < b.length) {
            if (a[i] == b[j]) { i++; j++; continue }
            if (++diff > 1) return false
            when { a.length > b.length -> i++; a.length < b.length -> j++; else -> { i++; j++ } }
        }
        return diff + (a.length - i) + (b.length - j) <= 1
    }

    // 3 = a word of the title starts with it, 2 = a word elsewhere (caption, aliases, category) starts with it, 1 = one typo away, 0 = not found
    private fun wordScore(q: String, title: List<String>, rest: List<String>): Int = when {
        title.any { it.startsWith(q) } -> 3
        rest.any { it.startsWith(q) } -> 2
        (title + rest).any { oneTypo(q, it) } -> 1
        else -> 0
    }

    /** Every meaningful word of the query has to be found. Best match first. Rows of the open category are not preferred: the search covers all of them. */
    fun rank(query: String, index: List<Entry>, categoryNames: List<String>): List<Hit> {
        val q = words(query)
        if (q.isEmpty() || query.trim().length < 2) return emptyList()
        val hits = ArrayList<Hit>()
        for (e in index) {
            val title = words(e.title)
            val rest = words(e.allText + " " + (ALIASES[e.title] ?: "") + " " + categoryNames.getOrElse(e.category) { "" })
            var total = 0; var ok = true
            for (w in q) { val s = wordScore(w, title, rest); if (s == 0) { ok = false; break }; total += s }
            if (ok) hits.add(Hit(e, total))
        }
        hits.sortWith(compareByDescending<Hit> { it.score }.thenBy { it.entry.title.length })
        if (hits.isEmpty()) return hits
        val floor = hits[0].score * 2 / 3   // weak matches next to a strong one are noise
        return hits.filter { it.score >= floor }.take(8)
    }
}
