package com.moveit.companion

import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.net.Uri
import android.text.InputType
import android.util.Base64
import android.view.Gravity
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.Toast
import java.io.ByteArrayOutputStream

/**
 * Local Chat, your own profile (Phase 6b): Settings > Local Chat (Beta) > Your profile. A name and a small photo that every paired device shows for this device. They go out only
 * over the encrypted chat connection (ChatProfiles / the "prof" frame). The photo is cut to a square and made small (at most 40 KB) here, before it is saved or sent, and it can be removed.
 */
object ChatProfileUi {
    const val REQ_PHOTO = 4605
    private var draftName = ""   // what was typed when the picture chooser opened

    fun show(a: MainActivity, name: String? = null) {
        ChatProfiles.init(a)
        val o = ChatProfiles.own()
        val col = LinearLayout(a).apply { orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL; setPadding(a.dp(8), a.dp(4), a.dp(8), a.dp(4)) }
        col.addView(ChatInbox.avatar(a, o.name.ifEmpty { "This device" }, 88, own = true), a.lp(88, 88).also { it.gravity = Gravity.CENTER_HORIZONTAL })
        col.addView(a.label("Paired devices show this name and photo for this device. They are sent only over the encrypted chat connection, together with the kind of device (phone or tablet), so the other device shows the right icon. A nickname that someone sets for you on their device always wins there.", 13f, Theme.grey), a.lp(top = 10))
        val box: EditText = a.field(col, "Your name in chats", InputType.TYPE_CLASS_TEXT)
        box.setText(name ?: o.name)
        box.filters = arrayOf(android.text.InputFilter.LengthFilter(ChatProfiles.MAX_NAME))
        val holder = arrayOfNulls<ChatSheet.Dlg>(1)
        col.addView(a.ghostButton("Choose photo") {
            draftName = box.text.toString()
            holder[0]?.dismiss()
            try { a.startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("image/*"), REQ_PHOTO) }
            catch (e: Exception) { toast(a, "No app to choose a picture was found."); show(a, draftName) }
        })
        if (o.photo.isNotEmpty()) col.addView(a.ghostButton("Remove photo") { holder[0]?.dismiss(); save(a, box.text.toString(), "") })
        holder[0] = ChatSheet.Builder(a).setTitle("Your profile").setView(col)
            .setPositiveButton("Save") { _, _ -> save(a, box.text.toString(), null) }
            .setNegativeButton("Close", null).show()
    }

    /** photo: null = keep it, "" = remove it, else a small JPEG (base64). Saves the name too, then tells the connected devices. */
    private fun save(a: MainActivity, name: String, photo: String?) {
        try {
            ChatProfiles.setOwn(a, name, photo)
            ChatEngine.sendProfileToAll()
            toast(a, "Saved. Connected devices get it now; the others get it the next time they connect.")
        } catch (e: Exception) { toast(a, "Profile not saved: " + (e.message ?: "unknown error")) }
        show(a)
    }

    private fun toast(a: MainActivity, t: String) = Toast.makeText(a, t, Toast.LENGTH_LONG).show()

    fun onResult(a: MainActivity, rs: Int, data: Intent?) {
        val uri = if (rs == android.app.Activity.RESULT_OK) data?.data else null
        if (uri == null) { show(a, draftName); return }
        Thread({
            val jpeg = try { makeJpeg(a, uri) } catch (e: Exception) { null } catch (e: OutOfMemoryError) { null }
            a.runOnUiThread {
                if (jpeg == null) { toast(a, "This picture could not be read or made small enough. Try another one."); show(a, draftName) }
                else save(a, draftName, Base64.encodeToString(jpeg, Base64.NO_WRAP))
            }
        }, "moveit-profile-photo").start()
    }

    /** the middle square of the picture as a small JPEG (256, then smaller until it is at most 40 KB). null = it did not work. */
    private fun makeJpeg(a: MainActivity, uri: Uri): ByteArray? {
        val cr = a.contentResolver
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        cr.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while (minOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= 512) sample *= 2   // big pictures are read at about 512 px, not in full
        val src = cr.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample }) } ?: return null
        val orient = try { cr.openInputStream(uri)?.use { android.media.ExifInterface(it).getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION, 1) } ?: 1 } catch (e: Exception) { 1 }
        val turn = Matrix()
        when (orient) { 6 -> turn.postRotate(90f); 3 -> turn.postRotate(180f); 8 -> turn.postRotate(270f) }   // a photo taken sideways is turned upright
        val side = minOf(src.width, src.height)
        val square = Bitmap.createBitmap(src, (src.width - side) / 2, (src.height - side) / 2, side, side, turn, true)
        for ((size, quality) in listOf(256 to 85, 192 to 80, 128 to 75, 96 to 70)) {
            val out = ByteArrayOutputStream()
            Bitmap.createScaledBitmap(square, size, size, true).compress(Bitmap.CompressFormat.JPEG, quality, out)
            if (out.size() <= ChatProfiles.MAX_PHOTO) return out.toByteArray()
        }
        return null
    }
}
