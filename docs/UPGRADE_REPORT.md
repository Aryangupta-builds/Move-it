# Upgrade report: menus, accessibility, status

Date: 2026-12-24. Made by reading the code. Nothing here was compiled or run.

## Menu inventory (Windows)

| File | Method | Where | Type | Shared style | Works |
|---|---|---|---|---|---|
| src/App/MainWindow.xaml.cs | ShowInfoMenu | line 789 | MiMenu | MiMenu + App.xaml glass | Not run |
| src/App/SearchActions.cs | SearchInline | line 50 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/SettingsNav.cs | MakeSettingCard | line 274 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Backup/DriveBackupUi.cs | DriveBackup_Click | line 98 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Cleanup/FolderToolsUi.cs | FolderTools_Click | line 31 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Cleanup/FolderToolsUi.cs | FolderTools_Click | line 36 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Cleanup/StorageManagerUi.cs | SmMore | line 106 | MiMenu | MiMenu + App.xaml glass | Not run |
| src/Cleanup/StorageManagerUi.cs | StorageManager_Click | line 437 | MiMenu | MiMenu + App.xaml glass | Not run |
| src/Controls/DeviceRadar.cs | ShowOverflow | line 133 | MiMenu | MiMenu + App.xaml glass | Not run |
| src/Disk/DiskToolUi.cs | DiskShrinkFlow | line 142 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Disk/DiskToolUi.cs | DiskNewDriveFlow | line 177 | ComboBox | App.xaml glass ComboBox | Not run |
| src/LinkShare/ShareDashboard.cs | ShareFillNetworks | line 142 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Migration/PlacementUi.cs | PlacementFlow | line 62 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Sync/SyncDash.cs | SyncDash_Click | line 153 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Sync/SyncNetUi.cs | SyncRemote_Click | line 30 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Transfer/FileBrowserUi.cs | folders | line 153 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Transfer/FileBrowserUi.cs | folders | line 157 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Transfer/ReportViewer.cs | ShowReportViewer | line 45 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Updates/AutoUpdates.cs | AutoUpdatesOpen | line 297 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Updates/AutoUpdates.cs | AutoUpdatesOpen | line 319 | ComboBox | App.xaml glass ComboBox | Not run |
| src/Updates/DriverUpdatesUi.cs | DriverUpdatesOpen | line 424 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/MainWindow.xaml | (XAML) | line 708 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/MainWindow.xaml | (XAML) | line 834 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/MainWindow.xaml | (XAML) | line 905 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/MainWindow.xaml | (XAML) | line 951 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/MainWindow.xaml | (XAML) | line 975 | ComboBox | App.xaml glass ComboBox | Not run |
| src/App/MainWindow.xaml | (XAML) | line 990 | ComboBox | App.xaml glass ComboBox | Not run |

Search covers MiMenu and ComboBox created in code or XAML. Windows built-in menus (for example the text box right-click menu) and the tray menu are not audited.

## Menu inventory (Android)

| File | Menu | Style |
|---|---|---|
| DeviceRadarView.kt | Nearby devices list | ChatSheet (shared dialog) |
| MainActivity.kt | Which laptop? list | ChatSheet (shared dialog) |

## Accessibility and themes (static check only)

- Windows XAML: the check found no icon-only button without a screen reader name. Two matches were resource blocks, not buttons. Buttons created in C# were not checked.
- Menu and drop-down colours are defined for dark, light and high contrast in App.xaml.
- MainWindow.xaml has fixed colours (mostly white text and coloured icon tiles). They need a visual check in light and high contrast.
- Keyboard use, screen reader output, contrast ratios and Android TalkBack: not tested.

## Status

- In code, not tested: Smart Search, unified menus, More Tools categories.
- Removed: chat on Windows, Android and website.
- Pending: Windows and Android builds, manual tests.
