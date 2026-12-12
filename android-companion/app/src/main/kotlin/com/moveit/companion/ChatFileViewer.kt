package com.moveit.companion

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.graphics.drawable.AnimatedImageDrawable
import android.graphics.drawable.Drawable
import android.os.Build
import android.view.Gravity
import android.view.GestureDetector
import android.view.MotionEvent
import android.view.ScaleGestureDetector
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import java.io.File

/** Phase 4a: a picture of a chat opens full screen (pinch or double tap to zoom, one tap hides the bar); the thumbnails in the bubbles come from [decode]. */
internal object ChatFileViewer {
    /** a picture from [f], scaled down so that neither side is more than [maxSide] pixels (the memory stays small), turned the way the camera held it */
    fun decode(f: File, maxSide: Int): Bitmap? = try {
        val o = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(f.path, o)
        if (o.outWidth <= 0 || o.outHeight <= 0) null
        else {
            var s = 1
            while (o.outWidth / (s * 2) >= maxSide || o.outHeight / (s * 2) >= maxSide) s *= 2
            val bmp = BitmapFactory.decodeFile(f.path, BitmapFactory.Options().apply { inSampleSize = s })
            if (bmp == null) null else turned(bmp, f)
        }
    } catch (e: Throwable) { null }

    private fun turned(b: Bitmap, f: File): Bitmap {
        val turn = try {
            when (android.media.ExifInterface(f.path).getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION, 1)) {
                3 -> 180f; 6 -> 90f; 8 -> 270f; else -> 0f
            }
        } catch (e: Exception) { 0f }
        if (turn == 0f) return b
        val m = Matrix().apply { postRotate(turn) }
        return try { Bitmap.createBitmap(b, 0, 0, b.width, b.height, m, true).also { if (it !== b) b.recycle() } } catch (e: Throwable) { b }
    }

    /** [onSave] is null for a picture the user sent himself (nothing to save) */
    fun show(a: MainActivity, file: File, title: String, onSave: (() -> Unit)?) {
        val dm = a.resources.displayMetrics
        val side = maxOf(dm.widthPixels, dm.heightPixels).coerceAtMost(2400)
        Thread {
            var bmp: Bitmap? = null
            var anim: Drawable? = null
            try {
                if (file.extension.equals("gif", true) && file.length() < 25_000_000 && Build.VERSION.SDK_INT >= 28) {
                    anim = android.graphics.ImageDecoder.decodeDrawable(android.graphics.ImageDecoder.createSource(file))
                } else bmp = decode(file, side)
            } catch (e: Throwable) { bmp = null; anim = null }
            a.runOnUiThread {
                if (bmp == null && anim == null) ChatMessageKit.toast(a, "This picture could not be shown.")
                else open(a, bmp, anim, title, onSave)
            }
        }.start()
    }

    private fun open(a: MainActivity, bmp: Bitmap?, anim: Drawable?, title: String, onSave: (() -> Unit)?) {
        val dlg = android.app.Dialog(a, android.R.style.Theme_Black_NoTitleBar_Fullscreen)
        val root = FrameLayout(a).apply { setBackgroundColor(0xFF000000.toInt()) }
        val img = ImageView(a).apply {
            scaleType = ImageView.ScaleType.FIT_CENTER
            if (anim != null) setImageDrawable(anim) else setImageBitmap(bmp)
            contentDescription = "Picture $title"
        }
        root.addView(img, FrameLayout.LayoutParams(-1, -1))

        fun round(kind: String, desc: String, tap: () -> Unit): View = FrameLayout(a).apply {
            contentDescription = desc; isClickable = true; setOnClickListener { tap() }
            addView(GlyphIcon(a, kind).apply { tint = -1; importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO }, FrameLayout.LayoutParams(a.dp(24), a.dp(24), Gravity.CENTER))
        }
        val bar = LinearLayout(a).apply {
            orientation = LinearLayout.HORIZONTAL; gravity = Gravity.CENTER_VERTICAL
            setPadding(a.dp(8), a.dp(28), a.dp(8), a.dp(8))
            setBackgroundColor(0x66000000)
            addView(round("close", "Close") { dlg.dismiss() }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
            addView(a.label(title, 15f, -1).apply { maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.MIDDLE }, LinearLayout.LayoutParams(0, -2, 1f))
            if (onSave != null) addView(round("download", "Save a copy") { onSave() }, LinearLayout.LayoutParams(a.dp(48), a.dp(48)))
        }
        root.addView(bar, FrameLayout.LayoutParams(-1, -2, Gravity.TOP))

        var scale = 1f; var tx = 0f; var ty = 0f; var lx = 0f; var ly = 0f
        fun update() {
            if (scale <= 1f) { scale = 1f; tx = 0f; ty = 0f }
            img.scaleX = scale; img.scaleY = scale; img.translationX = tx; img.translationY = ty
        }
        val pinch = ScaleGestureDetector(a, object : ScaleGestureDetector.SimpleOnScaleGestureListener() {
            override fun onScale(d: ScaleGestureDetector): Boolean { scale = (scale * d.scaleFactor).coerceIn(1f, 6f); update(); return true }
        })
        val taps = GestureDetector(a, object : GestureDetector.SimpleOnGestureListener() {
            override fun onDoubleTap(e: MotionEvent): Boolean { scale = if (scale > 1f) 1f else 2.5f; tx = 0f; ty = 0f; update(); return true }
            override fun onSingleTapConfirmed(e: MotionEvent): Boolean { bar.visibility = if (bar.visibility == View.VISIBLE) View.GONE else View.VISIBLE; return true }
        })
        img.setOnTouchListener { _, e ->
            pinch.onTouchEvent(e); taps.onTouchEvent(e)
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN, MotionEvent.ACTION_POINTER_UP -> { lx = e.rawX; ly = e.rawY }
                MotionEvent.ACTION_MOVE -> if (scale > 1f && e.pointerCount == 1 && !pinch.isInProgress) { tx += e.rawX - lx; ty += e.rawY - ly; lx = e.rawX; ly = e.rawY; update() }
            }
            true
        }
        dlg.setContentView(root)
        dlg.setOnDismissListener {
            if (Build.VERSION.SDK_INT >= 28 && anim is AnimatedImageDrawable) anim.stop()
            img.setImageDrawable(null); bmp?.recycle()
        }
        dlg.show()
        if (Build.VERSION.SDK_INT >= 28 && anim is AnimatedImageDrawable) anim.start()
    }
}
