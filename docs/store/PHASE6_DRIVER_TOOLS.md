# Phase 6: Driver tools in the Store edition

Status: **written, not compiled, not run.** The authoring environment has no Windows / WinUI toolchain. Build the Store edition and run `MoveIt.exe --selftest` (new check: "Driver inventory (Store)") before relying on this.

## What the Store edition does now

| Capability | Direct build | Store edition | How (Store) | Admin needed |
|---|---|---|---|---|
| Hardware and driver inventory (name, maker, class, version, date, provider, hardware ids, Device Manager problem) | PowerShell (unchanged) | **Full** | `DriverInventory.Read`: SetupAPI (`setupapi.dll`) read only | No |
| PC maker and model | PowerShell (unchanged) | **Full** | registry `HKLM\HARDWARE\DESCRIPTION\System\BIOS`, read only | No |
| Driver update discovery | PowerShell + WUA | **Full** | `DriverWuaNative`: Windows Update Agent COM (`IUpdateSearcher.Search`), search only | No |
| "Drivers are hidden by Windows" rule (Group Policy / SearchOrderConfig) | PowerShell | **Full** | `DriverPolicy.UpdatesDisabledNative`: registry read | No |
| Installed version next to the offered one | yes | **Full** | matched by hardware id | No |
| Official maker page / Windows Update link per device | yes | **Full** | `DriverDevices.SourceFor`; `ms-settings:windowsupdate-optionalupdates` | No |
| Graphics card detection | PowerShell (PCI ids) | **Full** | same PCI vendor ids, from the native list (`GearScan.GpusFromInventory`) | No |
| Driver install through Windows Update | yes (UAC) | **Not supported** | the main button becomes "Open Windows Update" | n/a |
| Maker app install through winget (NVIDIA / Intel / ...) | yes | **Not supported** | the card opens the maker's official page | n/a |
| Old driver copy cleanup (pnputil) | yes (UAC) | **Not supported** | row is shown disabled with the reason | n/a |
| Keep maker apps updated in the background | yes | **Not supported** | switch hidden | n/a |

Gating lives in `StoreEdition.cs`: `DriverScan` is `Full` in both editions; `DriverInstall` stays `NotSupported` in the Store edition. Every install-side control in `DriverUpdatesUi.cs` reads `canInstall = StoreEdition.Allows(StoreFeature.DriverInstall)`.

## Why install stays out (verified against Microsoft documentation)

- **Windows Update Agent permissions.** Microsoft's "Securing Interfaces, Methods, and Properties in the WUA API": `IUpdateSearcher` and `IUpdateSession` are open to the Administrator, Power User and User groups; downloading needs Administrator or Power User; installing needs Administrator. Looking therefore works for a normal user; installing would need elevation.
- **No elevation from the Store edition.** The existing rule stays: the Store edition never asks for administrator permission by itself (`StoreFeature.BulkElevation`). A privileged helper would need its own justification (master prompt section 16) and is not introduced here.
- **Store policy 10.2.3** (Microsoft Store Policies): a product must not offer to install secondary software that is not developed by the publisher and does not enhance the product. Installing NVIDIA / Intel / Logitech apps through winget is that. Opening the maker's official page is a link, not an install.
- **Store policy 10.2.4**: dependence on non-Microsoft drivers or NT services needs an exception. Move It ships no driver and installs none.

Not verified: how certification reviewers treat a read-only driver checker. Nothing in the policy text found prohibits reading the device list or searching Windows Update; this is an inference, not a certification result.

## Safety rules kept

- Nothing is downloaded or installed by Move It in the Store edition. `CreateUpdateDownloader` and `CreateUpdateInstaller` are never called there.
- "Update available" is only shown when Windows Update itself offers a driver for the same hardware id. "Old driver" is a plain date rule (older than 3 years) and says so; it is not called an update.
- A version that is not plain dotted numbers is never called older or newer (`DriverFacts.CompareVersions`).
- No PowerShell, `pnputil` or other program is started by the Store-edition driver reading path.
- Ignoring an update in the Store edition only changes Move It's own list; Windows Update is not changed.

## Known limits

- The Windows Update search is one blocking COM call. Cancel and the 4-minute time-out stop the wait, not the call itself; the call ends on its own thread.
- Accessory brands (Logitech, Razer, ...) are found in the direct build by USB vendor id through PowerShell. The Store edition does not run that scan, so the person picks the brand in the list; graphics cards are detected automatically.
- `Win32_PnPSignedDriver` (direct build) lists only devices with a signed driver. The native list shows every present device with a driver version, plus devices that report a problem.

## Files

New: `src/Updates/DriverInventory.cs`, `src/Updates/DriverWuaNative.cs`, `src/App/SelfTestDriverInventory.cs`.
Changed: `StoreEdition.cs`, `Drivers.cs`, `DriverDevices.cs`, `DriverPolicy.cs`, `DriverSetup.cs`, `DriverUpdatesUi.cs`, `UtilitiesUi.cs`, `CommandPalette.cs`, `AppsRestoreUi.cs`, `SelfTest.cs`, `SelfTestStore.cs`.
