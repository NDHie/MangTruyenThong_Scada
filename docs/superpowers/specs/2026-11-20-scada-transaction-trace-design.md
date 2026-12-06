# Thiết kế Kỹ thuật: Nâng cấp SCADA theo hướng Truy vết – Giải thích – Đo đạc – Tái hiện Giao dịch (`ScanTransaction`) và Đồng bộ 100% với Báo cáo

- **Ngày thiết kế**: 2026-11-20
- **Đề tài**: *Thiết kế phần mềm điều khiển SCADA cho mô hình mạng truyền thông công nghiệp đa giao thức phục vụ đào tạo và nghiên cứu*
- **Tài liệu gốc đối chiếu**:
  - `docs/SCADA_NangCap_Context_Agent.md`
  - `tao_bao_cao.py` / `bao-cao.docx`

---

## 1. Mục đích & Lý do (Intent & Why)

Phần mềm SCADA hiện tại (`Mang-truyen-thong_v0`) đã thực hiện tốt việc kết nối, điều khiển và giải mã trên từng kênh riêng lẻ (PLC FX5U qua SLMP 3E Binary `:5007`, Datalogic Matrix 220 qua TCP `:51236` & `:1000`, ESP32 Sniffer RS-485 & RS-422 qua UART `921600 bps`, ESP32 Gateway W5500 + Switch Mirroring SharpPcap). Tuy nhiên, dữ liệu giữa các kênh còn rời rạc, chưa có khóa liên kết giao dịch, ghép ảnh camera còn dựa vào trạng thái toàn cục dễ lệch khi thiếu/trễ ảnh, đo độ trễ mới ở mức end-to-end camera, và chưa có cơ chế ghi/phát lại phiên thu (Replay) ngoại tuyến để kiểm thử hồi quy và phục vụ đào tạo.

Bản thiết kế này nâng cấp phần mềm SCADA theo **4 hướng nghiên cứu đã chốt (E1–E4)** xoay quanh đơn vị trung tâm **`ScanTransaction`**, đặt trong **một Tab riêng trên Sidebar ("Truy Vết Giao Dịch & Độ Trễ")**, đồng thời cập nhật khung báo cáo (`tao_bao_cao.py` → `bao-cao.docx`) để **mã nguồn, giao diện, bài kiểm thử và quyển báo cáo tương đồng 100%**.

---

## 2. Mục tiêu, Phi mục tiêu và Ranh giới Trung thực (Goals, Non-Goals & Anti-Goals)

### 2.1. Mục tiêu (Goals)
1. **E1 — Quản lý giao dịch camera & Timeline đa nguồn (`ScanTransaction`)**:
   - Điều phối tập trung mọi yêu cầu chụp Matrix 220 (`CameraTransactionCoordinator`), đảm bảo tại một thời điểm chỉ có tối đa 1 giao dịch camera đang hoạt động.
   - Chặn tranh chấp giữa chu kỳ tự động (`D751 = 1`), trigger tay và benchmark; tách biệt kết quả đến muộn sau timeout (`LateResult`); sửa quy tắc ghép ảnh JPEG theo cửa sổ giao dịch (hỗ trợ ảnh đến trước/sau mã, hết hạn chờ đánh dấu `Missing`, ảnh không thuộc giao dịch nào đánh dấu `Unassigned`).
   - Hiển thị Timeline các mốc của giao dịch chính (`A → B → C → D → E → F` và nhánh ảnh `B → I`) tách biệt với vùng **"Bản tin truyền thông bối cảnh"** (các gói RS-485, RS-422, Ethernet quan sát được trong cửa sổ thời gian quanh giao dịch).
2. **E2 — Chuẩn hóa Hồ sơ ngữ nghĩa, Chất lượng 4 chiều & Quy tắc chẩn đoán**:
   - Chuẩn hóa hồ sơ tag (`SemanticTagProfile`) cho biến tần Delta VFD-EL, vùng nhớ giao tiếp PLC FX5U (`D750..D789`, `D800..D826`, `D2500`, `M4550..M4573`), và TK4S (hồ sơ thử nghiệm), truy vết rõ nguồn manual / register map và phiên bản hồ sơ.
   - Tách chất lượng dữ liệu thành 4 chiều độc lập:
     1. `FrameValidity` (Hợp lệ cấu trúc/CRC/độ dài)
     2. `Interpretability` (Có/không có hồ sơ ngữ nghĩa khớp)
     3. `Freshness` (Độ mới theo quan sát tại SCADA; lưu ý cache Gateway ESP32 không khai báo tuổi dữ liệu nên đánh dấu `GatewayCachedUnknownAge` thay vì `FreshFromDevice`)
     4. `CorrelationCertainty` (`DirectTransaction` vs `ContextWindowOnly` vs `Unassigned`)
   - Hiện thực bộ quy tắc chẩn đoán định lượng, có thể kiểm thử tự động (`DiagnosticRuleEngine`).
3. **E3 — Phân rã độ trễ theo mốc quan sát tại SCADA (`LatencyProfilerService`)**:
   - Đo bằng đồng hồ đơn điệu (`Stopwatch` ticks → ms) cho các đoạn `A→B`, `B→C`, `C→D`, `D→E`, `A→F` (khi khởi tạo từ `D751` và quan sát được PLC hạ `D751`) và `B→I` (nhánh ảnh JPEG), kèm ghi nhận riêng thời gian giữ cờ tối thiểu (`HoldTimeMs`).
   - Tính thống kê mẫu (`Count`, `SuccessCount`, `TimeoutCount`, `ErrorCount`, `IncompleteCount`, `Min`, `Avg`, `Median/P50`, `P95`, `Max`; `P99` kèm chú thích kích thước mẫu `N`) và xuất CSV/JSON phục vụ Chương 5.
4. **E4 — Adapter sự kiện tối thiểu & Ghi/Phát lại phiên thu bằng File (`manifest.json + events.jsonl + images/`)**:
   - Định nghĩa hợp đồng nguồn phát sự kiện chung (`IEventSourceAdapter` + `UnifiedObservedEvent`) bọc quanh các service hiện có mà không ép các nguồn chỉ đọc (Sniffer) phải có `WriteAsync`.
   - Ghi phiên thu ra thư mục chuẩn (`manifest.json`, `events.jsonl` giữ nguyên `RawBytes` / `RmtDurations` / `RmtLevels`, và thư mục con `images/*.jpg`).
   - Phát lại phiên thu ngoại tuyến (`FileReplayEventSource` + `SessionReplayService`) đi qua cùng pipeline giải mã/timeline/profiler/chẩn đoán, hiển thị rõ nhãn `REPLAY MODE` trên UI và **khóa cứng mọi lệnh ghi xuống thiết bị thật**.
5. **Đồng bộ 100% với `tao_bao_cao.py` / `bao-cao.docx`**:
   - Cập nhật Mục 2.3, 2.5, 2.6 (chuyển mô tả lưu trữ chính sang cấu trúc phiên thu file `manifest.json + events.jsonl + images/`, giữ chú thích lịch sử `SQLiteLoggerService`), Mục 3.3, 3.5, 3.6, 3.7, 3.8, Mục 4.5 (Hình 4.5), Mục 4.6 (Hình 4.6) và các bảng Chương 5 trong `tao_bao_cao.py` rồi chạy lại để sinh `bao-cao.docx` khớp hoàn toàn với code.

### 2.2. Phi mục tiêu & Giới hạn công khai (Non-Goals & Anti-Goals)
- **Không** viết lại các driver giao tiếp đang chạy ổn định (`SlmpTcpIoService`, `PlcEthernetSyncService`, `Matrix220Service`, `Rs485RmtService`, `Rs422DemuxService`, `EthernetSnifferService`).
- **Không** khẳng định các bản tin RS-485/RS-422/Ethernet trong cửa sổ bối cảnh có quan hệ nhân quả trực tiếp với sản phẩm đang quét.
- **Không** gọi mốc `F` (quan sát PLC hạ `D751`) hay `A→F` là "thời gian chấp hành vật lý từ cảm biến đến xy lanh".
- **Không** đòi hỏi sửa đổi firmware ESP32 Sniffer hay chương trình ladder PLC mới chạy được 4 hướng E1–E4.

---

## 3. Các Phương án Đã Cân nhắc (Approaches)

| Phương án | Mô tả | Đánh đổi | Quyết định |
|---|---|---|---|
| **1. Non-invasive Coordinator + Event Tap quanh Service hiện có** | Giữ nguyên tầng giao thức cũ; đặt `CameraTransactionCoordinator` điều phối camera; bọc sự kiện các nguồn qua `IEventSourceAdapter`; ghi/phát lại thư mục phiên thu; hiển thị trên Tab riêng ở Sidebar. | An toàn tuyệt đối cho các chức năng đã chạy trên sa bàn; dễ kiểm thử tự động; sửa tối thiểu vào class cũ. | **Đã chọn** (User phê duyệt). |
| **2. Viết lại toàn bộ Service cũ sang `IProtocolAdapter` thuần nhất** | Thay thế toàn bộ luồng dữ liệu của các tab cũ bằng pipeline mới. | Rủi ro làm gãy giao tiếp COM/TCP thực tế trong tuần cuối. | Loại. |
| **3. Chỉ gom log từ ObservableCollection trên UI** | Đọc các danh sách 100–300 phần tử trên ViewModel để vẽ Timeline. | Không sửa được lỗi ghép ảnh/tranh chấp camera, mất dữ liệu khi đầy bảng UI. | Loại. |

---

## 4. Thiết kế Chi tiết các Thành phần

### 4.1. Miền đồng hồ & Mô hình Sự kiện Chung (`Models/Tracing/`)

1. **`ISessionClock` & `SessionClock`** (`Services/Tracing/SessionClock.cs`):
   - Khi khởi tạo ứng dụng hoặc bắt đầu phiên thu mới, chốt `SessionStartUtc = DateTimeOffset.UtcNow` và `Stopwatch.GetTimestamp()`.
   - Cung cấp:
     - `UtcNow`: `DateTimeOffset` (dùng để hiển thị và tra cứu lịch sử).
     - `ElapsedMicroseconds` / `ElapsedMilliseconds`: `long` / `double` đơn điệu từ `Stopwatch` (dùng duy nhất cho mọi phép trừ khoảng thời gian và độ trễ E3).
2. **`UnifiedObservedEvent`** (`Models/Tracing/UnifiedObservedEvent.cs`) — tương ứng **Bảng 2.2** trong báo cáo:
   - `SessionId` (`string`)
   - `EventId` (`long`, tăng đơn điệu bằng `Interlocked.Increment`)
   - `Source` (`string`: `"SLMP_PLC"`, `"CAMERA_CTRL"`, `"CAMERA_IMAGE"`, `"SNIFFER_RS485"`, `"SNIFFER_RS422"`, `"SNIFFER_ETH"`, `"COORDINATOR"`)
   - `EventType` (`string`: `"PLC_SNAPSHOT"`, `"D751_RISING"`, `"D751_FALLING"`, `"CAM_TRIGGER_TX"`, `"CAM_RESULT_RX"`, `"CAM_IMAGE_RX"`, `"PLC_RESULT_WRITE_START"`, `"PLC_RESULT_WRITE_ACK"`, `"RS485_FRAME"`, `"RS422_FRAME"`, `"ETH_PACKET"`, `"DIAGNOSTIC_ALERT"`)
   - `TransactionId` (`string?`: ví dụ `"TXN-0001"` nếu thuộc giao dịch chính; `null` nếu là sự kiện bối cảnh độc lập)
   - `CorrelationRole` (`string`: `"PrimaryTransaction"` | `"ContextWindow"` | `"Unassigned"` | `"LateOrRejected"`)
   - `ScadaTimestampUtc` (`DateTimeOffset`)
   - `MonotonicUs` (`long`: micro-giây đơn điệu từ đầu phiên)
   - `CaptureTimestampUtc` (`DateTimeOffset?`: có giá trị với `SharpPcap` `PacketTimestamp`, `null` với ESP32 Sniffer vì firmware không gửi timestamp)
   - `CaptureTimestampKind` (`string`: `"ScadaObserved"` | `"NpcapDriver"` | `"ReplayRecorded"`)
   - `Quality` (`DataQualityBadge`: chứa 4 trục chất lượng)
   - `RawBytesHex` (`string?`), `RmtDurations` (`int[]?`), `RmtLevels` (`byte[]?`), `ImageRelativePath` (`string?`)
   - `Summary` (`string`) và `SemanticTags` (`List<SemanticTagValue>`)

### 4.2. Bộ điều phối Giao dịch Camera & Ghép ảnh (`CameraTransactionCoordinator`)

Đặt tại `Services/Tracing/CameraTransactionCoordinator.cs`, quản lý vòng đời **`ScanTransaction`** (`Models/Tracing/ScanTransaction.cs`):

1. **Nguồn khởi tạo (`TransactionOrigin`)**:
   - `PlcAutoD751`: Khi `PlcEthernetSyncService` phát hiện sườn lên `D751 == 1` ở trạng thái `Idle`.
   - `ManualScada`: Khi người dùng bấm nút *"Quét & Gửi PLC"* hoặc *"Trigger"* thủ công.
   - `Benchmark`: Khi chạy kiểm thử N lần. (Khi `IsBenchmarkMode == true`, bộ điều phối khóa không nhận `PlcAutoD751` hoặc đánh dấu xung đột rõ ràng; khi đang chạy `PlcAutoD751`, nút Benchmark và Trigger tay bị từ chối rõ ràng với sự kiện `TRIGGER_REJECTED_BUSY`).
2. **Các trạng thái của `ScanTransaction`**:
   - `Created` (Mốc **A** nếu từ `D751`) → `TriggerSent` (Mốc **B**) → `WaitingBarcode` → `BarcodeReceived` (Mốc **C**) / `TimedOut` → `WritingPlc` (Mốc **D**) → `PlcWriteCompleted` (Mốc **E**: nhận phản hồi SLMP `EndCode == 0x0000` của thao tác ghi bit `M4555`/`M4556` kết thúc chuỗi ghi kết quả) → `WaitingPlcClear` → `CompletedPlcCleared` (Mốc **F**: quan sát `D751` về `0`) hoặc `CompletedHoldElapsed` (với trigger tay / hoặc khi `D751` timeout chờ hạ).
3. **Cơ chế chống kết quả muộn (`LateResult`)**:
   - Mỗi giao dịch có thời hạn chờ mã `BarcodeTimeoutMs = 3000 ms`.
   - Khi quá hạn `3000 ms`, giao dịch hiện tại chốt trạng thái `TimedOut`, ghi kết quả `NG` (`D800 = 1, M4556 = 1`) về PLC, và chuyển cửa sổ thu sang trạng thái canh gác (`Cooldown / NeedResyncWindow` trong `500 ms` hoặc nếu có bản tin mã đến khi không có giao dịch `WaitingBarcode`).
   - Mọi bản tin mã đến khi không có giao dịch ở trạng thái `WaitingBarcode` (hoặc đến ngay sau một giao dịch vừa `TimedOut`) được ghi nhận thành sự kiện `LATE_OR_UNSOLICITED_BARCODE`, **tuyệt đối không gán cho giao dịch kế tiếp**.
4. **Quy tắc ghép ảnh JPEG (`ImageMatchStatus`)**:
   - Mỗi `ScanTransaction` có cửa sổ ghép ảnh `[T_B - 200 ms, T_C + ImageWaitWindowMs]` (mặc định `ImageWaitWindowMs = 1500 ms` sau khi nhận mã hoặc sau trigger).
   - Trạng thái ảnh của giao dịch chỉ nhận một trong các giá trị minh bạch:
     - `WaitingImage`: Đang trong thời hạn chờ ảnh.
     - `MatchedInTransactionWindow`: Nhận được đúng 1 ảnh JPEG trong cửa sổ của giao dịch đang hoạt động (dù ảnh đến trước hay sau bản tin mã trên TCP `:1000` vs `:51236`), ghi nhận mốc **I** (`MonotonicUs`).
     - `AmbiguousMultipleImages`: Có >1 ảnh rơi vào cùng cửa sổ giao dịch.
     - `MissingImageTimeout`: Hết hạn `ImageWaitWindowMs` mà không có ảnh → đóng cửa sổ nhận ảnh của giao dịch đó (**không** để mở vô thời hạn nhằm tránh lấy nhầm ảnh của lượt quét sau).
   - Nếu một ảnh JPEG tới khi không có giao dịch nào đang mở cửa sổ chờ ảnh → tạo sự kiện `CAMERA_IMAGE` với `ImageMatchStatus = UnassignedImage` ("Ảnh chưa xác định giao dịch").

### 4.3. Dữ liệu Bối cảnh, Hồ sơ Ngữ nghĩa 4 chiều & Chẩn đoán (E1 + E2)

1. **Cửa sổ Bản tin Bối cảnh (`ContextWindowFilter`)**:
   - Khi người dùng chọn một `ScanTransaction` (hoặc khi giao dịch hoàn tất), hệ thống lấy các sự kiện `SNIFFER_RS485`, `SNIFFER_RS422`, `SNIFFER_ETH` và `SLMP_PLC` (ngoài các mốc bắt tay chính) nằm trong khoảng `[T_start - ContextPaddingMs, T_end + ContextPaddingMs]` (mặc định `ContextPaddingMs = 500 ms`, có thể chỉnh `200..2000 ms` trên UI).
   - Mọi bản tin này có `CorrelationRole = "ContextWindow"` và hiển thị dưới tiêu đề: **"Bản tin quan sát được trong khoảng thời gian giao dịch (Dữ liệu bối cảnh — không mặc định thuộc cùng sản phẩm)"**.
2. **Hồ sơ Ngữ nghĩa (`SemanticTagRegistry` — mở rộng từ `ModbusDeviceProfile` & `PlcEthernetRegisterMap`)**:
   - Chuẩn hóa danh mục tag có đầy đủ metadata cho **Bảng 3.3 & Phụ lục B**:
     - `TagId`, `DisplayName`, `Role` (`Command` / `Setpoint` / `Actual` / `Status` / `ErrorCode`), `DeviceName`, `SourceAddress` (ví dụ `0x2103` trên VFD), `PlcIntermediateAddress` (ví dụ `D782`), `DataType`, `ByteWordOrder`, `Scale`, `Offset`, `Unit`, `ValidRangeText`, `ReferenceSource` (ví dụ `"Delta VFD-EL Manual Ch.4 §3.5 p.4-80 & Mapping_List.xlsx"`), `ProfileVersion` (`"1.0"`).
   - Hỗ trợ nạp/xuất danh mục profile ra JSON (`profiles/device_profiles.v1.json`) để chứng minh khả năng thêm hồ sơ thiết bị bằng dữ liệu cấu hình cho **Mục 4.7 & Bảng 5.6**.
3. **Chất lượng dữ liệu 4 chiều (`DataQualityBadge`)**:
   - `FrameValidity`: `Valid` | `CrcError` | `ChecksumError` | `MalformedLength`
   - `Interpretability`: `FullProfile` | `StructuralOnlyNoProfile` | `RawOnly`
   - `Freshness`: `LiveUpdated` | `StaleObserved` (quá ngưỡng `StaleThresholdMs`, ví dụ `3000 ms` không có mẫu mới) | `GatewayCachedUnknownAge` (dành cho dữ liệu đọc qua Modbus TCP `:502` của ESP32 Gateway vì firmware trả từ RAM cache mà không kèm tuổi dữ liệu)
   - `CorrelationCertainty`: `PrimaryTransaction` | `ContextTimeWindow` | `Unassigned`
4. **Quy tắc Chẩn đoán (`DiagnosticRuleEngine` — Mục 3.8)**:
   - `RULE-01 (FRAME_INTEGRITY)`: Khung lỗi CRC/Checksum/độ dài → đánh dấu `FrameValidity = CrcError/Malformed`, giữ nguyên giá trị kỹ thuật tin cậy gần nhất, phát cảnh báo `Warning`.
   - `RULE-02 (UNMAPPED_REGISTER)`: Địa chỉ/Slave chưa có trong profile → `Interpretability = StructuralOnlyNoProfile`, chỉ hiển thị giá trị thô (Hex/Dec), không suy đoán đơn vị.
   - `RULE-03 (STALE_OBSERVATION)`: Tag đang theo dõi không có bản cập nhật hợp lệ quá `StaleThresholdMs` (`3000 ms`) → chuyển `Freshness = StaleObserved`.
   - `RULE-04 (CAM_TIMEOUT)`: Giao dịch camera quá `3000 ms` không nhận được mã → cảnh báo `Error`, ghi nhận mẫu timeout.
   - `RULE-05 (IMAGE_MISSING_OR_UNASSIGNED)`: Giao dịch kết thúc với `MissingImageTimeout` hoặc xuất hiện `UnassignedImage` / `LateResult` → cảnh báo `Warning`.
   - `RULE-06 (PLC_D751_CLEAR_TIMEOUT)`: Sau khi bật `M4555`/`M4556` quá `max(5000 ms, holdMs * 5)` mà PLC chưa hạ `D751` về `0` → cảnh báo `Error` ("PLC chưa hạ yêu cầu D751 trong thời gian chờ quy định").

### 4.4. Bộ Đo & Phân rã Độ trễ (`LatencyProfilerService` — E3)

Cho mỗi `ScanTransaction`, tính bằng micro-giây đơn điệu rồi quy ra mili-giây (`ms`, 2 chữ số thập phân):
- `dAB_ms = (T_B - T_A) / 1000.0` (Chỉ có khi `Origin == PlcAutoD751`: từ lúc SCADA phát hiện `D751=1` đến lúc bắt đầu gửi `'T'`).
- `dBC_ms = (T_C - T_B) / 1000.0` (Từ lúc gửi `'T'` đến khi nhận đủ bản tin mã trên cổng `51236`).
- `dCD_ms = (T_D - T_C) / 1000.0` (Thời gian SCADA phân loại mã & chuẩn bị mảng word trước khi gọi ghi SLMP).
- `dDE_ms = (T_E - T_D) / 1000.0` (Từ lúc bắt đầu ghi kết quả xuống PLC đến khi nhận phản hồi SLMP `EndCode == 0x0000` của lệnh ghi cờ `M4555`/`M4556`).
- `dAF_ms = (T_F - T_A) / 1000.0` (Toàn giao dịch quan sát tại SCADA từ khi thấy `D751=1` đến khi quan sát `D751=0`; tách riêng `ConfiguredHoldTimeMs` để không nhầm thời gian giữ cờ với thời gian xử lý của PLC).
- `dBI_ms = (T_I - T_B) / 1000.0` (Nhánh ảnh JPEG từ lúc gửi `'T'` đến khi nhận xong frame JPEG hợp lệ trên cổng `1000`).

**Thống kê tổng hợp (`LatencySegmentStats`)**:
- Cho từng đoạn (`A→B`, `B→C`, `C→D`, `D→E`, `A→F`, `B→I`): tính `SampleCount`, `MinMs`, `AvgMs`, `MedianMs (P50)`, `P95Ms`, `MaxMs` (theo phương pháp nearest-rank / linear interpolation công khai trong code), cùng bộ đếm `TotalTransactions`, `SuccessCount`, `TimeoutCount`, `MissingImageCount`, `LateResultCount`.
- Xuất trực tiếp ra file CSV (`latency_samples.csv` và `latency_summary.csv`) khớp đúng các cột của **Bảng 5.4** trong báo cáo.

### 4.5. Hợp đồng Nguồn Sự kiện, Ghi phiên & Replay ngoại tuyến (E4)

1. **Hợp đồng `IEventSourceAdapter`** (`Services/Tracing/IEventSourceAdapter.cs`):
   ```csharp
   public interface IEventSourceAdapter
   {
       string SourceName { get; }
       bool IsReplaySource { get; }
       bool IsRunning { get; }
       event EventHandler<UnifiedObservedEvent>? EventObserved;
   }
   ```
   - Các adapter bọc nhẹ quanh service thật: `PlcSlmpEventSourceAdapter`, `Matrix220EventSourceAdapter`, `Rs485SnifferEventSourceAdapter`, `Rs422SnifferEventSourceAdapter`, `EthernetSnifferEventSourceAdapter`.
   - Nguồn phát lại: `FileReplayEventSourceAdapter` (cài đặt cùng `IEventSourceAdapter`, `IsReplaySource = true`).
2. **Định dạng lưu phiên thu trên đĩa (`SessionRecorderService`)**:
   - Thư mục phiên: `Sessions/Session_yyyyMMdd_HHmmss/`
     - `manifest.json`: `SessionId`, `StartTimeUtc`, `EndTimeUtc`, `AppVersion`, `ProfileVersion`, cấu hình kết nối (IP/Port/COM/Baud), tổng số sự kiện nhận/ghi/bỏ qua (`EventsReceived`, `EventsRecorded`, `EventsDropped`), tổng số giao dịch.
     - `events.jsonl`: mỗi dòng là 1 JSON của `UnifiedObservedEvent` (bao gồm `RawBytesHex`, `RmtDurations`, `RmtLevels`, `ImageRelativePath`).
     - `images/`: chứa `TXN-0001.jpg`, `UNASSIGNED-0002.jpg`, ...
   - Hàng đợi ghi bất đồng bộ có giới hạn (`BoundedChannel` dung lượng `4096` sự kiện, `FullMode = DropWrite` kèm tăng bộ đếm `DroppedEventCount` đúng như **Mục 2.4** của báo cáo).
3. **Phát lại ngoại tuyến an toàn (`SessionReplayService`)**:
   - Đọc `manifest.json` + `events.jsonl` + `images/`.
   - Khi bật chế độ Replay:
     - Hiển thị banner rõ ràng `CHẾ ĐỘ PHÁT LẠI NGOẠI TUYẾN (OFFLINE REPLAY — KHÔNG GỬI LỆNH THIẾT BỊ)`.
     - Đưa các `UnifiedObservedEvent` (hoặc tái giải mã từ `RawBytesHex` / `RmtDurations` qua `ModbusDeepAnalyzer`, `PulseDecoderService`, `ProtocolParserService`) vào `TransactionTraceService`, `LatencyProfilerService` và `DiagnosticRuleEngine`.
     - Tuyệt đối không gọi `SlmpTcpIoService.Write*`, `Matrix220Service.TriggerAsync`, hay `SerialPort.Write`.

### 4.6. Thiết kế Giao diện Tab mới trên Sidebar (`TransactionTraceView` & `TransactionTraceViewModel`)

- **Vị trí trên Sidebar (`MainWindow.xaml` & `MainViewModel.cs`)**:
  - Thêm nút điều hướng **"Truy Vết Giao Dịch & Độ Trễ"** (`SubTitle: "Timeline A→F • Ngữ nghĩa • Replay"`) ngay trong nhóm vận hành/phân tích để chuyển sang `TransactionTraceViewModel`.
- **Bố cục màn hình gồm 3 khu vực rõ ràng (hỗ trợ chụp trực tiếp Hình 4.5 và Hình 4.6)**:
  1. **Thanh điều khiển Phiên thu & Replay (Top Bar)**:
     - Trạng thái chế độ (`LIVE OBSERVATION` vs `OFFLINE REPLAY`), nút `Bắt đầu Ghi phiên` / `Dừng & Lưu phiên`, nút `Mở Phiên Replay...`, nút `Tạo Phiên Mẫu Kiểm Chứng` (sinh dữ liệu kiểm chứng hoặc chạy kịch bản), nút `Xuất CSV Độ trễ & Giao dịch`, bộ đếm `Nhận / Đã ghi / Bị bỏ (Drop)`.
  2. **Chế độ xem 1 — Timeline Liên kết Sự kiện & Truy vết Giao dịch (khớp Hình 4.5)**:
     - *Cột trái*: Danh sách `ScanTransaction` (`TXN-ID`, Nguồn `PLC D751 / Manual / Benchmark`, Mã vạch, Loại mã, Trạng thái ảnh `Matched / Missing / Unassigned`, Tổng thời gian `A→E` / `A→F`, Trạng thái `OK / NG / Timeout`).
     - *Cột giữa*: Sơ đồ các mốc của giao dịch đang chọn (`A: D751=1` → `B: Trigger 'T'` → `C: Barcode Rx` → `D: Ghi PLC` → `E: SLMP Ack` → `F: D751=0` và nhánh `B → I: Ảnh JPEG`) kèm ảnh chụp + bounding box (hoặc nhãn giải thích vì sao thiếu ảnh/chưa xác định) và chi tiết dữ liệu gốc (`Raw Hex` / `Word D800..D820`).
     - *Cột phải*:
       - Bảng **"Bản tin quan sát được trong khoảng thời gian này (Dữ liệu bối cảnh RS-485 / RS-422 / Ethernet)"** kèm bộ chọn cửa sổ `±500 ms`.
       - Chi tiết **Diễn giải ngữ nghĩa & 4 chiều chất lượng** (`Hợp lệ khung`, `Khả năng diễn giải Profile`, `Độ mới tại SCADA`, `Độ chắc chắn liên kết`) + nguồn manual đối chiếu của bản tin đang chọn.
  3. **Chế độ xem 2 — Bảng Phân rã Độ trễ, Hồ sơ Tag & Cảnh báo Chẩn đoán (khớp Hình 4.6)**:
     - Bảng thống kê phân rã độ trễ theo đoạn (`A→B`, `B→C`, `C→D`, `D→E`, `A→F`, `B→I`) với đầy đủ cột: `Số mẫu`, `Min (ms)`, `Trung bình (ms)`, `Trung vị / P50 (ms)`, `P95 (ms)`, `Max (ms)` và biểu đồ phân bố (`ScottPlot`).
     - Bảng danh sách **Cảnh báo Chẩn đoán (`RULE-01..06`)** và bảng **Hồ sơ Ngữ nghĩa Thiết bị (`SemanticTagRegistry`)** có nút nạp/xuất JSON.

### 4.7. Đồng bộ với `tao_bao_cao.py` và `bao-cao.docx`

Cập nhật trực tiếp trong `tao_bao_cao.py` rồi sinh lại `bao-cao.docx`:
- **Mục 2.3 & Bảng 2.2**: Cập nhật chữ ký `IEventSourceAdapter` (chỉ đọc sự kiện quan sát được, tách riêng lệnh điều khiển thật) và các trường của `UnifiedObservedEvent` (`SessionId`, `EventId`, `ScadaTimestampUtc`, `MonotonicUs`, `Source`, `EventType`, `TransactionId`, `CorrelationRole`, `Quality`).
- **Mục 2.5**: Mô tả rõ đồng hồ kép (`DateTimeOffset.UtcNow` + `Stopwatch` monotonic) và 4 chiều chất lượng dữ liệu (`FrameValidity`, `Interpretability`, `Freshness`, `CorrelationCertainty`).
- **Mục 2.6 & Bảng 2.3**: Đổi từ mô tả phụ thuộc SQLite sang **Lưu trữ phiên thu dựa trên tệp (`manifest.json`, `events.jsonl`, `images/`) và cơ chế Replay ngoại tuyến** (vẫn ghi nhận `SQLiteLoggerService` như module lưu cục bộ kênh RS-485).
- **Mục 3.6, 3.7, 3.8 & Chương 4 (Mục 4.5, 4.6), Chương 5 (Bảng 5.2, 5.3, 5.4, 5.6)**: Đồng bộ hoàn toàn tên mốc `A..F`, `I`, quy tắc ghép ảnh, nhãn bản tin bối cảnh và số lượng unit test thực tế trong `MangTruyenThong.SlmpTests`.

---

## 5. Kế hoạch Kiểm chứng Tự động (`MangTruyenThong.SlmpTests`)

Bổ sung các nhóm test mới vào `MangTruyenThong.SlmpTests/Program.cs` (giữ nguyên 122 assertions hiện có và thêm test cho E1–E4):
1. **Group 9 — `CameraTransactionCoordinator` & Ghép ảnh (E1 / Bảng 5.3)**:
   - Chu kỳ chuẩn `D751=1` → Trigger → Mã → Ảnh đến sau mã → Ghi PLC → `D751=0` (đủ mốc `A..F`, `I`).
   - Ảnh đến trước mã trong cửa sổ hợp lệ → vẫn ghép đúng `MatchedInTransactionWindow`.
   - Giao dịch thiếu ảnh (`MissingImageTimeout`) → khi lượt quét sau có ảnh mới, ảnh mới **không** bị gán ngược vào giao dịch cũ.
   - Kết quả mã đến muộn sau timeout (`LateResult`) → bị cô lập thành sự kiện `LateOrRejected`, **không** gán sang giao dịch kế tiếp.
   - Trigger tay / Benchmark khi đang có giao dịch `D751` bận → bị từ chối rõ ràng (`TRIGGER_REJECTED_BUSY`).
2. **Group 10 — Hồ sơ Ngữ nghĩa, Chất lượng 4 chiều & Chẩn đoán (E2 / Bảng 5.2)**:
   - Giải mã tag Delta VFD (`0x2103` → `Hz`, `0x2104` → `A`), vùng nhớ PLC (`D781..D783`), TK4S (`0x03E8` → `°C`) kèm nguồn manual.
   - Khung sai CRC → `FrameValidity = CrcError`, `RULE-01` kích hoạt, không ghi đè giá trị tin cậy.
   - Thanh ghi lạ không có profile → `Interpretability = StructuralOnlyNoProfile`, `RULE-02` kích hoạt.
   - Quá hạn cập nhật → `Freshness = StaleObserved`, `RULE-03` kích hoạt; dữ liệu từ Gateway cache → `Freshness = GatewayCachedUnknownAge`.
3. **Group 11 — Phân rã Độ trễ & Thống kê `Median / P95 / Max` (E3 / Bảng 5.4)**:
   - Kiểm chứng tính toán từng đoạn `A→B`, `B→C`, `C→D`, `D→E`, `A→F`, `B→I` và hàm tính phân vị `Median (P50)`, `P95`, `Max`, xuất CSV.
4. **Group 12 — Ghi phiên `manifest.json + events.jsonl + images/` & Replay ngoại tuyến an toàn (E4 / Bảng 5.6)**:
   - Ghi một phiên thu gồm cả giao dịch chính và bản tin bối cảnh RS-485/RS-422/Ethernet ra thư mục tạm, sau đó nạp lại bằng `SessionReplayService`: kiểm tra số lượng giao dịch, các mốc độ trễ, bản tin bối cảnh và cảnh báo chẩn đoán được tái hiện khớp 100% mà không gọi bất kỳ hàm ghi thiết bị thật nào.

---

## 6. Các Quyết định Mặc định do Kỹ thuật (Builder Calls)

Các chi tiết sau được chọn mặc định hợp lý để không làm phiền người dùng nhưng vẫn cho phép chỉnh trên giao diện:
- **Cửa sổ bản tin bối cảnh mặc định**: `±500 ms` quanh giao dịch (cho phép chọn `200 ms`, `500 ms`, `1000 ms`, `2000 ms` trên UI).
- **Thời hạn chờ ảnh JPEG (`ImageWaitWindowMs`)**: `1500 ms` kể từ khi nhận mã (hoặc `3000 ms` kể từ khi gửi trigger).
- **Ngưỡng cảnh báo dữ liệu cũ (`StaleThresholdMs`)**: `3000 ms`.
- **Dung lượng hàng đợi ghi phiên (`SessionRecorderService`)**: `4096` sự kiện trong bộ nhớ.
- **Giữ tương thích ngược**: Không xóa file `SQLiteLoggerService.cs` hay `FirebaseSyncService.cs` để tránh lỗi compile ở các lớp cũ, nhưng toàn bộ tính năng truy vết, lưu phiên và replay mới hoàn toàn độc lập với SQLite và Firebase.
