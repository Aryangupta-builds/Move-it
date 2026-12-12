package com.moveit.companion

import org.json.JSONArray
import org.json.JSONObject
import java.io.InputStream
import java.net.ServerSocket
import java.net.Socket
import java.security.SecureRandom
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

/**
 * Web Chat: this phone serves one small chat page to browsers on the same network. Messages live in memory only, every one disappears
 * after [LIFE_MS], and everything is gone when the chat is stopped. Only who has the link (a random token) gets in.
 * It is plain HTTP: someone able to watch this Wi-Fi could read it. It is separate from the paired, encrypted Local Chat.
 */
object WebChat {
    const val LIFE_MS = 5 * 60_000L
    class Msg(val n: Long, val from: String, val text: String, val at: Long)

    private val msgs = ArrayList<Msg>()
    private var next = 1L
    private var server: ServerSocket? = null
    private var token = ""

    @Synchronized fun live(): List<Msg> { val now = System.currentTimeMillis(); msgs.removeAll { now - it.at >= LIFE_MS }; return ArrayList(msgs) }

    @Synchronized fun add(from: String, text: String) {
        val t = text.trim().take(2000)
        if (t.isEmpty() || server == null) return
        msgs.add(Msg(next++, from.trim().take(30).ifEmpty { "Guest" }, t, System.currentTimeMillis()))
        while (msgs.size > 200) msgs.removeAt(0)
    }

    /** the link to open, or null when this phone is on no network */
    @Synchronized fun start(): String? {
        val ip = P2p.localIps().firstOrNull() ?: return null
        val s = server ?: try {
            ServerSocket(0).also { ss ->
                server = ss
                token = ByteArray(12).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }
                Thread({ accept(ss) }, "moveit-webchat").start()
            }
        } catch (e: Exception) { return null }
        return "http://$ip:${s.localPort}/$token"
    }

    @Synchronized fun stop() { try { server?.close() } catch (e: Exception) { }; server = null; token = ""; msgs.clear() }

    private fun accept(ss: ServerSocket) {
        val pool = ThreadPoolExecutor(8, 8, 10, TimeUnit.SECONDS, ArrayBlockingQueue<Runnable>(32))
        while (!ss.isClosed) {
            val c = try { ss.accept() } catch (e: Exception) { break }
            val a = c.inetAddress
            if (!a.isSiteLocalAddress && !a.isLinkLocalAddress) { try { c.close() } catch (e: Exception) { }; continue }
            try { pool.execute { serve(c) } } catch (e: Exception) { try { c.close() } catch (x: Exception) { } }
        }
        pool.shutdownNow()
    }

    private fun line(i: InputStream): String {
        val b = java.io.ByteArrayOutputStream()
        while (true) {
            val x = i.read()
            if (x < 0 || x == '\n'.code) break
            if (b.size() > 4096) throw java.io.IOException("too long")
            b.write(x)
        }
        return b.toString("UTF-8").trim()
    }

    private fun serve(c: Socket) {
        try {
            c.use {
                c.soTimeout = 5000
                val i = c.getInputStream().buffered()
                val req = line(i).split(" ")
                var len = 0
                var headers = 0
                while (true) {
                    val h = line(i); if (h.isEmpty()) break
                    if (++headers > 60) return
                    if (h.startsWith("Content-Length:", true)) len = h.substringAfter(':').trim().toIntOrNull() ?: 0
                }
                val tok = token
                val path = req.getOrNull(1) ?: return
                if (tok.isEmpty() || !(path == "/$tok" || path.startsWith("/$tok/"))) return reply(c, "404 Not Found", "text/plain", "Not found")
                val rest = path.removePrefix("/$tok")
                if (req[0] == "POST" && rest == "/m") {
                    if (len !in 1..16_000) return reply(c, "413 Payload Too Large", "text/plain", "Too long")
                    val body = ByteArray(len); var got = 0
                    while (got < len) { val n = i.read(body, got, len - got); if (n < 0) return; got += n }
                    val o = JSONObject(String(body, Charsets.UTF_8))
                    add(o.optString("from"), o.optString("text"))
                    reply(c, "200 OK", "text/plain", "ok")
                } else if (rest == "/m") {
                    val now = System.currentTimeMillis()
                    val arr = JSONArray()
                    for (m in live()) arr.put(JSONObject().put("n", m.n).put("from", m.from).put("text", m.text).put("left", (LIFE_MS - (now - m.at)) / 1000))
                    reply(c, "200 OK", "application/json", arr.toString())
                } else if (rest.isEmpty()) reply(c, "200 OK", "text/html", PAGE)
                else reply(c, "404 Not Found", "text/plain", "Not found")
            }
        } catch (e: Exception) { }
    }

    private fun reply(c: Socket, status: String, type: String, body: String) {
        val b = body.toByteArray(Charsets.UTF_8)
        val o = c.getOutputStream()
        o.write(("HTTP/1.1 $status\r\nContent-Type: $type; charset=utf-8\r\nContent-Length: ${b.size}\r\nCache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n").toByteArray(Charsets.UTF_8))
        o.write(b); o.flush()
    }

    private val PAGE = """<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Move It Web Chat</title>
<style>:root{color-scheme:light dark;--bg:#f4f6fb;--card:#fff;--ink:#141a26;--mute:#697386;--acc:#2563eb}
@media(prefers-color-scheme:dark){:root{--bg:#0f131b;--card:#1b212c;--ink:#eef1f7;--mute:#9aa4b5}}
*{box-sizing:border-box}html,body{height:100%;margin:0}body{display:flex;flex-direction:column;background:var(--bg);color:var(--ink);font:16px system-ui,sans-serif;max-width:640px;margin:auto}
header,form{padding:12px}header small{display:block;color:var(--mute)}#list{flex:1;overflow:auto;padding:0 12px}
.m{background:var(--card);border-radius:14px;padding:8px 12px;margin:8px 40px 8px 0;white-space:pre-wrap;overflow-wrap:anywhere}.m small{display:block;color:var(--mute);font-size:12px}
form{display:flex;gap:8px}input{font:inherit;color:inherit;background:var(--card);border:1px solid #8884;border-radius:12px;padding:10px;min-width:0}#text{flex:1}
#name{margin:0 12px}button{font:inherit;border:0;border-radius:12px;background:var(--acc);color:#fff;padding:0 18px}</style></head><body>
<header><b>Move It Web Chat</b><small id="state">Messages disappear after 5 minutes. Nothing is saved.</small></header>
<input id="name" placeholder="Your name" maxlength="30" autocomplete="off"><div id="list"></div>
<form id="f" autocomplete="off"><input id="text" placeholder="Message" maxlength="2000"><button>Send</button></form>
<script>
var base=location.pathname.replace(/\/$/,'')+'/m',last='';
var list=document.getElementById('list'),state=document.getElementById('state'),text=document.getElementById('text');
function load(){return fetch(base,{cache:'no-store'}).then(function(r){return r.json()}).then(function(a){
 state.textContent='Messages disappear after 5 minutes. Nothing is saved.';
 var key=a.map(function(m){return m.n}).join();if(key===last)return;last=key;list.textContent='';
 a.forEach(function(m){var d=document.createElement('div'),s=document.createElement('small');d.className='m';s.textContent=m.from;d.appendChild(s);d.appendChild(document.createTextNode(m.text));list.appendChild(d)});
 list.scrollTop=list.scrollHeight}).catch(function(){list.textContent='';last='';state.textContent='The chat has ended or the phone is not reachable.'})}
function poll(){load().then(function(){setTimeout(poll,1500)})}
document.getElementById('f').onsubmit=function(e){e.preventDefault();var t=text.value;if(!t.trim())return;
 fetch(base,{method:'POST',body:JSON.stringify({from:document.getElementById('name').value,text:t})}).then(function(r){if(r.ok){text.value='';load()}})};
poll();
</script></body></html>"""
}

/** the phone's side: link and QR code, the messages, and a box to answer. Leaving the page ends the chat and erases it. */
internal class WebChatScreen(private val a: MainActivity) {
    fun show() {
        if (!ChatMode.enabled(a)) { a.showHome(); return }
        val link = WebChat.start()
        if (link == null) { android.widget.Toast.makeText(a, "Connect to Wi-Fi or start a hotspot first.", android.widget.Toast.LENGTH_LONG).show(); return }
        a.window.addFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)   // this phone is the server
        fun end() { WebChat.stop(); a.window.clearFlags(android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
        a.showPage("Web Chat", { end(); a.chooseChat() }) {
            val page = this
            addView(a.label("Open this link in a browser on the same Wi-Fi, or scan the code.", 14f, Theme.grey), a.lp(top = 8))
            addView(a.label(link, 15f, Theme.ink, true).apply { setTextIsSelectable(true) }, a.lp(top = 8))
            try {
                val px = a.dp(200)
                val img = android.widget.ImageView(a)
                img.setImageBitmap(com.journeyapps.barcodescanner.BarcodeEncoder().encodeBitmap(link, com.google.zxing.BarcodeFormat.QR_CODE, px, px))
                img.contentDescription = "QR code of the web chat link"
                addView(img, a.lp(w = 200, h = 200, top = 12).also { it.gravity = android.view.Gravity.CENTER_HORIZONTAL })
            } catch (e: Exception) { }
            addView(a.label("Messages disappear after 5 minutes and nothing is saved. Anyone with the link can read and write. The connection is not encrypted: use it only on a Wi-Fi you trust.", 12f, Theme.grey), a.lp(top = 8))
            val list = android.widget.LinearLayout(a).apply { orientation = android.widget.LinearLayout.VERTICAL }
            addView(list, a.lp(top = 12))
            val input = android.widget.EditText(a).apply { hint = "Message"; setTextColor(Theme.ink); setHintTextColor(Theme.hint) }
            addView(input, a.lp(top = 8))
            var drawn = ""
            fun draw() {
                val msgs = WebChat.live()
                val key = msgs.joinToString { it.n.toString() }
                if (key == drawn) return
                drawn = key; list.removeAllViews()
                for (m in msgs) list.addView(a.label(m.from + ": " + m.text, 15f, Theme.ink).apply { background = a.box(Theme.card, 12); setPadding(a.dp(12), a.dp(8), a.dp(12), a.dp(8)) }, a.lp(top = 6))
            }
            addView(a.primaryButton("Send") { WebChat.add("Phone", input.text.toString()); input.setText(""); draw() }, a.lp(top = 4))
            addView(a.dangerButton("Stop and erase") { end(); a.chooseChat() }, a.lp(top = 8))
            val tick = object : Runnable {
                override fun run() {
                    if (!page.isAttachedToWindow || !page.isShown) { end(); return }   // the person went somewhere else
                    draw(); page.postDelayed(this, 1000)
                }
            }
            page.postDelayed(tick, 1000)
        }
    }
}
