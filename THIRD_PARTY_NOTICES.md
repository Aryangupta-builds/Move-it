# Third-party notices

Move It uses the components below. Each remains under its own license and belongs to its authors.

| Component | Used in | License | Source and full license text |
|---|---|---|---|
| Windows App SDK | Windows app | Microsoft Software License Terms | https://github.com/microsoft/WindowsAppSDK |
| QRCoder 1.6.0 | Windows app | MIT | https://github.com/codebude/QRCoder |
| cloudflared 2026.10.7 | Windows public share link | Apache 2.0 | https://github.com/cloudflare/cloudflared |
| ZXing Android Embedded 4.3.0 | Android app | Apache 2.0 | https://github.com/journeyapps/zxing-android-embedded |
| ZXing | Android app | Apache 2.0 | https://github.com/zxing/zxing |
| JSch (mwiede fork) 0.2.20 | Android app | BSD-style and ISC | https://github.com/mwiede/jsch |
| Kotlin standard library | Android app | Apache 2.0 | https://github.com/JetBrains/kotlin |
| KicomAV 0.41 (detection ideas for the safety check) | Windows app, Android app | MIT | https://github.com/hanul93/kicomav |
| React and React DOM 18.3.1 | Website | MIT | https://github.com/facebook/react |
| Geist and Geist Mono fonts | Website | SIL Open Font License 1.1 | https://github.com/vercel/geist-font |

## cloudflared (optional, Android)

Copyright (c) Cloudflare, Inc. Apache License 2.0. https://github.com/cloudflare/cloudflared
Shipped only when libcloudflared.so is built into the APK.

## KicomAV (virus check)

The safety check before sending (src/Security/MalwareGate.cs and the Android MalwareGate.kt) re-implements some detection ideas of KicomAV in C# and Kotlin.

MIT License

Copyright (c) 2025 Kei Choi (hanul93@gmail.com)

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
