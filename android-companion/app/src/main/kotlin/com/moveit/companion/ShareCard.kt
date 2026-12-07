package com.moveit.companion

import android.content.ContentValues
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.Typeface
import android.net.Uri
import android.os.Build
import android.provider.MediaStore

/**
 * The picture that goes with a shared link (the "MOVE IT card"): logo, what is shared, and either a padlock (the link has a password)
 * or a preview of the first file. Apps that cannot send a picture together with text get the branding line in front of the link instead
 * ([brandedText]). Both can be switched off in Settings (prefs "share_card" and "share_brand"); the Windows app has the same two switches.
 */
object ShareCard {
    fun cardOn(c: Context) = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getBoolean("share_card", true)
    fun brandOn(c: Context) = c.getSharedPreferences("moveit", Context.MODE_PRIVATE).getBoolean("share_brand", true)

    /** the text that is shared with the link: a short MOVE IT line first (when switched on), then the link */
    fun brandedText(c: Context, link: String): String = if (brandOn(c)) "Shared with MOVE IT\n$link" else link

    private fun preview(c: Context, f: LinkFile?): Bitmap? {
        if (f == null) return null
        val ext = f.name.substringAfterLast('.', "").lowercase()
        try {
            if (ext in setOf("jpg", "jpeg", "png", "webp", "gif", "bmp", "heic")) {
                val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                c.contentResolver.openInputStream(f.uri)?.use { BitmapFactory.decodeStream(it, null, o) }
                var s = 1; while (o.outWidth / s > 1200 || o.outHeight / s > 1200) s *= 2
                val o2 = BitmapFactory.Options().apply { inSampleSize = s }
                return c.contentResolver.openInputStream(f.uri)?.use { BitmapFactory.decodeStream(it, null, o2) }
            }
            if (ext in setOf("mp4", "mkv", "mov", "webm", "3gp", "avi")) {
                val r = android.media.MediaMetadataRetriever()
                try { r.setDataSource(c, f.uri); return r.getFrameAtTime(1_000_000) } finally { try { r.release() } catch (e: Exception) { } }
            }
        } catch (e: Throwable) { }
        return null
    }

    fun build(c: Context, files: List<LinkFile>, locked: Boolean, link: String): Bitmap {
        val w = 1200; val h = 630
        val bmp = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        val cv = Canvas(bmp)
        val p = Paint(Paint.ANTI_ALIAS_FLAG)
        p.shader = LinearGradient(0f, 0f, w.toFloat(), h.toFloat(), 0xFF101114.toInt(), 0xFF1B2433.toInt(), Shader.TileMode.CLAMP)
        cv.drawRect(0f, 0f, w.toFloat(), h.toFloat(), p); p.shader = null
        val blue = 0xFF3E91FF.toInt()

        // logo + name
        try {
            val lg = BitmapFactory.decodeResource(c.resources, R.drawable.ic_launcher)
            if (lg != null) cv.drawBitmap(Bitmap.createScaledBitmap(lg, 88, 88, true), 64f, 56f, p)
        } catch (e: Throwable) { }
        p.color = 0xFFFFFFFF.toInt(); p.typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD); p.textSize = 40f; p.letterSpacing = 0.12f
        cv.drawText("MOVE IT", 168f, 114f, p); p.letterSpacing = 0f

        // text block
        val n = files.size
        val total = files.sumOf { it.size }
        val title = if (n == 1) files[0].name else "$n files"
        p.textSize = 54f; p.color = 0xFFFFFFFF.toInt()
        var t = title
        while (t.length > 3 && p.measureText(t) > 560f) t = t.dropLast(2)
        if (t != title) t = t.trimEnd() + "…"
        cv.drawText(t, 64f, 300f, p)
        p.typeface = Typeface.DEFAULT; p.textSize = 34f; p.color = 0xFFAEB0B5.toInt()
        val sz = when { total >= 1L shl 30 -> "%.1f GB".format(total / 1073741824.0); total >= 1L shl 20 -> "%.1f MB".format(total / 1048576.0); else -> "${maxOf(1L, total / 1024)} KB" }
        cv.drawText(if (n == 1) sz else "$n files  \u2022  $sz", 64f, 354f, p)
        p.color = blue; p.textSize = 32f
        cv.drawText(if (locked) "Password protected. Open the link to unlock." else "Open the link to download.", 64f, 430f, p)
        p.color = 0xFF7C7F86.toInt(); p.textSize = 28f
        var host = link.substringAfter("://").substringBefore('/')
        if (host.length > 38) host = host.take(36) + "…"
        cv.drawText(host, 64f, 568f, p)

        // right: padlock or preview
        val box = RectF(700f, 120f, 1136f, 556f)
        p.color = 0xFF23262C.toInt(); cv.drawRoundRect(box, 44f, 44f, p)
        if (locked) {
            val cx = box.centerX(); val cy = box.centerY() + 24f
            p.color = blue; p.style = Paint.Style.STROKE; p.strokeWidth = 26f; p.strokeCap = Paint.Cap.ROUND
            val sh = Path(); sh.moveTo(cx - 70f, cy - 20f); sh.lineTo(cx - 70f, cy - 70f); sh.arcTo(RectF(cx - 70f, cy - 140f, cx + 70f, cy), 180f, 180f); sh.lineTo(cx + 70f, cy - 20f)
            cv.drawPath(sh, p)
            p.style = Paint.Style.FILL; cv.drawRoundRect(RectF(cx - 110f, cy - 20f, cx + 110f, cy + 130f), 36f, 36f, p)
            p.color = 0xFFFFFFFF.toInt(); cv.drawCircle(cx, cy + 40f, 17f, p); cv.drawRect(cx - 7f, cy + 40f, cx + 7f, cy + 90f, p)
        } else {
            val pv = preview(c, files.firstOrNull())
            if (pv != null) {
                val s = maxOf(box.width() / pv.width, box.height() / pv.height)
                val sw = pv.width * s; val sh2 = pv.height * s
                val save = cv.save()
                val clip = Path(); clip.addRoundRect(box, 44f, 44f, Path.Direction.CW); cv.clipPath(clip)
                cv.drawBitmap(Bitmap.createScaledBitmap(pv, sw.toInt().coerceAtLeast(1), sh2.toInt().coerceAtLeast(1), true), box.centerX() - sw / 2f, box.centerY() - sh2 / 2f, null)
                cv.restoreToCount(save)
            } else {
                val ext = (files.firstOrNull()?.name?.substringAfterLast('.', "") ?: "").uppercase().take(5).ifEmpty { "FILE" }
                p.color = 0xFF2F7BF5.toInt(); cv.drawRoundRect(RectF(box.centerX() - 110f, box.centerY() - 140f, box.centerX() + 110f, box.centerY() + 140f), 28f, 28f, p)
                p.color = 0xFFFFFFFF.toInt(); p.typeface = Typeface.create(Typeface.DEFAULT, Typeface.BOLD); p.textSize = 64f; p.textAlign = Paint.Align.CENTER
                cv.drawText(ext, box.centerX(), box.centerY() + 22f, p); p.textAlign = Paint.Align.LEFT
            }
        }
        return bmp
    }

    /** saves the card to Pictures/MOVE IT and returns its content address (Android 10 and newer; older phones share the text only) */
    fun save(c: Context, bmp: Bitmap): Uri? {
        if (Build.VERSION.SDK_INT < 29) return null
        return try {
            val v = ContentValues().apply {
                put(MediaStore.Images.Media.DISPLAY_NAME, "MoveIt-link-${System.currentTimeMillis()}.png")
                put(MediaStore.Images.Media.MIME_TYPE, "image/png")
                put(MediaStore.Images.Media.RELATIVE_PATH, "Pictures/MOVE IT")
                put(MediaStore.Images.Media.IS_PENDING, 1)
            }
            val uri = c.contentResolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, v) ?: return null
            c.contentResolver.openOutputStream(uri)?.use { bmp.compress(Bitmap.CompressFormat.PNG, 100, it) }
            v.clear(); v.put(MediaStore.Images.Media.IS_PENDING, 0); c.contentResolver.update(uri, v, null, null)
            uri
        } catch (e: Throwable) { null }
    }
}
