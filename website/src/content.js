export const GH = "https://github.com/Aryangupta-builds/Move-it";
export const ISSUES = GH + "/issues";
export const EMAIL = "moveitwindows@gmail.com";

export const PRIVACY_NOTE = "Phone to Phone, PC to Phone and laptop to laptop transfers are encrypted, and Phone to Phone and PC to Phone show a 4-digit code on both screens to compare. Phone to PC is encrypted too when the phone and the laptop both run the latest Move It: the file contents and the list of what you send are protected. File names, the pairing code and progress texts still travel unprotected on your local network, so use your own home or hotspot network. If the laptop has an older Move It, the app tells you that files go without encryption.";
export const SAMSUNG_NOTE = "If Auto Blocker stops the install, open Settings &rarr; Security and privacy &rarr; Auto Blocker and switch it off for now. The app is not on the Play Store, so Android asks these extra questions. That is normal.";

export const HERO={eyebrow:"Windows · Android · No account",title:["Move your data.","Your way."],lead:"Transfer files and migrate supported data between Windows PCs and Android devices. Direct connections, no cloud account required.",req:"Windows 10/11 · Android 7+",routes:["Direct over your network","Encrypted transfers","No account needed","Free and open source"]};
export const STORY={title:"Built from a simple problem.",p:["I wanted an easier way to move everything from my old laptop to a new one. When I couldn't find a solution that suited my needs, I decided to build one.","That small idea became Move It, built through learning, experimentation, AI-assisted development and plenty of debugging."],by:"Aryan Gupta, developer"};
export const FEATURES={title:"One app for the whole move.",groups:[
["Link","File transfer & migration","Move files and supported data between Windows and Android.",["PC, phone and tablet, in all four directions","Pick files and folders","Contacts, calendar and other supported data","Wi-Fi or USB tethering","Progress, verification and resume","Existing files are not overwritten"]],
["Disk","Storage & management","Keep a PC tidy.",["Storage Manager","Junk and duplicate scanning","Folder organization (optional background sorting)","Folder sync"]],
["Refresh","Backup & updates","Look after what you moved.",["Backup to an external drive","Scheduled transfers","App updates, with your confirmation","Driver update help through Windows Update"]]]};
export const HOW={title:"Three steps.",steps:[["Connect","Pair your devices with a supported connection."],["Select","Choose the files and data to move."],["Transfer","Start, and follow the progress."]]};
export const CTA={title:"Ready to move?",body:"Move files and supported data between your devices. Free, with no account required."};
export const FOOT={tag:"Your Data. Your Devices. Your Control."};
export const FAQ_GROUPS=[
{name:'Compatibility',items:[
{q:'Which devices and directions work?',a:'<p>Windows 10 or 11 and Android 7 or newer: PC to PC, phone to PC, PC to phone and phone to phone. Install Move It on both devices.</p>'},
{q:'Is there an iPhone app?',a:'<p>No. An iPhone can still send files to a PC or phone running Move It by scanning its QR code.</p>'}]},
{name:'Connections & Transfers',items:[
{q:'Do I need internet, an account or a cable?',a:'<p>No account. Local transfers work over the same Wi-Fi or hotspot, or USB tethering. Android 10+ phones can also try Wi-Fi Direct. Share by link uses the internet.</p>'},
{q:'Will it overwrite my files?',a:'<p>Originals are not deleted or changed, and existing destination files are not overwritten. Keep a backup of anything important.</p>'}]},
{name:"Privacy & Security",items:[{q:"What can the app see, and is it encrypted?",a:"<table class=\"perms\">\n<tr><td>Photos, videos, audio</td><td>To copy the files you choose.</td></tr>\n<tr><td>All files access</td><td>Only for moving everything to a new phone, so files keep their folders.</td></tr>\n<tr><td>Contacts, call history, calendar</td><td>Only when you pick them for a phone to phone move.</td></tr>\n<tr><td>Installed apps</td><td>Names, and the app files only when you move apps to a new phone.</td></tr>\n<tr><td>Text messages</td><td>Only for Save a copy of text messages and Put text messages back in Settings. Optional.</td></tr>\n<tr><td>Wi-Fi and wake lock</td><td>Keeps Wi-Fi fast and the phone awake during a transfer.</td></tr>\n</table>\n<p><span class=\"good\">Never:</span> passwords, sign-ins, Wi-Fi passwords or other apps' data. Text messages are only read when you tap Save a copy of text messages in Settings, and that copy is a file on your own phone. To put messages back, Move It is the default SMS app only while it adds them, then you choose your normal SMS app again (picture messages are not restored). Nothing is sent until you start a transfer.</p>\n<p>" + PRIVACY_NOTE + "</p>"}]},
{name:"Installation & Troubleshooting",items:[
{q:'Why does Chrome or Play Protect warn me?',a:'<p>Android warns about apps installed from outside the Play Store. Download only from this page and compare the fingerprint below.</p>'},
{q:"Android blocks the install",a:"<p>"+SAMSUNG_NOTE+"</p>"},
{q:'How do I verify the file?',a:'<p>Compare the SHA-256 of the Android file with this value. If it differs, do not install it.</p><p><code data-sha>{{SHA}}</code></p>'},
{q:'Devices cannot find each other',a:'<p>Use the same Wi-Fi or hotspot, allow Move It in Windows Firewall and keep the Receive screen open. Or use the QR code or type the address.</p>'},
{q:"How do I report a bug?",a:"<p>Open an issue on <a href=\""+ISSUES+"\">GitHub</a>. Move It is built by one developer with AI assistance, so bugs are possible.</p>"}]}];
