package com.moveit.companion

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import com.google.zxing.BarcodeFormat
import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel
import com.journeyapps.barcodescanner.BarcodeEncoder

/** A QR code with the Move It logo in the middle. Highest error correction, so the covered part can still be read. */
internal class LogoQr(private val c: Context) {
    fun encodeBitmap(text: String, format: BarcodeFormat, w: Int, h: Int): Bitmap {
        val qr = BarcodeEncoder().encodeBitmap(text, format, w, h, mapOf(EncodeHintType.ERROR_CORRECTION to ErrorCorrectionLevel.H))
        val out = qr.copy(Bitmap.Config.ARGB_8888, true)
        val logo = BitmapFactory.decodeResource(c.resources, R.drawable.ic_launcher) ?: return out
        val g = Canvas(out); val p = Paint(Paint.ANTI_ALIAS_FLAG or Paint.FILTER_BITMAP_FLAG)
        val side = minOf(out.width, out.height) * 0.19f
        val x = out.width / 2f; val y = out.height / 2f
        val pad = side * 0.6f
        p.color = Color.WHITE
        g.drawRoundRect(RectF(x - pad, y - pad, x + pad, y + pad), pad * 0.3f, pad * 0.3f, p)
        g.drawBitmap(logo, null, RectF(x - side / 2, y - side / 2, x + side / 2, y + side / 2), p)
        return out
    }
}
