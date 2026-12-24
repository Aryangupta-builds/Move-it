# Phase 13 - Global link (internet sharing)

## What was found (repository audit)

| Part | Where | State |
| --- | --- | --- |
| Tunnel | `src/Network/QuickTunnel.cs` starts the bundled `Companion\cloudflared.exe` as `tunnel --no-autoupdate --protocol http2 --edge-ip-version 4 --url http://127.0.0.1:<port>` | Existing, kept |
| Server behind it | `src/LinkShare/LinkShare.cs`: listens on 127.0.0.1 only, 256-bit random token in the path, expiry timer, optional password, only the chosen files, rate limits, `Stop()` / `RenewLink()` | Existing, kept. Nothing else on the laptop is forwarded |
| Tunnel lost / reconnect | `src/LinkShare/GlobalShareUi.cs`: lost tunnel revokes the old link (new token), reconnect gives a new address | Existing, kept |
| Credentials | None in the code or the repository. Quick tunnels need no account | OK |
| Download of the program | CI only (`.github/workflows/build.yml`), fixed version + SHA-256 from `tools/cloudflared.pin`. Never at run time, never "latest" | Existing, kept |
| Pin | `tools/cloudflared.pin` is still `UNSET` | **Open: you must pin it (see below)** |

## What Phase 13 changed

1. **Capability follows reality.** `StoreFeature.GlobalLink` stayed `Full`/`Full` in the table, but whether it can run depends on the shipped file. `GlobalLinkSupport.Check` now gives `Ready`, `NotInEdition`, `NotBundled`, `NotPinned` or `HashMismatch`; `QuickTunnel.Available` is true only for `Ready`; `QuickTunnel.UnavailableReason` gives the plain sentence. The share choice page, Explorer panel, receive page and tunnel-lost page show that sentence.
2. **Only the pinned file starts.** The SHA-256 in `tools/cloudflared.pin` is built into `MoveIt.dll` (assembly metadata `CloudflaredSha256`, `MoveIt.csproj`). The bundled file is hashed (cached by path, size and write time) and hashed again right before the process starts. Release builds refuse an unpinned file; debug builds may run a file a developer dropped in. The MSIX package is itself signed and read-only; this check protects the direct build, where the install folder can be writable.
3. **Wrong address filtered.** cloudflared mentions `api.trycloudflare.com` in its own error lines; that host can no longer be taken for the share address.
4. **No inherited tunnel secrets.** Any `TUNNEL_*` environment variable of the person (token, certificate) is removed before the tunnel starts.

## Verified against current documentation

- Cloudflare documents quick tunnels as **intended for testing and development only**, with **no uptime guarantee**, **200 in-flight requests** (more get HTTP 429) and **no Server-Sent Events**. Quick tunnels also do not work if a `config.yaml` exists in the person's `.cloudflared` folder. Source: developers.cloudflare.com, Quick Tunnels.
- A full-trust packaged desktop app (WinUI 3 in MSIX) runs at medium integrity and declares `runFullTrust`; outbound internet needs `internetClient`. cloudflared only connects outward and the share server listens on loopback, so no inbound capability is needed. Source: learn.microsoft.com, App capability declarations.
- Microsoft Store policy 10.1 requires an accurate description of the product's features and says a product that uses a third-party service must be specifically permitted to do so under that service's terms.

## Limits you should know (not solved by code)

- **Store review risk is real and not removed.** Cloudflare's own documentation calls quick tunnels a testing service. Whether using it in a shipped product satisfies policy 10.1 (third-party service terms) is not something this repository can prove. Read Cloudflare's current terms before submitting. If it is a problem, set `[StoreFeature.GlobalLink]` to `(Full, NotSupported)` in `StoreEdition.cs`; the screens then explain themselves and Share locally keeps working. The better long-term alternative is a Move It relay (the repository already has `tools/relay/`) or a Cloudflare named tunnel under a Move It account; both are architecture changes and were not started here.
- Cloudflare terminates the https connection, so it can see the traffic. The password and the long token protect the link, not the path through Cloudflare. The screens already say this (`GlobalHonestNote`).
- The pre-existing `config.yaml` limitation above is documented, not worked around.
- The file hash is computed on the first screen that asks (about a 40 MB file, once per change).

## What you must do

Pin cloudflared once, in one commit, as `tools/cloudflared.pin` explains: choose a release on the official cloudflared releases page, hash `cloudflared-windows-amd64.exe` yourself, compare it with the digest GitHub shows, then set `CLOUDFLARED_VERSION` and `CLOUDFLARED_WINDOWS_AMD64_SHA256` (and `CLOUDFLARED_ANDROID_COMMIT` for the phone) and update `THIRD_PARTY_NOTICES.md`. Until then a tagged release fails in CI by design and ordinary builds ship without Share globally (the buttons are off and say why).

## Not compiled

This environment has no .NET / Windows SDK. The C# and the MSBuild property were written by reading the existing code and were not built. `tools/test_store_features.py` has a new static check, and `SelfTestStore.cs` has new pure checks for the decision table.
