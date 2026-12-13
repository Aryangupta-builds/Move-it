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
                if (Build.VERSION.SDK_INT >= 28) {   // ImageDecoder keeps the photo's rotation
                    return android.graphics.ImageDecoder.decodeBitmap(android.graphics.ImageDecoder.createSource(c.contentResolver, f.uri)) { d, info, _ ->
                        d.allocator = android.graphics.ImageDecoder.ALLOCATOR_SOFTWARE
                        var k = 1; while (info.size.width / k > 1200 || info.size.height / k > 1200) k *= 2
                        d.setTargetSampleSize(k)
                    }
                }
                val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                c.contentResolver.openInputStream(f.uri)?.use { BitmapFactory.decodeStream(it, null, o) }
                var s = 1; while (o.outWidth / s > 1200 || o.outHeight / s > 1200) s *= 2
                val o2 = BitmapFactory.Options().apply { inSampleSize = s }
                return c.contentResolver.openInputStream(f.uri)?.use { BitmapFactory.decodeStream(it, null, o2) }
            }
            if (ext == "pdf") {
                c.contentResolver.openFileDescriptor(f.uri, "r")?.use { fd ->
                    android.graphics.pdf.PdfRenderer(fd).use { pdf ->
                        pdf.openPage(0).use { page ->
                            val k = 1000f / maxOf(page.width, page.height)
                            val b = Bitmap.createBitmap(maxOf(1, (page.width * k).toInt()), maxOf(1, (page.height * k).toInt()), Bitmap.Config.ARGB_8888)
                            b.eraseColor(0xFFFFFFFF.toInt())
                            page.render(b, null, null, android.graphics.pdf.PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                            return b
                        }
                    }
                }
            }
            if (ext in setOf("mp4", "mkv", "mov", "webm", "3gp", "avi")) {
                val r = android.media.MediaMetadataRetriever()
                try { r.setDataSource(c, f.uri); return r.getFrameAtTime(1_000_000) } finally { try { r.release() } catch (e: Exception) { } }
            }
        } catch (e: Throwable) { }
        return null
    }

    private fun size(v: Long) = when { v >= 1L shl 30 -> "%.1f GB".format(v / 1073741824.0); v >= 1L shl 20 -> "%.1f MB".format(v / 1048576.0); else -> "${maxOf(1L, v / 1024)} KB" }

    /** 9:16 card in the website's light or dark look, following the app's theme. Same positions as ShareCardWin.cs. */
    fun build(c: Context, files: List<LinkFile>, locked: Boolean, link: String): Bitmap {
        val bmp = Bitmap.createBitmap(1080, 1920, Bitmap.Config.ARGB_8888)
        val cv = Canvas(bmp)
        val p = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
        val dark = Theme.want(c)                          // Settings > Appearance, or the phone's setting
        fun pick(light: Long, night: Long) = (if (dark) night else light).toInt()
        val ink = pick(0xFF0E1120, 0xFFF2F2F4); val ink2 = pick(0xFF41475A, 0xFFB9B9C2); val muted = pick(0xFF5F6577, 0xFF9191A0)
        val blue = pick(0xFF2563EB, 0xFF4F8DFF); val white = 0xFFFFFFFF.toInt()
        val bold = Typeface.create(Typeface.DEFAULT, Typeface.BOLD)
        fun fill(color: Int, box: RectF, r: Float) { p.color = color; cv.drawRoundRect(box, r, r, p) }
        fun line(text: String, y: Float, px: Float, color: Int, strong: Boolean = false, max: Float = 856f, cx: Float = 540f) {
            p.textSize = px; p.color = color; p.typeface = if (strong) bold else Typeface.DEFAULT; p.textAlign = Paint.Align.CENTER
            var s = text
            if (p.measureText(s) > max) { while (s.length > 1 && p.measureText("$s…") > max) s = s.dropLast(1); s = s.trimEnd() + "…" }
            cv.drawText(s, cx, y, p)
        }

        p.shader = LinearGradient(0f, 0f, 0f, 1920f,
            intArrayOf(pick(0xFFE4ECFD, 0xFF131A2E), pick(0xFFEFEAFB, 0xFF17132A), pick(0xFFF5F6FA, 0xFF09090B), pick(0xFFF5F6FA, 0xFF09090B)), floatArrayOf(0f, 0.18f, 0.42f, 1f), Shader.TileMode.CLAMP)
        cv.drawRect(0f, 0f, 1080f, 1920f, p); p.shader = null

        // logo + name, centred
        p.typeface = bold; p.textSize = 46f; p.color = ink
        val left = (1080f - (96f + 20f + p.measureText("MOVE IT"))) / 2f
        try {
            c.getDrawable(R.drawable.ic_launcher)?.let { it.setBounds(left.toInt(), 80, left.toInt() + 96, 176); it.draw(cv) }
        } catch (e: Throwable) { }
        cv.drawText("MOVE IT", left + 116f, 144f, p)

        val n = files.size
        p.shader = LinearGradient(190f, 0f, 890f, 0f, intArrayOf(blue, 0xFF8B5CF6.toInt(), 0xFFF43F5E.toInt()), floatArrayOf(0f, 0.55f, 1f), Shader.TileMode.CLAMP)
        line(if (n == 1) "A file for you" else "$n files for you", 290f, 76f, ink, true, 960f)
        p.shader = null

        // white card: preview (or padlock) + name + size; below it the QR code and the link, so the picture alone is enough to open the files
        fill(pick(0x120E1120, 0x1AFFFFFF), RectF(70f, 338f, 1010f, 1142f), 50f)
        fill(pick(0xFFFFFFFF, 0xFF121215), RectF(72f, 340f, 1008f, 1140f), 48f)
        val list = n > 1 && !locked                       // a locked link never lists its file names
        val box = RectF(112f, 380f, 968f, if (list) 780f else 880f)
        fill(pick(0xFFF0F2F7, 0xFF1B1B20), box, 28f)

        val pv = if (locked) null else preview(c, files.firstOrNull())
        val cx = box.centerX(); val cy = box.centerY()
        if (locked) {
            p.color = blue; p.style = Paint.Style.STROKE; p.strokeWidth = 30f; p.strokeCap = Paint.Cap.ROUND
            val sh = Path(); sh.moveTo(cx - 84f, cy); sh.lineTo(cx - 84f, cy - 60f); sh.arcTo(RectF(cx - 84f, cy - 144f, cx + 84f, cy + 24f), 180f, 180f); sh.lineTo(cx + 84f, cy)
            cv.drawPath(sh, p)
            p.style = Paint.Style.FILL; fill(blue, RectF(cx - 132f, cy, cx + 132f, cy + 180f), 40f)
            p.color = white; cv.drawCircle(cx, cy + 74f, 21f, p); cv.drawRect(cx - 9f, cy + 74f, cx + 9f, cy + 132f, p)
        } else if (pv != null) {
            // whole file, fitted inside the box, never cropped
            val k = minOf((box.width() - 40f) / pv.width, (box.height() - 40f) / pv.height)
            val w = pv.width * k; val h = pv.height * k
            cv.drawBitmap(pv, null, RectF(cx - w / 2f, cy - h / 2f, cx + w / 2f, cy + h / 2f), p)
        } else {
            val ext = (files.firstOrNull()?.name?.substringAfterLast('.', "") ?: "").uppercase().take(5).ifEmpty { "FILE" }
            fill(blue, RectF(cx - 150f, cy - 190f, cx + 150f, cy + 190f), 36f)
            p.typeface = bold; p.textSize = 80f; p.color = white; p.textAlign = Paint.Align.CENTER
            cv.drawText(ext, cx, cy + 28f, p)
        }

        line(if (n == 1) files[0].name else "$n files", if (list) 850f else 950f, 48f, ink, true)
        line(size(files.sumOf { it.size }), if (list) 896f else 996f, 34f, muted)
        if (list) {
            val rows = if (n > 3) 2 else n
            for (i in 0 until rows) line(files[i].name + "   " + size(files[i].size), 960f + i * 52f, 30f, ink2)
            if (n > 3) line("and ${n - 2} more", 1070f, 30f, muted)
        }

        // QR code on a white tile (scans in light and dark), with the words next to it
        try {
            val qr = LogoQr(c).encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, 380, 380)
            fill(pick(0x1F0E1120, 0x33FFFFFF), RectF(98f, 1188f, 522f, 1612f), 38f)
            fill(white, RectF(100f, 1190f, 520f, 1610f), 36f)
            cv.drawBitmap(qr, 120f, 1210f, p)
        } catch (e: Throwable) { }
        line("Scan the QR code", 1322f, 42f, ink, true, 440f, 790f)
        line(if (locked) "then enter the password" else "or open the link below", 1372f, 32f, muted, false, 440f, 790f)
        line(if (link.startsWith("http://", true)) "Same Wi-Fi only" else "Works in any browser", 1434f, 30f, ink2, false, 440f, 790f)

        // the link itself, attached under the card
        fill(ink, RectF(112f, 1670f, 968f, 1770f), 50f)
        line(link.substringAfter("://"), 1722f, 30f, pick(0xFFFFFFFF, 0xFF09090B), true, 800f)
        line("Shared with MOVE IT", 1852f, 28f, muted)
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
