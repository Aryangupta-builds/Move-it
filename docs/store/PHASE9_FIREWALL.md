# Phase 9: firewall (Store edition): both halves done

## First half (done): read the firewall, know which rules are Move It's
| Part | How | Needs |
|---|---|---|
| Firewall state per profile and Move It's own rules | `src/Network/FirewallInfo.cs` (`FirewallReader`): Windows' firewall COM interface `HNetCfg.FwPolicy2`, read only. No netsh, no external program | nothing |
| Which rules are Move It's | `FirewallPlan.IsOwned`: group "Move It", or the old name "MoveIt" AND a program called MoveIt.exe. A similar name alone (MOVEit Transfer) is never taken | |
| Where Move It stands | `FirewallPlan.Status`: allowed / old rule / switched off / blocked / no rule / firewall off / unknown. Judged against the running program path: after a Store update the package folder changes, so a rule for the earlier folder is reported as "old rule", not as "allowed". A block rule wins over an allow rule, like in Windows | |
| "Not working? Check why" | `NetDiag.Firewall()` now uses the reader instead of starting netsh. Same plain words, plus the old-rule, switched-off and blocked cases | |

This half changes nothing in the firewall.

## Second half (done): add and remove Move It's rule
| Part | How | Needs |
|---|---|---|
| Plan (what would change) | `FirewallChange.PlanAllow` (pure): nothing to do, without any administrator question, when Move It is already allowed, or the firewall is off. Otherwise: remove Move It's earlier rules (also old ones for an earlier package folder and ones open to every address), add one narrow rule | |
| The rule | `FirewallChange.AddScript`: `New-NetFirewallRule`, name "Move It (local network)", group "Move It", inbound, allow, this program (`MoveIt.exe`, absolute local path), profile private (private + public only when the person ticks it), remote address `LocalSubnet`. Never `Any`, never block, never changes the firewall switch or other rules | preview, one Windows administrator question |
| Removal | `FirewallChange.RemoveScript` / `RemoveBlock`: only names that Move It read and recognised as its own (`IsOwned`), and the script checks again before every removal (group "Move It", or old name "MoveIt" AND program MoveIt.exe) | same |
| Result | `FirewallRunner` reads the firewall back. "Done" only when the rule shows and nothing open to everyone is left. Cancel, "Windows did not finish" (the firewall may be partly changed: the page says so) and "does not show the result" are different sentences | |
| One flow for every button | `FirewallAllowFlow` (`FirewallUi.cs`): first-run step, cable screen, share link card, and the new tool page "Windows Firewall" (More features > Connection, also in the command palette). The old three `netsh` calls are gone | |
| Store gate | `RestartAsAdmin` is empty: no more "close Move It and run as administrator" | |

Changes of behaviour (on purpose): the first-run button used to add a rule for private AND public networks with any remote address. Now it is local subnet only, and public needs a tick. The Setup installer (`installer.iss`) still adds its own rule with `netsh`; that is the Direct edition's installer and is not part of the Store package.

## Honest status
- Not compiled or run: no Windows/.NET machine was available. Build and `MoveIt.exe --selftest` first (new check: "Firewall (Phase 9)"). `python -m unittest tools/test_store_features.py` passes.
- The COM read uses late binding (`dynamic`, as `DiskInventory.cs` and `DriverWuaNative.cs` already do). If Windows refuses it in the packaged app, `Read` returns "could not read" and the page says so; it never claims "no rule" in that case.
- Whether a third-party firewall product is active is not detected; the page speaks only about Windows Firewall.
- A rule is made for the program path of the running copy. After a Store update the path changes; the tool then shows "old rule" and "Allow Move It" replaces it. Whether Windows Firewall applies a program-path rule to a packaged full-trust app exactly like to a normal program was not verified here; check it on your devices.
- Store policy: 10.2.8 (supported methods, user consent). Starting an elevated PowerShell on a button press is not explicitly confirmed by a Microsoft document I found (same open point as Phases 7 and 8). If certification objects, set `FirewallRule` Store state to `NotSupported` in `StoreEdition.cs`.
- The page speaks only about Windows Firewall, not about a third-party firewall product.
