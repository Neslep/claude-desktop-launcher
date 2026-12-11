# Claude Launcher — thiết kế

Ngày: 2026-12-11 · Trạng thái: **đã duyệt** (2026-12-11)

## 1. Mục đích và lý do

Máy đang chạy 4 bản Claude Desktop tách biệt (shortcut `Claude 1`–`Claude 4`, mỗi cái một
`--user-data-dir`) và đồng bộ danh sách phiên giữa chúng bằng shortcut **Sync Claude sessions**,
một cửa sổ PowerShell chữ trắng/đỏ.

Người dùng muốn **một app Windows duy nhất** thay cho 4 shortcut và cửa sổ terminal đó:
mở lên thấy cả 4 tài khoản, biết ngay tài khoản nào còn dư hạn mức tuần, bấm là mở đúng
Claude, và xem/chạy đồng bộ bằng giao diện trực quan, mượt, **trông giống Claude**.
Yêu cầu nhấn mạnh: **đơn giản, đừng gò bó** — thay cách truyền thống cho tiện, không thêm
quy trình mới.

## 2. Mục tiêu

1. Danh sách 4 profile (bố cục **B – Danh sách**, đã chọn trên mockup), mỗi dòng có:
   - vòng tròn màu + số/chữ cái đầu (tài khoản Claude không có avatar),
   - tên hiển thị (`Claude 1`…), email tài khoản,
   - trạng thái **Đang mở / Đã tắt**,
   - **% hạn mức tuần** dạng thanh + ngày reset; số cũ thì ghi rõ thời điểm đọc,
   - nút **Mở** (đã mở thì **Chuyển**).
2. Mở nhiều profile cùng lúc thoải mái (người dùng chấp nhận phiên tạm lệch khi đó).
3. Khu vực **Đồng bộ** dưới cùng: trạng thái (khớp / có N thay đổi chờ / lỗi), lần sync cuối,
   nút **Đồng bộ**.
4. Bấm Đồng bộ khi còn Claude đang mở → **báo rõ profile nào đang mở** và đề nghị **thoát hết
   giúp**. Không bao giờ sync khi còn Claude chạy.
5. Icon ở khay hệ thống: mở launcher, mở nhanh từng profile, Đồng bộ, Thoát.
6. Giao diện theo phong cách Claude, sáng/tối theo theme Windows.

## 3. Không làm (non-goals)

- Không nhúng cửa sổ Claude vào launcher dạng tab.
- Không có luồng "đổi tài khoản" tự động (thoát → sync → mở) và không tự sync ngầm.
- Không sửa, đóng gói lại hay can thiệp file của app Claude.
- Không viết lại lõi đồng bộ: dùng nguyên `sync-sessions.ps1` của skill `claude-session-sync`.
- Không làm mới token, không đăng nhập/đăng xuất hộ.
- Chỉ Windows; không Mac/Linux.

## 4. Điều tuyệt đối tránh (anti-goals)

- **Phần hạn mức hỏng làm launcher hỏng.** Endpoint hạn mức là nội bộ, không tài liệu; khi
  nó lỗi, launcher vẫn phải mở Claude và đồng bộ bình thường, dòng đó chỉ ghi "không đọc
  được hạn mức".
- **Đồng bộ khi Claude còn chạy** (app giữ danh sách phiên trong bộ nhớ và ghi đè lại).
- **Token rời máy tới nơi khác ngoài `api.anthropic.com`**, hoặc bị ghi ra đĩa/log/cache.
- Cần quyền admin.
- Làm hỏng các shortcut `Claude 1`–`4`, `Sync Claude sessions` hay `Setup.ps1` đang dùng.

## 5. Ràng buộc và sự thật đã kiểm chứng

- **Mở Claude:** chạy alias `%LOCALAPPDATA%\Microsoft\WindowsApps\claude-desktop.exe
  --user-data-dir="<dir>"` (CLAUDE.md, mục 3). Không dùng đường dẫn `WindowsApps\Claude_<ver>`.
  Mở lại cùng `<dir>` khi app đang chạy thì khóa single-instance của app tự đưa cửa sổ cũ
  lên → nút **Chuyển** chỉ cần chạy lại đúng lệnh này.
- **Profile hiện có** (đọc từ shortcut desktop): `Claude 1` = `%APPDATA%\Claude`,
  `Claude 2` = `%APPDATA%\Personal`, `Claude 3` = `%APPDATA%\Acc3`, `Claude 4` = `%APPDATA%\Acc4`.
  Đây là **thư mục truyền cho `--user-data-dir` (launchDir)**. Với Claude 1, thư mục đó
  **không có trên đĩa** (ảo hoá MSIX): dữ liệu thật (`config.json`, `Local State`,
  `claude-code-sessions`) nằm ở `%LOCALAPPDATA%\Claude-Data\claude_*` (đã kiểm tra
  2026-12-11). Vì vậy mỗi profile có **launchDir** (để mở app, khớp shortcut) và
  **dataDir** (để đọc token/hạn mức): dataDir = launchDir nếu launchDir có `config.json`
  và `Local State`; nếu không và launchDir là `%APPDATA%\Claude` thì dùng
  `%LOCALAPPDATA%\Claude-Data\claude_*` (giống `sync-sessions.ps1` và `claude-usage-report`).
- **Nhận biết đang chạy:** tiến trình `Claude.exe` có `ExecutablePath` dưới
  `\WindowsApps\Claude_*`, dòng lệnh không chứa `--type=`, lấy `--user-data-dir` từ dòng
  lệnh (giống `Sync-Claude.ps1`). Không có cờ → coi là `%APPDATA%\Claude` (Claude 1).
- **Email + hạn mức** (cách tool `claude-usage-report` đã chạy thật trên máy này, 2026-12-08):
  - `<dir>\config.json` → mục `oauth:tokenCacheV2` (base64, `"v10"` + nonce 12 byte +
    AES-256-GCM + tag 16 byte). Khóa AES: `<dir>\Local State` → `os_crypt.encrypted_key`,
    bỏ tiền tố `DPAPI` (5 byte), giải bằng DPAPI `CurrentUser`.
  - Bản giải mã là JSON; khóa dạng `acct:<accountUuid>|<client>:<org>:https://api.anthropic.com:<scopes>`;
    lấy mục có scope `user:profile`, `token` còn hạn (`expiresAt` ms). Ưu tiên mục có
    `accountUuid` = `lastKnownAccountUuid` trong `config.json` (một profile có thể từng đăng
    nhập nhiều tài khoản — Claude 4 đang có 2 thư mục tài khoản).
  - `GET https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1`, header
    `Authorization: Bearer <token>`, `anthropic-beta: oauth-2025-04-20`,
    User-Agent `claude-cli/<ver> (external, cli)` (thiếu UA thì server từ chối một phần).
    Dùng `seven_day.utilization_precise` (hoặc `utilization`) và `seven_day.resets_at`.
  - `GET https://api.anthropic.com/api/oauth/profile` → `account.email`; chỉ nhận khi
    `account.uuid` khớp tài khoản của token.
  - `config.json` **không** có email dạng đọc được (đã kiểm tra).
- **Đồng bộ:** `%USERPROFILE%\.claude\skills\claude-session-sync\scripts\sync-sessions.ps1`
  - xem trước: `-AllAccounts` (chỉ đọc), áp dụng: `-Mode Apply -AllAccounts -KeepBackups 3`.
  - Mỗi đích in một dòng `=== PLAN for <key> : add A, update U, delete D, conflicts C[, scratch->This computer S] ===`;
    dòng con `DELETE …` và dòng chứa `[CONFLICT: …]`; sau Apply có `APPLIED …`,
    `INTEGRITY OK …` / `INTEGRITY WARNING …`, `Backups: <path>`.
  - Chạy bằng Windows PowerShell 5.1 (`powershell.exe -NoProfile -File`), không dùng
    `-ExecutionPolicy Bypass` (như `Sync-Claude.ps1`, tránh luật của Kaspersky).
  - Mốc "lần sync cuối": `syncedAt` trong `%USERPROFILE%\claude-sessions-backups\sync-state.json`.
- **Môi trường:** không admin; có Kaspersky (đã chặn chuỗi wscript→VBS→PowerShell trước đây).
  Máy có .NET SDK 10 và Windows Desktop runtime 6/7/8/10.

## 6. Các hướng đã cân nhắc

| Hướng | Đánh đổi | Kết quả |
|---|---|---|
| **C# .NET WPF, một file .exe** | Mượt, giao diện hiện đại, tray chuẩn; .NET có sẵn AES-GCM/DPAPI. Exe tự build chưa ký → Kaspersky/SmartScreen có thể hỏi lần đầu. | **Đã chọn** |
| PowerShell + WPF XAML | Hợp kiểu repo, không build; nhưng mở chậm, kém mượt, tray chắp vá, chạy qua `powershell.exe` dễ bị Kaspersky soi. | Bỏ |
| Electron | Đẹp nhất nhưng ~150 MB, nặng RAM — quá tay cho launcher đơn giản. | Bỏ |
| Nhúng 4 Claude thành tab trong một cửa sổ | Vỡ khi Claude cập nhật, lỗi focus/phím tắt. | Bỏ (người dùng chọn Launcher) |

Bố cục: mockup có A (lưới 2×2) và B (danh sách) — người dùng chọn **B**.

## 7. Thiết kế

### 7.1 Giao diện (bố cục B)

```
┌ Claude Launcher ─────────────────────────────── — ☐ ✕ ┐
│ ✳ Chào bạn, mở Claude nào?                             │
│ 4 tài khoản · hạn mức cập nhật lúc 10:32        [↻]    │
│ ┌────────────────────────────────────────────────────┐ │
│ │ (1) Claude 1 [Đang mở]  account1@…   ▓▓▓▓░ 64% T2 14/12 [Chuyển] │
│ │ (2) Claude 2            account2@…   ▓▓▓▓▓ 91% T5 17/12 [Mở]     │
│ │ (3) Claude 3   số từ hôm qua 08:05   ▓░░░░ 12% CN 13/12 [Mở]     │
│ │ (4) Claude 4            claude4@…    ▓░░░░ 27% T2 14/12 [Mở]     │
│ └────────────────────────────────────────────────────┘ │
│ ● Đồng bộ xong · 382 phiên · lần cuối 10:32   [Đồng bộ] │
└────────────────────────────────────────────────────────┘
```

- Phong cách Claude Desktop **hiện tại** (người dùng gửi ảnh 2026-12-11; bảng màu kem/nâu cũ đã lỗi thời): xám trung tính, không ánh nâu.
  Tối: dark bg `#191919`, surface/side `#1F1F1F`, card = bg with 1px border `#303030`, hover `#2A2A2A`, selected `#404040`, input `#303030`, text `#E8E8E8`, muted `#9C9C9C`, accent `#D97757`.
  Sáng: light bg `#FFFFFF`, surface `#F7F7F7`, card = bg with 1px border `#E5E5E5`, hover `#F0F0F0`, selected `#E8E8E8`, text `#1F1F1F`, muted `#737373`, accent `#C96442`.
  Tiêu đề serif (Georgia làm dự phòng cho font Claude vốn không có sẵn), thân chữ
  Segoe UI Variable/Segoe UI. Bo góc 12–14 px, viền mảnh, ít bóng. Mockup tham chiếu:
  `.superpowers/brainstorm/119-1796961104/content/launcher-layout.html`.
- Thanh hạn mức: < 50% xanh, 50–85% cam nhấn, > 85% vàng đậm.
- Đổi sáng/tối theo theme Windows (`AppsUseLightTheme`), tự cập nhật khi đổi.

- **Font** (người dùng yêu cầu 2026-12-11): dùng **Anthropic Sans** (giao diện) và **Anthropic Serif** (lời chào) lấy từ chính bản Claude Desktop đã cài trên máy (`app.asar`), giải nén WOFF2 → TTF lúc chạy vào `%LOCALAPPDATA%\ClaudeLauncher\fonts`. Không đóng gói hay commit font. Không lấy được → Segoe UI / Georgia.
- **Bo góc nhẹ** ở mọi bề mặt: nút/ô nhập/dòng 8, menu thả 10, hộp thoại 12, tag hình viên thuốc.

### 7.2 Profile

- Lưu ở `%LOCALAPPDATA%\ClaudeLauncher\profiles.json`: danh sách `{ name, launchDir, color }`
  theo thứ tự hiển thị; dataDir suy ra lúc chạy theo mục 5 (có thể ghi đè bằng trường
  `dataDir` tuỳ chọn).
- Profile dùng `CLAUDE_CONFIG_DIR` (shortcut chạy qua script launcher) **không hỗ trợ** ở
  bản này; hiện máy không có profile nào như vậy. *(quyết định của người viết)*
- Lần chạy đầu (chưa có file): tự tạo từ các shortcut desktop `Claude*.lnk` trỏ tới
  `claude-desktop.exe` có `--user-data-dir`, sắp theo tên. Không tìm thấy gì → tạo rỗng và
  hướng dẫn chạy `Setup.ps1`.
- Đổi tên/màu, thêm/bớt profile: sửa `profiles.json` bằng tay là đủ cho bản đầu
  (không làm màn hình cài đặt).

### 7.3 Hạn mức và email

- Đọc khi mở launcher, mỗi 15 phút khi cửa sổ đang hiện, và khi bấm nút làm mới.
  Từng profile đọc độc lập, song song; profile lỗi không chặn profile khác.
- Kết quả lưu cache `%LOCALAPPDATA%\ClaudeLauncher\usage-cache.json`:
  `{ dataDir, accountUuid, email, usedPct, resetsAt, readAt }` — **không có token**.
- Token hết hạn / không giải mã được / API lỗi → giữ số cache, hiện "số từ <readAt>";
  chưa từng có số → "chưa đọc được hạn mức · mở Claude này một lần". Ghi lý do vào log.
- Token chỉ nằm trong bộ nhớ trong lúc gọi API, rồi bỏ.

### 7.3b Gói tài khoản *(người dùng yêu cầu 2026-12-11)*

- Mỗi dòng có **badge gói** cạnh tên (ví dụ `Ultra`, `Pro`) — người dùng muốn nhìn ra gói của
  từng profile.
- Nguồn: cùng lệnh `GET /api/oauth/profile` đã gọi để lấy email (không gọi thêm).
  Đã kiểm 2026-12-11 trên máy này:
  - `organization.plan_display_label` = `"Ultra plan"` (Claude 2/3/4) → hiện `Ultra`
    (bỏ hậu tố ` plan`).
  - Không có nhãn → suy từ `organization.organization_type`: `claude_pro` → `Pro`,
    `claude_max` → `Max`, khác → để trống badge. (Claude 1: `claude_pro`, không có nhãn → `Pro`.)
  - **Chỉ hiện tên gói**, không hiện trạng thái gia hạn: `subscription_status` không đáng tin với
    gói mua qua Apple (Claude 1 báo `canceled` dù người dùng vẫn đang gia hạn) — người dùng chốt
    2026-12-11 "chỉ cần biết profile thuộc plan nào".
- Lưu `plan` vào cache hạn mức như email; không đọc được → giữ giá trị cache.

### 7.3c Ẩn thông tin tài khoản *(người dùng yêu cầu 2026-12-11)*

- Nút **con mắt** cạnh dòng phụ ở đầu cửa sổ, kiểu "ẩn số dư" của app ngân hàng.
- Bật ẩn: **email** hiện thành `••••••••@•••••` và **tên tài khoản** (nếu có hiển thị) thành
  `••••••`. Tên profile (`Claude 1`…), badge gói, % hạn mức vẫn hiện.
- Áp dụng cả menu khay và tooltip. Trạng thái ẩn/hiện được **ghi nhớ** (settings.json).
  Mặc định: hiện.

### 7.4 Đồng bộ

- Khi mở launcher: chạy xem trước (chỉ đọc) ở nền → thanh đồng bộ hiện
  **"Đã khớp"** hoặc **"Có N thay đổi chờ"**, kèm lần sync cuối. Đang có Claude mở thì vẫn
  xem trước được (chỉ đọc), nhưng ghi chú số có thể chưa đủ.
- Bấm **Đồng bộ**:
  1. Còn Claude đang mở → hộp thoại: "Claude 1, Claude 4 đang mở. Thoát hết rồi đồng bộ?"
     [Thoát hết và đồng bộ] [Huỷ]. Đồng ý → thoát (7.5), chờ hết tiến trình.
  2. Chạy xem trước → hộp thoại tóm tắt: số thêm/cập nhật/xoá/xung đột; liệt kê tên các
     phiên **bị xoá** và **xung đột** (nếu có). [Áp dụng] [Huỷ]. Không có gì thay đổi → báo
     "Đã khớp" và dừng.
  3. Áp dụng → hiển thị tiến trình → kết quả: INTEGRITY OK/ WARNING, thư mục sao lưu.
     WARNING thì hiện rõ màu đỏ và đường dẫn sao lưu để hoàn tác.
- Có nút "Xem chi tiết" mở toàn bộ output của script (cho lúc cần soi).

### 7.5 Thoát Claude

- Claude đóng cửa sổ là ẩn xuống khay, không thoát hẳn → cần cách thoát thật.
- Thử lần lượt: gửi yêu cầu đóng nhẹ nhàng tới tiến trình chính của profile, chờ tối đa
  ~15 giây; vẫn còn → hỏi "Buộc thoát Claude X?" rồi mới kill cả cây tiến trình.
- **Cách đóng nhẹ nhàng chính xác do người làm tìm** (spike ngắn ở đầu): app có thể có
  menu khay "Quit", phím tắt, hoặc phản hồi `WM_CLOSE`/`WM_ENDSESSION`.

### 7.6 Khay hệ thống và cửa sổ

- Đóng cửa sổ launcher = ẩn xuống khay; thoát hẳn qua menu khay.
- Menu khay: Mở launcher · Claude 1…4 · Đồng bộ · Thoát.
- Chỉ một bản launcher chạy (mở lần hai thì đưa cửa sổ cũ lên).
- **Kéo giãn cửa sổ tự do** (có kích thước tối thiểu để không vỡ bố cục); danh sách co giãn
  theo chiều rộng/cao.
- **Thu phóng giao diện** giống app Claude: `Ctrl +` / `Ctrl −` / `Ctrl 0` và `Ctrl + lăn chuột`,
  các mức 50–200% (bước giống trình duyệt: 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200).
  Phóng to/thu nhỏ toàn bộ nội dung (chữ, thẻ, nút), không chỉ cỡ chữ.
- **Ghi nhớ** vào `%LOCALAPPDATA%\ClaudeLauncher\settings.json` và khôi phục khi mở lại:
  mức thu phóng, kích thước, vị trí, trạng thái phóng to cửa sổ. Nếu vị trí đã lưu nằm ngoài
  màn hình hiện có (rút màn hình phụ) thì đưa cửa sổ về màn hình chính. *(người dùng yêu cầu
  2026-12-11)*

### 7.6b Độ phân giải cao và đổi DPI khi đang chạy *(người dùng yêu cầu 2026-12-11)*

Bối cảnh: người dùng hay remote vào PC này từ máy Mac màn Retina, nên tỉ lệ hiển thị
(DPI) có thể đổi ngay trong lúc launcher đang mở (kết nối lại RDP với độ phân giải khác,
kéo cửa sổ sang màn hình khác). Yêu cầu: **giao diện phải tự thích nghi tức thì, không bao
giờ phải tắt bật lại.**

- Khai báo **Per-Monitor DPI Aware V2** trong `app.manifest`; xử lý sự kiện đổi DPI của WPF
  (`DpiChanged`) để cửa sổ giữ đúng kích thước thực và nội dung vẽ lại sắc nét.
- Khi phiên RDP kết nối lại hoặc cấu hình màn hình đổi (`SystemEvents.DisplaySettingsChanged`,
  `SessionSwitch`): kiểm tra lại DPI, kích thước và vị trí; cửa sổ lọt ra ngoài vùng hiển thị
  thì đưa về trong màn hình.
- Mọi kích thước theo đơn vị độc lập DPI; **icon dạng vector** (Segoe Fluent Icons/Path),
  không dùng ảnh bitmap đơn độ phân giải. Icon khay và icon app dùng `.ico` nhiều kích thước
  (16–256) để luôn nét.
- Bật `UseLayoutRounding`/`SnapsToDevicePixels` để viền 1 px không bị nhoè ở tỉ lệ lẻ
  (125%, 150%, 175%).
- Thu phóng của người dùng (7.6) **nhân thêm** trên DPI hệ thống, không thay thế: 75% ở màn
  200% vẫn là 75% của kích thước đúng.
- Kích thước cửa sổ lưu theo đơn vị độc lập DPI, để mở lại ở màn có DPI khác vẫn đúng tỉ lệ.
- Kiểm tay: 100/125/150/200/250%; kéo cửa sổ giữa 2 màn hình khác DPI; ngắt rồi kết nối lại
  RDP từ Mac Retina khi launcher đang mở; zoom 75% trong lúc đó.
- Không tự chạy cùng Windows (có thể thêm sau).

### 7.7 Mã nguồn, build, cài

- Code ở `launcher/` trong repo này; .NET 8 (LTS) `net8.0-windows`, WPF (+ WinForms
  `NotifyIcon` cho khay nếu tiện). Framework-dependent, publish một file .exe.
- Build: script `launcher/Build-Launcher.ps1` chạy `dotnet publish` **trên máy dev** (máy này
  có sẵn .NET SDK 10), ra `dist\ClaudeLauncher.exe` (đã nằm trong `.gitignore`). Không đưa
  .NET SDK vào bước cài. *(quyết định của người viết)*
- Cài: script riêng `launcher/Install-Launcher.ps1` chép exe đã build vào
  `%USERPROFILE%\ClaudeProfiles\bin\`, tạo shortcut desktop **Claude Launcher** dùng
  `bin\claude.ico`. **Không sửa `Setup.ps1`** để khỏi đụng phần alias đang làm dở trên nhánh
  `feature/alias-shortcut`. Giữ nguyên các shortcut cũ. *(quyết định của người viết)*
- Launcher chỉ cần alias `claude-desktop.exe` có trên máy (đã có), không phụ thuộc code
  alias chưa merge. Thiếu alias → báo lỗi rõ ràng trên dòng profile.
- Không cần admin. Log ở `%LOCALAPPDATA%\ClaudeLauncher\launcher.log` (không token).
- Cập nhật CLAUDE.md/README: thêm `launcher/` vào Layout, ghi rằng phần này là C#.
- Làm trên nhánh `feature/claude-launcher` tách từ `origin/develop` (chưa có `develop`
  local), PR về `develop`. Không đụng các thay đổi chưa commit của `feature/alias-shortcut`.

### 7.8 Rủi ro Kaspersky — kiểm tra trước tiên

- Exe tự build, chưa ký, làm hai việc mà phần mềm bảo vệ hay soi: chạy `powershell.exe`
  (để sync) và giải mã token của app khác rồi gửi lên mạng (kiểu infostealer).
- Đã biết trên máy này: shortcut chạy `powershell.exe` hiện cửa sổ (Sync) và tool
  `claude-usage-report` (PowerShell giải mã token Desktop, gọi api.anthropic.com) **chạy được**;
  chuỗi wscript→VBS→PowerShell **bị chặn**.
- Bước đầu của kế hoạch là **spike**: exe tối giản làm đúng 2 việc trên, chạy dưới Kaspersky.
- Nếu bị chặn: **người dùng tự thêm ngoại lệ cho `ClaudeLauncher.exe` trong Kaspersky**
  (đã đồng ý 2026-12-11). Launcher/installer **không** tự đụng cài đặt bảo mật; khi phát hiện
  bị chặn (tiến trình con bị kill, lỗi truy cập) thì hiện thông báo kèm đường dẫn exe và
  hướng dẫn ngắn để người dùng thêm ngoại lệ. README ghi bước này.
- Exe nên ở đường dẫn cố định (`%USERPROFILE%\ClaudeProfiles\bin\ClaudeLauncher.exe`) để
  ngoại lệ không mất khi build lại.

## 8. Phần để người làm tự quyết

- Cấu trúc MVVM/thư viện nhỏ (nếu có) miễn không thêm phụ thuộc nặng; icon nhỏ dùng
  Segoe Fluent Icons.
- Cách đọc output script (parse dòng `=== PLAN` hiện tại, hoặc thêm cờ `-Json` có tính chất
  cộng thêm vào `sync-sessions.ps1` — nếu thêm thì chạy lại `test-sync.ps1`).
- Cách đóng Claude nhẹ nhàng (7.5).
- Hoạt ảnh nhỏ, khoảng cách, cỡ chữ chi tiết theo tinh thần mockup.
- Kiểm thử: phần parse output, giải mã token (với dữ liệu giả), cache — có test; phần
  GUI kiểm tay theo checklist.
