# Claude Launcher Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Một app Windows (WPF) liệt kê 4 profile Claude Desktop kèm email + % hạn mức tuần, mở/chuyển tới từng profile, và chạy đồng bộ phiên qua `sync-sessions.ps1` với giao diện trực quan.

**Architecture:** Hai project .NET: `ClaudeLauncher.Core` (thư viện thuần, không UI: profile, nhận diện tiến trình, giải mã token, gọi API hạn mức, chạy/parse script sync, cài đặt cửa sổ) có unit test xUnit; `ClaudeLauncher` (WPF exe) chỉ ghép Core với giao diện, khay hệ thống, thu phóng và DPI. Script PowerShell build/cài nằm cạnh.

**Tech Stack:** .NET 8 (`net8.0-windows`), WPF + WinForms `NotifyIcon`, xUnit, `System.Security.Cryptography.AesGcm` + `ProtectedData`, `System.Management` (WMI), PowerShell 5.1 cho build/cài.

**Spec:** `docs/superpowers/specs/2026-12-11-claude-launcher-design.md` (đọc kèm; mục số bên dưới trỏ vào spec).

## Global Constraints

- Không cần quyền admin ở bất kỳ bước nào (build, cài, chạy).
- Mở Claude chỉ qua alias `%LOCALAPPDATA%\Microsoft\WindowsApps\claude-desktop.exe --user-data-dir="<launchDir>"`; không bao giờ dùng đường dẫn `WindowsApps\Claude_<version>`.
- Token chỉ gửi tới `https://api.anthropic.com`; không ghi token ra đĩa, log hay cache; không làm mới token.
- Không sửa `scripts/Setup.ps1`, không sửa file của app Claude, không viết lại lõi sync.
- Chạy sync: `powershell.exe -NoProfile -File "<sync-sessions.ps1>" ...` (Windows PowerShell 5.1), **không** `-ExecutionPolicy Bypass`.
- Không bao giờ chạy `-Mode Apply` khi còn tiến trình Claude Desktop chính đang chạy.
- Lỗi đọc hạn mức không được chặn việc mở Claude hay sync (spec mục 4).
- Màu (spec 7.1, cập nhật 2026-12-11 theo Claude Desktop hiện tại, xám trung tính): dark bg `#191919`, surface/side `#1F1F1F`, card = bg with 1px border `#303030`, hover `#2A2A2A`, selected `#404040`, input `#303030`, text `#E8E8E8`, muted `#9C9C9C`, accent `#D97757`; light bg `#FFFFFF`, surface `#F7F7F7`, card = bg with 1px border `#E5E5E5`, hover `#F0F0F0`, selected `#E8E8E8`, text `#1F1F1F`, muted `#737373`, accent `#C96442`. Thanh hạn mức: < 50% xanh `#5A8A5E`, 50–85% nhấn, > 85% `#C08A2E`.
- Mức zoom: 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200 (%).
- File dữ liệu: `%LOCALAPPDATA%\ClaudeLauncher\{profiles.json, usage-cache.json, settings.json, launcher.log}`.
- Exe cài tại `%USERPROFILE%\ClaudeProfiles\bin\ClaudeLauncher.exe`; shortcut desktop **Claude Launcher** dùng `%USERPROFILE%\ClaudeProfiles\bin\claude.ico`.
- Commit theo CLAUDE.md (danh tính git cục bộ của repo).
- Chuỗi giao diện tiếng Việt như spec/mockup.
- **CẤM đóng/kill Claude đang chứa phiên agent (người dùng yêu cầu 2026-12-11).** Phiên Claude
  Code thực thi kế hoạch này chạy *bên trong* một bản Claude Desktop; thoát bản đó là sập cả
  phiên. Trước MỌI thao tác thoát/kill/Apply-sync khi kiểm tay, xác định profile được bảo vệ
  bằng cách đi ngược chuỗi tiến trình cha từ tiến trình shell hiện tại tới `claude.exe` có
  `--user-data-dir` (lệnh: lặp `Get-CimInstance Win32_Process -Filter "ProcessId=$PID"` →
  `ParentProcessId`). Ngày 2026-12-11 đó là `%APPDATA%\Acc4` (Claude 4), nhưng **phải dò lại
  mỗi lần**, không ghi cứng. Chỉ thử thoát trên profile khác profile được bảo vệ. Bước nào
  cần thoát **tất cả** Claude (Apply sync thật) thì agent **không tự làm**: chỉ chạy xem trước,
  rồi bàn giao danh sách kiểm cho người dùng tự chạy sau khi phiên agent kết thúc.

## Review Focus

1. **Claude 1 không có `%APPDATA%\Claude` trên đĩa** → phải đọc hạn mức từ `%LOCALAPPDATA%\Claude-Data\claude_*`; dòng Claude 1 vẫn có email và %. (Task 2 test `Resolve_DefaultProfile_FallsBackToClaudeData`.)
2. **Profile có nhiều tài khoản** (Claude 4 có 2) → chọn tài khoản `lastKnownAccountUuid`, không lấy tài khoản cũ hết hạn muộn hơn. (Task 4 test `Pick_PrefersLastKnownAccount`.)
3. **Script sync không tồn tại hoặc output không có dòng `=== PLAN`** → báo lỗi, **không** hiện "Đã khớp". (Task 6 test `ParsePlan_NoPlanLines_IsError`.)
4. **Thoát Claude thất bại / người dùng từ chối buộc thoát** → không chạy Apply. (Task 9 test `SyncFlow_ClaudeStillRunning_DoesNotApply`.)
5. **Vị trí cửa sổ đã lưu nằm ngoài mọi màn hình** (rút màn hình phụ, RDP đổi độ phân giải) → đưa về màn hình chính. (Task 7 test `EnsureOnScreen_OffscreenRect_MovedToPrimary`.)

---

## File Structure

```
launcher/
  ClaudeLauncher.sln
  Build-Launcher.ps1                 # dotnet test + publish -> dist\ClaudeLauncher.exe
  Install-Launcher.ps1               # copy exe to bin\, create "Claude Launcher" shortcut
  src/ClaudeLauncher.Core/
    ClaudeLauncher.Core.csproj
    Paths.cs                         # well-known paths (LocalAppData, alias, sync script...)
    Profiles/ProfileConfig.cs        # record + JSON store
    Profiles/ProfileImporter.cs      # parse --user-data-dir from .lnk args; desktop scan
    Profiles/DataDirResolver.cs      # launchDir -> dataDir (Claude-Data fallback)
    Processes/ClaudeProcessScanner.cs# which launchDirs are running (+ pids)
    Processes/ClaudeQuitter.cs       # graceful close, then force kill tree
    Usage/ChromiumDecryptor.cs       # DPAPI key + AES-GCM "v10" blob
    Usage/TokenCacheParser.cs        # pick token entry
    Usage/UsageClient.cs             # /api/oauth/usage + /api/oauth/profile, JSON parse
    Usage/UsageCache.cs              # cache without tokens
    Usage/UsageService.cs            # per-profile read: decrypt -> call -> cache/fallback
    Sync/SyncOutputParser.cs         # parse PLAN / APPLIED / INTEGRITY / Backups lines
    Sync/SyncRunner.cs               # run powershell, collect lines; last sync time
    Settings/WindowSettings.cs       # zoom/size/pos store, zoom steps, EnsureOnScreen
    Logging/Log.cs                   # append-only log, never tokens
  src/ClaudeLauncher/
    ClaudeLauncher.csproj, app.manifest (PerMonitorV2), App.xaml(.cs)
    Themes/Light.xaml, Themes/Dark.xaml, Themes/Shared.xaml
    MainWindow.xaml(.cs)             # layout B + sync bar
    ViewModels/MainViewModel.cs, ProfileRowViewModel.cs, SyncViewModel.cs
    Dialogs/SyncDialog.xaml(.cs)     # quit-all prompt, plan summary, result
    Tray/TrayIcon.cs
    SingleInstance.cs
    Assets/launcher.ico              # multi-size 16..256 (from bin\claude.ico)
  tests/ClaudeLauncher.Core.Tests/
    ClaudeLauncher.Core.Tests.csproj + one *Tests.cs per Core file above
```

---

### Task 1: Nhánh, khung solution, build script

**Files:**
- Create: `launcher/ClaudeLauncher.sln`, the three `.csproj`, `launcher/Build-Launcher.ps1`, `launcher/tests/ClaudeLauncher.Core.Tests/SmokeTests.cs`
- Modify: `.gitignore` (thêm `.superpowers/`, `launcher/**/bin/`, `launcher/**/obj/`)
- Add: spec + plan files từ checkout chính

**Interfaces:**
- Produces: projects `ClaudeLauncher.Core` (net8.0-windows, classlib, `UseWPF` true chỉ để có `System.Windows.Rect`/WindowsBase cho Task 7; package `System.Security.Cryptography.ProtectedData`, `System.Management`; không tạo UI), `ClaudeLauncher` (net8.0-windows, `UseWPF` + `UseWindowsForms` true, `OutputType WinExe`, `ApplicationManifest app.manifest`, `AssemblyName ClaudeLauncher`), test project referencing Core. `Build-Launcher.ps1` → `dist\ClaudeLauncher.exe`.

- [ ] **Step 1:** Tạo worktree không đụng thay đổi chưa commit của `feature/alias-shortcut`:
  `git -C E:\claude-desktop-clone fetch origin` rồi `git -C E:\claude-desktop-clone worktree add E:\claude-desktop-clone-launcher -b feature/claude-launcher origin/develop`. Mọi task sau làm trong `E:\claude-desktop-clone-launcher`.
- [ ] **Step 2:** Chép `docs/superpowers/specs/2026-12-11-claude-launcher-design.md` và `docs/superpowers/plans/2026-12-11-claude-launcher.md` từ `E:\claude-desktop-clone` sang worktree; sửa `.gitignore`.
- [ ] **Step 3:** `dotnet new sln/classlib/wpf/xunit` theo cây trên, target `net8.0-windows`; xoá file mẫu. `SmokeTests.Core_assembly_loads` assert `typeof(ClaudeLauncher.Core.Paths).Assembly` không null (thêm `public static class Paths {}` rỗng).
- [ ] **Step 4:** `Build-Launcher.ps1` (comment-based help): `dotnet test launcher\ClaudeLauncher.sln -c Release` rồi `dotnet publish launcher\src\ClaudeLauncher -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist`; dừng nếu test lỗi.
- [ ] **Step 5:** Run `powershell -NoProfile -File launcher\Build-Launcher.ps1`. Expected: test PASS, có `dist\ClaudeLauncher.exe`.
- [ ] **Step 6:** Commit `chore(launcher): scaffold solution, build script, design + plan`.

### Task 2: Profile — cấu hình, nhập từ shortcut, suy ra dataDir

**Files:** Create `Core/Paths.cs`, `Core/Profiles/{ProfileConfig,ProfileImporter,DataDirResolver}.cs`; Test `tests/.../ProfileTests.cs`

**Interfaces:**
- Produces:
  - `record ProfileConfig(string Name, string LaunchDir, string Color, string? DataDir = null)`
  - `static class ProfileStore { List<ProfileConfig> Load(string path); void Save(string path, IReadOnlyList<ProfileConfig> p); }` (JSON camelCase, file thiếu → list rỗng)
  - `static class ProfileImporter { string? ParseUserDataDir(string arguments); List<ProfileConfig> FromShortcuts(IEnumerable<(string Name, string Target, string Arguments)> lnks); List<ProfileConfig> ScanDesktop(string desktopDir); }` — chỉ nhận target kết thúc bằng `claude-desktop.exe` có `--user-data-dir`; tên lấy từ tên file bỏ `.lnk`; sắp theo tên; màu theo thứ tự từ bảng `#C96442,#6A8CAF,#7A9A6B,#9A7BB0` (lặp lại).
  - `static class DataDirResolver { string? Resolve(ProfileConfig p, string appData, string localAppData); }` — `p.DataDir` nếu có; launchDir có `config.json` và `Local State` → launchDir; launchDir ≡ `<appData>\Claude` (không phân biệt hoa thường) → thư mục `<localAppData>\Claude-Data\claude_*` đầu tiên có `config.json` + `Local State`; còn lại `null`.
  - `Paths`: `LocalAppData`, `AppData`, `UserProfile`, `AliasExe`, `LauncherDataDir` (`%LOCALAPPDATA%\ClaudeLauncher`), `SyncScript` (`%USERPROFILE%\.claude\skills\claude-session-sync\scripts\sync-sessions.ps1`), `SyncStateFile` (`%USERPROFILE%\claude-sessions-backups\sync-state.json`), `CliVersionsDir` (`%USERPROFILE%\.local\share\claude\versions`).

- [ ] **Step 1: Write failing tests**
  - `ParseUserDataDir_Quoted` : `--user-data-dir="C:\U\AppData\Roaming\Acc4"` → `C:\U\AppData\Roaming\Acc4`; unquoted `--user-data-dir=C:\x` → `C:\x`; không có cờ → `null`.
  - `FromShortcuts_FiltersAndOrders`: input `Claude 2` (alias, Personal), `Claude 1` (alias, Claude), `Sync Claude sessions` (powershell.exe) → 2 profile, thứ tự `Claude 1`, `Claude 2`, màu `#C96442`, `#6A8CAF`.
  - `Resolve_ProfileDirWithFiles_ReturnsLaunchDir` (temp dir có 2 file).
  - `Resolve_DefaultProfile_FallsBackToClaudeData`: temp `appData` không có `Claude\`, temp `localAppData\Claude-Data\claude_abc\{config.json,Local State}` → trả `...\claude_abc`.
  - `Resolve_MissingEverything_ReturnsNull`.
  - `Store_RoundTrip` và `Store_MissingFile_ReturnsEmpty`.
- [ ] **Step 2:** `dotnet test launcher\ClaudeLauncher.sln --filter ProfileTests` → FAIL (chưa có type).
- [ ] **Step 3:** Implement. `ScanDesktop` đọc `.lnk` bằng COM `WScript.Shell` (`Type.GetTypeFromProgID`, `dynamic`), rồi gọi `FromShortcuts` (không unit test, kiểm ở Task 10).
- [ ] **Step 4:** Chạy lại → PASS.
- [ ] **Step 5:** Commit `feat(launcher): profile config, shortcut import, data dir resolver`.

### Task 3: Nhận diện Claude đang chạy và thoát Claude

**Files:** Create `Core/Processes/{ClaudeProcessScanner,ClaudeQuitter}.cs`; Test `ProcessTests.cs`

**Interfaces:**
- Produces:
  - `record ClaudeProc(int Pid, string LaunchDir)`
  - `static class ClaudeProcessScanner { ClaudeProc? ParseMain(int pid, string? exePath, string? cmdLine, string appData); IReadOnlyList<ClaudeProc> Scan(string appData); }` — main = `exePath` chứa `\WindowsApps\Claude_` và kết thúc `\Claude.exe`, `cmdLine` không chứa `--type=`; launchDir từ `--user-data-dir` (dùng lại `ProfileImporter.ParseUserDataDir`), không có cờ → `<appData>\Claude`. `Scan` truy vấn WMI `Win32_Process WHERE Name='Claude.exe'`.
  - `static class ClaudeQuitter { Task<bool> TryCloseAsync(int pid, TimeSpan timeout); void ForceKillTree(int pid); }`
- Consumes: `ProfileImporter.ParseUserDataDir`.

- [ ] **Step 1: Failing tests** `ParseMain_ProfileProcess` (exe `C:\Program Files\WindowsApps\Claude_18.1.0_x64__pzs8sxrjxfjjc\app\Claude.exe`, cmd `"...Claude.exe" --user-data-dir="C:\U\AppData\Roaming\Acc3"` → launchDir `...\Acc3`); `ParseMain_Renderer_IsNull` (cmd có `--type=renderer`); `ParseMain_NoFlag_IsDefaultClaude`; `ParseMain_ClaudeCodeCli_IsNull` (exe `C:\U\AppData\Roaming\Personal\claude-code\2.1.335\x\claude.exe`).
- [ ] **Step 2:** Run `--filter ProcessTests` → FAIL.
- [ ] **Step 3:** Implement `ParseMain`, `Scan`.
- [ ] **Step 4: Spike cách đóng nhẹ nhàng (spec 7.5).** Trước tiên dò profile được bảo vệ (Global Constraints) và chọn một profile **khác** nó và đang không dùng (mặc định Claude 3 nếu Claude 3 không phải profile được bảo vệ). Chỉ gửi tín hiệu tới đúng pid chính của profile đó, kiểm `--user-data-dir` của pid ngay trước khi gửi. Mở profile đó bằng alias; thử lần lượt và ghi kết quả vào comment đầu `ClaudeQuitter.cs`: (a) `Process.CloseMainWindow()`; (b) gửi `WM_CLOSE` tới mọi top-level window của pid (`EnumWindows` + `GetWindowThreadProcessId`); (c) `WM_QUERYENDSESSION`/`WM_ENDSESSION`. Tiêu chí: tiến trình chính thoát trong 15 s và mở lại Claude 3 không báo lỗi/mất phiên. Cài `TryCloseAsync` bằng cách đầu tiên đạt tiêu chí; không cách nào đạt → `TryCloseAsync` trả `false` ngay (UI sẽ hỏi buộc thoát). `ForceKillTree` = `Process.Kill(entireProcessTree: true)`.
- [ ] **Step 5:** Run tests → PASS. Commit `feat(launcher): detect running Claude profiles, quit helper`.

### Task 4: Giải mã token Desktop

**Files:** Create `Core/Usage/{ChromiumDecryptor,TokenCacheParser}.cs`; Test `TokenTests.cs`

**Interfaces:**
- Produces:
  - `static class ChromiumDecryptor { byte[] ReadKey(string localStatePath); byte[] DecryptV10(byte[] key, byte[] blob); byte[] EncryptV10ForTest(byte[] key, byte[] plain, byte[] nonce); }` — key: `os_crypt.encrypted_key` base64, bỏ 5 byte `DPAPI`, `ProtectedData.Unprotect(..., CurrentUser)`; blob: `"v10"`(3) + nonce(12) + ciphertext + tag(16), `AesGcm`. Sai tiền tố/ngắn < 31 byte → `FormatException`.
  - `record TokenEntry(string AccessToken, string AccountUuid, long ExpiresAtMs)`
  - `static class TokenCacheParser { TokenEntry? Pick(string decryptedJson, string? lastKnownAccountUuid, long nowMs); TokenEntry? ReadFromDataDir(string dataDir, long nowMs); }` — khoá `^acct:([0-9a-f-]{36})\|`, scope (phần sau `:https://api.anthropic.com:`, tách dấu cách) chứa `user:profile`, có `token`, `expiresAt > nowMs + 120000`. Có mục của `lastKnownAccountUuid` hợp lệ → chọn nó; không thì mục `expiresAt` lớn nhất. `ReadFromDataDir` đọc `config.json` (`oauth:tokenCacheV2`, `lastKnownAccountUuid`) + `Local State`.

- [ ] **Step 1: Failing tests**
  - `DecryptV10_RoundTrip` (key 32 byte ngẫu nhiên, nonce cố định).
  - `DecryptV10_BadPrefix_Throws`.
  - `Pick_PrefersLastKnownAccount`: JSON 2 mục `acct:aaaaaaaa-...|c:o:https://api.anthropic.com:user:profile user:inference` (expiresAt now+1h) và `acct:bbbbbbbb-...` (now+5h), lastKnown = `aaaa...` → chọn `aaaa...`.
  - `Pick_SkipsExpiredAndNoProfileScope` → `null` khi chỉ có mục hết hạn và mục thiếu `user:profile`.
  - `Pick_NoLastKnown_TakesLatestExpiry`.
- [ ] **Step 2:** Run `--filter TokenTests` → FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(launcher): decrypt Claude Desktop token cache`.

### Task 5: Gọi API hạn mức, cache, service

**Files:** Create `Core/Usage/{UsageClient,UsageCache,UsageService}.cs`, `Core/Logging/Log.cs`; Test `UsageTests.cs`

**Interfaces:**
- Consumes: `TokenCacheParser.ReadFromDataDir`, `DataDirResolver.Resolve`, `Paths`.
- Produces:
  - `record UsageReading(string AccountUuid, string? Email, double UsedPct, DateTimeOffset? ResetsAt, DateTimeOffset ReadAt, string? Plan = null)` (spec 7.3b)
  - `record AccountProfile(string? Email, string? Plan)`; `UsageClient.ParseProfile(string json, string accountUuid) -> AccountProfile` — email chỉ khi `account.uuid == accountUuid`; Plan = `organization.plan_display_label` bỏ hậu tố `" plan"` (không phân biệt hoa thường), không có thì `organization_type`: `claude_pro`→`Pro`, `claude_max`→`Max`, khác→`null`. Không đọc `subscription_status`. (Thay cho `ParseEmail`.)
  - `class UsageClient(HttpClient http, string cliVersion) { Task<UsageReading> ReadAsync(TokenEntry t, CancellationToken ct); static (double pct, DateTimeOffset? resetsAt) ParseUsage(string json); static string? ParseEmail(string json, string accountUuid); static string DetectCliVersion(string versionsDir); }` — GET `https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1` header `Authorization: Bearer`, `anthropic-beta: oauth-2025-04-20`, UA `claude-cli/<ver> (external, cli)`; pct = `seven_day.utilization_precise` ?? `seven_day.utilization`; thiếu `seven_day` → `InvalidDataException`. Profile: GET `/api/oauth/profile`, email chỉ khi `account.uuid == accountUuid`; lỗi profile → email `null`, không ném. Version: thư mục tên `^\d+\.\d+\.\d+$` lớn nhất, không có → `"2.1.337"`. Timeout 30 s.
  - `static class UsageCache { Dictionary<string, UsageReading> Load(string path); void Save(string path, IReadOnlyDictionary<string, UsageReading> byLaunchDir); }`
  - `enum UsageStatus { Fresh, Stale, Unavailable }`; `record ProfileUsage(UsageStatus Status, UsageReading? Reading, string? Reason)`
  - `class UsageService { Task<ProfileUsage> RefreshAsync(ProfileConfig p, CancellationToken ct); }` — lỗi bất kỳ (không dataDir, không token, HTTP, parse) → dùng cache: có → `Stale`+lý do; không → `Unavailable`+lý do; ghi `Log` (không token). Thành công → `Fresh`, lưu cache.
  - `static class Log { void Write(string message); }` → `launcher.log`, giữ ≤ 200 KB.

- [ ] **Step 1: Failing tests**
  - `ParseUsage_Precise` (`{"seven_day":{"utilization":26,"utilization_precise":26.8,"resets_at":"2026-12-13T16:59:59.6+00:00"}}` → 26.8 và mốc đó); `ParseUsage_Fallback` (chỉ `utilization` 64); `ParseUsage_Missing_Throws`.
  - `ParseProfile_Ultra`: `{"account":{"uuid":"44444444-...","email":"claude4@example.com"},"organization":{"organization_type":"claude_max","plan_display_label":"Ultra plan","subscription_status":"active"}}` → email `claude4@example.com`, Plan `Ultra`.
  - `ParseProfile_ProNoLabel`: org `{"organization_type":"claude_pro","subscription_status":"canceled"}` (no label) → Plan `Pro`.
  - `ParseProfile_OtherUuid_EmailNull` (plan still parsed); `ParseProfile_UnknownType_PlanNull` (`organization_type":"team"`, no label).
  - `DetectCliVersion_PicksHighest` (thư mục `2.1.341`, `2.1.345`, `junk` → `2.1.345`); empty → `2.1.337`.
  - `Cache_RoundTrip_HasNoTokenField` (JSON đã lưu không chứa chuỗi `token`).
  - `Refresh_ApiFails_ReturnsStaleFromCache` và `Refresh_NoCache_ReturnsUnavailable` (dùng `HttpMessageHandler` giả trả 500 và profile có dataDir giả hợp lệ — tạo bằng `EncryptV10ForTest` với key được `ProtectedData.Protect` ngay trong test).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5: Kiểm thật (chỉ đọc):** test thủ công `UsageManualCheck` gắn `[Trait("Category","Manual")]`, bỏ qua mặc định, đọc 4 profile thật; chạy `dotnet test --filter Category=Manual`. Expected: Claude 4 email `claude4@example.com`, Claude 1 có email (qua Claude-Data). Không in token.
- [ ] **Step 6:** Commit `feat(launcher): weekly usage client, cache, per-profile service`.

### Task 6: Chạy và đọc output sync

**Files:** Create `Core/Sync/{SyncOutputParser,SyncRunner}.cs`; Test `SyncParserTests.cs`

**Interfaces:**
- Produces:
  - `record SyncTarget(string Key, int Add, int Update, int Delete, int Conflicts)`
  - `record SyncPlan(IReadOnlyList<SyncTarget> Targets, IReadOnlyList<string> DeletedTitles, IReadOnlyList<string> ConflictTitles) { int TotalChanges; bool IsInSync => TotalChanges == 0; }`
  - `record SyncApplyResult(bool IntegrityOk, IReadOnlyList<string> Warnings, string? BackupPath)`
  - `static class SyncOutputParser { SyncPlan ParsePlan(IReadOnlyList<string> lines); SyncApplyResult ParseApply(IReadOnlyList<string> lines); }` — header regex `^=== PLAN for (.+?) : add (\d+), update (\d+), delete (\d+), conflicts (\d+)(, scratch->This computer \d+)? ===$`; dòng con `^  (ADD|UPDATE|REHOME|DELETE)\s+(.+?)(  \[(.*)\])?$`, title DELETE vào `DeletedTitles`, dòng có `[CONFLICT` vào `ConflictTitles` (bỏ trùng qua nhiều target). Không có header nào → `SyncParseException`. Apply: có `INTEGRITY WARNING` → false + gom dòng thụt lề sau nó; `Backups: (.+)`.
  - `class SyncRunner { Task<IReadOnlyList<string>> PreviewAsync(CancellationToken ct); Task<IReadOnlyList<string>> ApplyAsync(CancellationToken ct); static DateTimeOffset? LastSyncedAt(string syncStateFile); }` — `powershell.exe -NoProfile -File "<Paths.SyncScript>" -AllAccounts -ListLimit 100000` (+ `-Mode Apply -KeepBackups 3`), `CreateNoWindow`, đọc stdout+stderr UTF-8; script không tồn tại → `FileNotFoundException`; exit ≠ 0 → `SyncRunException` kèm output. `LastSyncedAt`: `syncedAt` dạng `yyyy-MM-dd HH:mm:ss` giờ máy.

- [ ] **Step 1: Failing tests** dùng output thật của lần sync 2026-12-11 (dán đoạn 2 target vào test):
  - `ParsePlan_RealOutput`: target `Acc4:44444444-...\54444444-...` → add 1, update 0, delete 0, conflicts 0; `TotalChanges` đúng tổng.
  - `ParsePlan_AllZero_IsInSync`.
  - `ParsePlan_DeleteAndConflict`: dòng `  DELETE Old chat  [deleted in X at 2026-12-01 10:00, no activity after]` và `  UPDATE Foo  [CONFLICT: changed in both accounts, ...]` → titles `Old chat`, `Foo`.
  - `ParsePlan_NoPlanLines_IsError` (input `["No session folders found."]` → `SyncParseException`).
  - `ParseApply_Ok` (các dòng `INTEGRITY OK ...` + `Backups: C:\Users\x\claude-sessions-backups\20261211-103218`) và `ParseApply_Warning`.
  - `LastSyncedAt_ParsesStateFile` (`{"syncedAt":"2026-12-11 10:33:26"}`).
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(launcher): run sync-sessions.ps1 and parse its output`.

### Task 7: Cài đặt cửa sổ, zoom, chống lọt màn hình

**Files:** Create `Core/Settings/WindowSettings.cs`; Test `SettingsTests.cs`

**Interfaces:**
- Produces:
  - `record WindowSettings(double Zoom = 1.0, double? Left = null, double? Top = null, double Width = 640, double Height = 520, bool Maximized = false, bool HideIdentity = false)` — đơn vị DIP; `HideIdentity` = nút con mắt (spec 7.3c).
  - `static class IdentityMask { string Email(string? email, bool hide); }` — hide → `"••••••••@•••••"`, không hide → nguyên văn (null → `""`). Test `Mask_HidesEmail`, `Mask_Off_ReturnsOriginal`.
  - `static class SettingsStore { WindowSettings Load(string path); void Save(string path, WindowSettings s); }` (hỏng/thiếu → mặc định)
  - `static class ZoomSteps { IReadOnlyList<double> All; double Next(double z); double Prev(double z); double Clamp(double z); }` — dùng danh sách Global Constraints (/100); `Next(2.0)==2.0`, `Prev(0.5)==0.5`; giá trị lẻ (0.77) → bước gần nhất theo hướng.
  - `static class ScreenFit { Rect EnsureOnScreen(Rect window, IReadOnlyList<Rect> workAreas, Rect primary); }` — giữ nguyên nếu ≥ 100×40 DIP của thanh tiêu đề (cạnh trên) giao với một workArea; không thì căn giữa `primary`, co lại nếu lớn hơn primary. (`Rect` = `System.Windows.Rect`; Core tham chiếu `WindowsBase`.)
- [ ] **Step 1: Failing tests** `Zoom_NextPrev` (1.0→1.1, 1.0→0.9, 0.75→0.8, 0.75→0.67), `Zoom_Bounds`, `Zoom_OddValue`; `EnsureOnScreen_Visible_Unchanged`; `EnsureOnScreen_OffscreenRect_MovedToPrimary` (cửa sổ ở x=3000 với 1 màn 1920×1040 → nằm trong primary); `EnsureOnScreen_TooBig_Shrunk`; `Store_Corrupt_ReturnsDefaults`.
- [ ] **Step 2:** FAIL. **Step 3:** Implement. **Step 4:** PASS.
- [ ] **Step 5:** Commit `feat(launcher): window settings, zoom steps, on-screen fit`.

### Task 8: Kiểm Kaspersky trên exe thật (spec 7.8)

**Files:** Modify `src/ClaudeLauncher/App.xaml.cs` (thêm chế độ `--probe`)

**Interfaces:**
- Consumes: `UsageService.RefreshAsync`, `SyncRunner.PreviewAsync`, `SyncOutputParser.ParsePlan`, `ProfileImporter.ScanDesktop`.
- Produces: `ClaudeLauncher.exe --probe` ghi kết quả vào `launcher.log` và thoát mã 0 (cả hai OK) / 2 (có lỗi), không hiện cửa sổ.

- [ ] **Step 1:** Cài `--probe`: với mỗi profile từ `ScanDesktop`, gọi `RefreshAsync` và log `probe usage <name>: <Status> <email?> <pct?>`; rồi `PreviewAsync` + `ParsePlan`, log `probe sync: <n> targets`.
- [ ] **Step 2:** Build (`Build-Launcher.ps1`), chép `dist\ClaudeLauncher.exe` vào `%USERPROFILE%\ClaudeProfiles\bin\`, chạy `ClaudeLauncher.exe --probe` từ đó.
- [ ] **Step 3:** Expected: exit 0, log có 4 dòng usage (ít nhất Claude 4 `Fresh claude4@example.com`) và `probe sync: 7 targets` (hoặc số đích hiện có). Nếu Kaspersky chặn/kill: **dừng, báo người dùng** đường dẫn exe để họ tự thêm ngoại lệ, chạy lại sau khi họ xác nhận. Không tự đổi cài đặt bảo mật.
- [ ] **Step 4:** Commit `feat(launcher): --probe mode for endpoint-protection check`.

### Task 9: Giao diện chính, đồng bộ, khay hệ thống

**Files:** Create các file trong `src/ClaudeLauncher/` (cây trên); Test `tests/.../SyncFlowTests.cs` (logic luồng nằm ở Core: thêm `Core/Sync/SyncFlow.cs`)

**Interfaces:**
- Consumes: mọi Produces của Task 2–7.
- Produces (Core, để test được):
  - `interface ISyncUi { Task<bool> ConfirmQuitAsync(IReadOnlyList<string> runningNames); Task<bool> ConfirmForceAsync(string name); Task<bool> ConfirmApplyAsync(SyncPlan plan); void ShowInSync(); void ShowResult(SyncApplyResult r); void ShowError(string message); }`
  - `class SyncFlow(Func<IReadOnlyList<ClaudeProc>> scan, Func<int,TimeSpan,Task<bool>> tryClose, Action<int> forceKill, Func<Task<IReadOnlyList<string>>> preview, Func<Task<IReadOnlyList<string>>> apply, Func<string,string> nameOf, ISyncUi ui) { Task RunAsync(); }` — đang chạy → `ConfirmQuitAsync` (từ chối → dừng); với mỗi pid `tryClose(pid, 15s)`, thất bại → `ConfirmForceAsync` (từ chối → `ShowError`, dừng) → `forceKill`; quét lại, còn → `ShowError`, dừng. Rồi preview → parse; `IsInSync` → `ShowInSync`; không thì `ConfirmApplyAsync` → apply → `ParseApply` → `ShowResult`. Mọi exception → `ShowError`.
- [ ] **Step 1: Failing tests** (fake ISyncUi ghi lại lời gọi): `SyncFlow_ClaudeStillRunning_DoesNotApply` (tryClose false, ConfirmForce false → apply không được gọi); `SyncFlow_UserDeclinesQuit_DoesNotApply`; `SyncFlow_InSync_DoesNotAskApply`; `SyncFlow_HappyPath_AppliesAndShowsResult`; `SyncFlow_PreviewParseError_ShowsError`.
- [ ] **Step 2:** FAIL → implement `SyncFlow` → PASS.
- [ ] **Step 3: UI** theo spec 7.1/7.4/7.6 và mockup `.superpowers/brainstorm/119-1796961104/content/launcher-layout.html` (bố cục B):
  - `MainWindow`: lời chào serif + ✳, dòng phụ "N tài khoản · hạn mức cập nhật lúc HH:mm" + nút làm mới + **nút con mắt** ẩn/hiện email (spec 7.3c; dùng `IdentityMask`, lưu `HideIdentity`, áp cả menu khay/tooltip); cạnh tên profile là **badge gói** `Ultra`/`Pro`/`Max` (spec 7.3b; chỉ tên gói, không trạng thái); danh sách dòng profile (vòng tròn màu chứa số cuối tên hoặc chữ cái đầu, tên, badge "Đang mở", email hoặc "chưa đọc được hạn mức · mở Claude này một lần", thanh % + "T2 14/12", ghi chú "số từ <dd/MM HH:mm>" khi Stale, nút **Mở**/**Chuyển** — cả hai chạy `Paths.AliasExe --user-data-dir="<launchDir>"`; alias thiếu → hiện lỗi trên dòng); thanh Đồng bộ (chấm xanh "Đã khớp"/cam "Có N thay đổi chờ"/đỏ lỗi, "lần cuối …", nút **Đồng bộ**, liên kết "Xem chi tiết" mở output đầy đủ).
  - Làm mới: khi mở, mỗi 15 phút khi cửa sổ hiện, nút làm mới; trạng thái chạy quét mỗi 3 s; xem trước sync khi mở cửa sổ (ghi chú "có Claude đang mở, số có thể chưa đủ" nếu có).
  - `SyncDialog`: hiện 3 bước của `ISyncUi`; danh sách tên phiên bị xoá/xung đột; kết quả OK hoặc WARNING (đỏ) kèm đường dẫn sao lưu.
  - Theme: `Light.xaml`/`Dark.xaml` theo Global Constraints; chọn theo `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme`, đổi khi `SystemEvents.UserPreferenceChanged`. Font: chỉ lời chào dùng `Georgia`, còn lại `Segoe UI Variable Text, Segoe UI`; icon `Segoe Fluent Icons, Segoe MDL2 Assets`.
  - Khay (`NotifyIcon`, icon `Assets/launcher.ico`): Mở launcher · từng profile · Đồng bộ · Thoát. Đóng cửa sổ = ẩn. `SingleInstance`: `Mutex` `Local\ClaudeLauncher` + named pipe `ClaudeLauncher-activate` để bản thứ hai đưa cửa sổ cũ lên rồi thoát.
  - Lần đầu chưa có `profiles.json` → `ScanDesktop` rồi `ProfileStore.Save`; rỗng → hướng dẫn chạy `Setup.ps1`.
- [ ] **Step 4:** Build, chạy, kiểm tay (agent): 4 dòng đúng email/%; Mở một profile không được bảo vệ → badge "Đang mở" trong ≤ 3 s; Chuyển đưa cửa sổ lên; thanh Đồng bộ hiện kết quả xem trước; bấm Đồng bộ → hộp thoại liệt kê đúng các Claude đang mở → **bấm Huỷ** (không thoát gì); đóng cửa sổ → còn trong khay; mở exe lần 2 → cửa sổ cũ hiện lên.
- [ ] **Step 4b: Bàn giao cho người dùng** (agent không tự chạy vì phải thoát cả profile chứa phiên): ghi vào báo cáo cuối danh sách kiểm "Đồng bộ khi còn Claude mở → Thoát hết và đồng bộ → xem trước → Áp dụng → INTEGRITY OK; mở lại một Claude, phiên vẫn đủ".
- [ ] **Step 5:** Commit `feat(launcher): main window, sync flow, tray, single instance`.

### Task 9b: Font Anthropic Sans / Anthropic Serif từ Claude đã cài (người dùng yêu cầu 2026-12-11)

**Files:** Create `Core/Fonts/{AsarReader,Woff2Unpacker,ClaudeFontProvider}.cs`; Modify `src/ClaudeLauncher/App.xaml.cs` (nạp font khi khởi động, thay resource `UiFont`/`SerifFont`); Test `FontTests.cs`

**Interfaces:**
- Produces:
  - `static class ClaudePackage { string? RootFolder(); }` — đọc `HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages\Claude_*` → giá trị `PackageRootFolder` (bản mới nhất nếu nhiều); không có → null. Không gọi `Get-AppxPackage` (chậm).
  - `static class AsarReader { IReadOnlyList<string> List(string asarPath, string fileNameRegex); byte[] Read(string asarPath, string fileName); }` — header asar: 4 uint32 LE (`4`, headerSize, …, jsonLen) rồi JSON; dữ liệu file ở `8 + headerSize + offset`. Tìm theo tên file (đệ quy `files`).
  - `static class Woff2Unpacker { byte[] ToOpenType(byte[] woff2); }` — dùng DirectWrite `IDWriteFactory5::UnpackFontFile(DWRITE_CONTAINER_TYPE_WOFF2, …)` (COM interop qua `DWriteCreateFactory`), đọc hết `IDWriteFontFileStream`. Không tự viết bộ giải WOFF2, không thêm gói NuGet.
  - `static class ClaudeFontProvider { (string? SansPath, string? SerifPath) Ensure(string cacheDir); }` — `cacheDir = %LOCALAPPDATA%\ClaudeLauncher\fonts`; tên file cache chứa phiên bản gói Claude (`AnthropicSans-<ver>.ttf`), có sẵn thì dùng luôn; app.asar ở `<RootFolder>\app\resources\app.asar`; mẫu tên `^AnthropicSans-Roman-Variable-.*\.woff2$`, `^AnthropicSerif-Roman-Variable-.*\.woff2$`. Mọi lỗi → log lý do, trả null tương ứng (app dùng font dự phòng).
- WPF: `new FontFamily(new Uri(cacheDir + "\\"), "./#Anthropic Sans")` (tên family đọc từ `GlyphTypeface.FamilyNames` của file, không đoán); gán `Application.Current.Resources["UiFont"]`/`["SerifFont"]` trước khi tạo MainWindow; fallback chain giữ `Segoe UI Variable Text, Segoe UI` / Georgia.
- Ràng buộc: font chỉ đọc từ bản Claude đã cài trên máy người dùng, **không commit, không chép vào repo/dist**. Font variable: WPF dùng instance mặc định; đậm dùng `FontWeight` như thường — ghi lại trong báo cáo nếu đậm trông giả (synthetic).
- [ ] **Step 1: Failing tests:** `Asar_ListAndRead` (asar tổng hợp nhỏ do test tự tạo: 2 file, đọc đúng bytes); `Unpack_InvalidData_Throws`; `Provider_NoPackage_ReturnsNulls` (RootFolder giả = null). Test thủ công (Manual, bỏ qua mặc định): `Provider_RealClaude_ProducesLoadableTtf` → 2 file TTF, `GlyphTypeface` mở được, in family name.
- [ ] **Step 2:** FAIL → implement → PASS; chạy Manual test một lần.
- [ ] **Step 3:** Build, mở launcher, chụp màn hình so với chữ trong Claude Desktop.
- [ ] **Step 4:** Commit `feat(launcher): use Claude's Anthropic Sans/Serif from the installed app`.
### Task 10: Zoom, ghi nhớ cửa sổ, DPI cao (spec 7.6, 7.6b)

**Files:** Modify `MainWindow.xaml(.cs)`, `App.xaml.cs`, `app.manifest`

**Interfaces:**
- Consumes: `SettingsStore`, `ZoomSteps`, `ScreenFit.EnsureOnScreen`.

- [ ] **Step 1:** `app.manifest`: `<dpiAware>true/pm</dpiAware>`, `<dpiAwareness>PerMonitorV2</dpiAwareness>`. Root `UseLayoutRounding="True"`, `SnapsToDevicePixels="True"`, `TextOptions.TextFormattingMode="Display"`.
- [ ] **Step 2:** Zoom: `LayoutTransform` `ScaleTransform` trên Grid gốc (nhân thêm trên DPI hệ thống); `Ctrl+=`/`Ctrl+OemPlus`/`Ctrl+Add` → `Next`, `Ctrl+-`/`Ctrl+Subtract` → `Prev`, `Ctrl+0` → 1.0, `Ctrl+MouseWheel`; hiện toast nhỏ "75%" 1 s. `MinWidth=420`, `MinHeight=300` (DIP, trước zoom).
- [ ] **Step 3:** Ghi nhớ: lưu `WindowSettings` (dùng `RestoreBounds` khi maximized) khi đóng/ẩn và khi đổi zoom; khi mở: `EnsureOnScreen` với work area mọi màn hình (`System.Windows.Forms.Screen.AllScreens`, đổi sang DIP theo DPI của màn đó) rồi áp vị trí/kích thước/maximized/zoom.
- [ ] **Step 4:** Đổi DPI/màn hình khi đang chạy: xử lý `Window.DpiChanged` (không tự đổi kích thước logic), `SystemEvents.DisplaySettingsChanged` và `SystemEvents.SessionSwitch` (`RemoteConnect`, `ConsoleConnect`, `SessionUnlock`) → chạy lại `EnsureOnScreen` và `InvalidateVisual`; icon khay cập nhật lại từ `.ico` đa kích thước.
- [ ] **Step 5: Kiểm tay — bàn giao cho người dùng** (đổi cài đặt màn hình Windows và ngắt/kết nối RDP là thao tác của người dùng; agent không tự đổi cài đặt hệ thống). Agent chỉ tự kiểm phần không đụng hệ thống: zoom bằng phím/lăn chuột, đóng mở lại giữ đúng zoom/kích thước/vị trí. Danh sách bàn giao (spec 7.6b): Windows scaling 100/125/150/200% (Settings > Display) khi launcher đang mở → không cần mở lại, chữ/viền nét; kéo cửa sổ giữa 2 màn hình khác DPI (nếu có); remote từ Mac Retina, ngắt và kết nối lại khi đang zoom 75% → giữ 75%, không vỡ bố cục; đóng mở lại → đúng zoom/kích thước/vị trí; xoá màn hình phụ đã lưu vị trí → cửa sổ về màn chính.
- [ ] **Step 6:** Commit `feat(launcher): zoom, remembered window state, per-monitor DPI`.

### Task 11: Cài đặt và tài liệu

**Files:** Create `launcher/Install-Launcher.ps1`, `launcher/Assets` icon nếu chưa; Modify `README.md`, `CLAUDE.md`

- [ ] **Step 1:** `Install-Launcher.ps1` (comment-based help, không admin, idempotent): yêu cầu `dist\ClaudeLauncher.exe` có sẵn (không thì báo chạy `Build-Launcher.ps1`); chép vào `%USERPROFILE%\ClaudeProfiles\bin\`; nếu launcher đang chạy thì báo thoát trước; tạo/ghi đè shortcut `Claude Launcher.lnk` trên Desktop (target exe, icon `bin\claude.ico`, working dir `bin\`). Không đụng shortcut khác.
- [ ] **Step 2:** Chạy `powershell -NoProfile -File launcher\Install-Launcher.ps1` hai lần. Expected: lần 2 vẫn OK, chỉ một shortcut; `Invoke-ScriptAnalyzer launcher -Severity Error` sạch.
- [ ] **Step 3:** README (phần Launcher: build, cài, ngoại lệ Kaspersky cho `%USERPROFILE%\ClaudeProfiles\bin\ClaudeLauncher.exe`, file dữ liệu ở `%LOCALAPPDATA%\ClaudeLauncher`, gỡ: xoá exe + shortcut + thư mục đó); CLAUDE.md: thêm `launcher/` vào Layout, ghi phần này là C#/.NET 8 và ngoại lệ với quy ước "PowerShell dependency-free".
- [ ] **Step 4:** Commit `docs(launcher): install script, README, CLAUDE.md`; push nhánh và mở PR về `develop` khi người dùng đồng ý.
