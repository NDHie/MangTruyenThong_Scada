# SCADA Transaction Trace, Semantic Diagnostics, Latency Profiler & Offline Replay Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nâng cấp phần mềm SCADA (`Mang-truyen-thong_v0`) với hệ thống truy vết giao dịch `ScanTransaction` (E1), diễn giải ngữ nghĩa & chất lượng 4 chiều kèm quy tắc chẩn đoán (E2), phân rã độ trễ `A→F` / `B→I` (E3), ghi/phát lại phiên thu ngoại tuyến `manifest.json + events.jsonl + images/` (E4) trên một Tab riêng ở Sidebar, và đồng bộ 100% với `tao_bao_cao.py` / `bao-cao.docx`.

**Architecture:** Giữ nguyên các driver giao thức mức thấp đã chạy ổn định trên sa bàn (`SlmpTcpIoService`, `PlcEthernetSyncService`, `Matrix220Service`, `Rs485RmtService`, `Rs422DemuxService`, `EthernetSnifferService`). Bổ sung tầng lõi thuần `.NET 8` (`Models/Tracing/` và `Services/Tracing/`) gồm `SessionClock`, `CameraTransactionCoordinator`, `SemanticTagRegistry`, `DiagnosticRuleEngine`, `LatencyProfilerService`, `SessionRecorderService` và `SessionReplayService`, nối vào UI qua `TransactionTraceViewModel` / `TransactionTraceView` trên Sidebar.

**Tech Stack:** C# .NET 8, WPF (`CommunityToolkit.Mvvm 8.3.2`, `ScottPlot.WPF 5.0.47`), `System.Text.Json`, `System.Threading.Channels`, Python `python-docx` (`tao_bao_cao.py`).

**Spec:** `d:\LuoiHocVcl\A+ Đồ án Tốt nghiệp\Mang-truyen-thong_v0\docs\superpowers\specs\2026-11-20-scada-transaction-trace-design.md`

## Global Constraints

- Tất cả các file trong `Mang-truyen-thong_v0\Models\Tracing\` và `Mang-truyen-thong_v0\Services\Tracing\` **PHẢI** là C# `.NET 8` thuần (không `using System.Windows` hay kiểu WPF như `WriteableBitmap`, `Point` của WPF) để được link trực tiếp vào `MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj` (`TargetFramework: net8.0`).
- Không xóa hoặc làm gãy API hiện có của `PlcEthernetSyncService`, `Matrix220Service`, `Rs485RmtService`, `Rs422DemuxService`, `EthernetSnifferService`, `SQLiteLoggerService`, `FirebaseSyncService`, và toàn bộ 122 assertions hiện có trong `MangTruyenThong.SlmpTests` phải tiếp tục PASS.
- Workspace không phải là Git repository (`NOT_A_GIT_REPO`), nên bước kết thúc mỗi Task là chạy `dotnet build` và `dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"` đạt `0 Warning(s), 0 Error(s)` và `0 FAIL`.
- Quy tắc trung thực dữ liệu:
  - Cửa sổ bản tin bối cảnh phải gắn nhãn `"Bản tin quan sát được trong khoảng thời gian giao dịch (Dữ liệu bối cảnh — không mặc định thuộc cùng sản phẩm)"`.
  - Mốc `F` đặt tên là `"Quan sát PLC hạ yêu cầu D751"`, không gọi là thời gian chấp hành vật lý của xy lanh.
  - Dữ liệu đọc qua cache của ESP32 Gateway (`:502`) phải nhận `Freshness = FreshnessState.GatewayCachedUnknownAge`.
  - Chế độ Replay (`IsReplayMode == true`) tuyệt đối không phát lệnh thật xuống socket/serial.

## Review Focus

1. **Ảnh JPEG của giao dịch sau đến khi giao dịch trước bị thiếu ảnh (`MissingImageTimeout`)**: Ảnh mới chỉ được phép gắn vào giao dịch đang mở cửa sổ chờ ảnh hiện hành, tuyệt đối không gắn lùi vào giao dịch cũ đã đóng cửa sổ ảnh.
2. **Bản tin mã vạch đến muộn sau khi giao dịch đã `TimedOut` (`LateResult`)**: Nếu ngay sau đó một giao dịch mới vừa bắt đầu (`TriggerSent` / `WaitingBarcode`) hoặc hệ thống đang `Idle`, bản tin mã muộn trong cửa sổ canh gác hoặc không khớp giao dịch phải bị cô lập thành `CorrelationRole = "LateOrRejected"`, không hoàn tất nhầm giao dịch mới.
3. **Trigger tay hoặc Benchmark được gọi khi đang có giao dịch `PlcAutoD751` hoạt động**: Phải trả về kết quả từ chối rõ ràng (`RejectedBusy`) và phát sinh sự kiện `TRIGGER_REJECTED_BUSY` kèm cảnh báo chẩn đoán, không gửi `'T'` đè lên socket camera.
4. **Dữ liệu khung Modbus RTU sai CRC hoặc thanh ghi không có trong `SemanticTagRegistry`**: Phải giữ nguyên giá trị kỹ thuật hợp lệ cuối cùng của tag (không ghi đè bằng byte hỏng), gắn `FrameValidity = FrameValidityState.CrcError` hoặc `Interpretability = InterpretabilityState.StructuralOnlyNoProfile`.
5. **Phát lại phiên thu (`SessionReplayService`) có dòng JSON hỏng hoặc thiếu file ảnh trong `images/`**: Không làm crash ứng dụng; bỏ qua dòng hỏng kèm tăng bộ đếm lỗi đọc, và nếu thiếu file ảnh thì đánh dấu trạng thái ảnh của sự kiện đó mà vẫn tái dựng đầy đủ các mốc độ trễ và bản tin bối cảnh.

---

## File Structure

### Tạo mới trong `Mang-truyen-thong_v0`:
- `Models/Tracing/TracingPrimitives.cs`: Các enum (`TransactionOrigin`, `ScanTransactionState`, `ImageMatchStatus`, `FrameValidityState`, `InterpretabilityState`, `FreshnessState`, `CorrelationCertaintyState`, `DiagnosticSeverity`), `DataQualityBadge`, `ISessionClock`, `SessionClock`.
- `Models/Tracing/UnifiedObservedEvent.cs`: `UnifiedObservedEvent`, `SemanticTagValue`, `SessionManifest`.
- `Models/Tracing/ScanTransaction.cs`: `ScanTransaction`, `LatencyBreakdown`, `LatencySegmentStats`.
- `Services/Tracing/CameraTransactionCoordinator.cs`: Bộ điều phối độc quyền giao dịch camera, máy trạng thái mốc `A..F` & `I`, cửa sổ ghép ảnh, chống kết quả muộn.
- `Services/Tracing/SemanticTagRegistry.cs`: Danh mục `SemanticTagProfile` chuẩn hóa cho Delta VFD-EL, vùng nhớ PLC FX5U, TK4S, hỗ trợ đọc/ghi JSON và giải mã ngữ nghĩa + gắn 4 chiều chất lượng.
- `Services/Tracing/DiagnosticRuleEngine.cs`: Thực thi các quy tắc chẩn đoán `RULE-01..RULE-06` tạo `DiagnosticAlertItem`.
- `Services/Tracing/LatencyProfilerService.cs`: Tính độ trễ từng đoạn `A→B`, `B→C`, `C→D`, `D→E`, `A→F`, `B→I`, thống kê `Min/Avg/Median(P50)/P95/Max` và xuất CSV.
- `Services/Tracing/IEventSourceAdapter.cs`: Interface `IEventSourceAdapter` và `TransactionTraceService` (quản lý danh sách `ScanTransaction`, lọc bản tin bối cảnh theo cửa sổ `±ContextPaddingMs`, giữ sự kiện gốc không bị giới hạn bởi bảng UI).
- `Services/Tracing/SessionRecorderService.cs`: Ghi thư mục phiên thu (`manifest.json`, `events.jsonl`, `images/`) với `Channel<UnifiedObservedEvent>` giới hạn 4096 phần tử và `SessionReplayService` + `FileReplayEventSourceAdapter` phát lại ngoại tuyến an toàn.
- `ViewModels/TransactionTraceViewModel.cs`: ViewModel cho tab **"Truy Vết Giao Dịch & Độ Trễ"** trên Sidebar, nối các nguồn sự kiện thật (`PlcEthernetSyncService`, `Matrix220Service`, `Rs485RmtService`, `PulseDecoderService`, `EthernetSnifferService`) và chế độ Replay.
- `Views/TransactionTraceView.xaml` & `Views/TransactionTraceView.xaml.cs`: Giao diện WPF 2 chế độ tương ứng **Hình 4.5** (Timeline giao dịch + Ảnh/Mã + Bản tin bối cảnh + Ngữ nghĩa 4 chiều) và **Hình 4.6** (Bảng phân rã độ trễ + Biểu đồ phân bố ScottPlot + Cảnh báo chẩn đoán + Hồ sơ Tag).

### Cập nhật các file hiện có:
- `MangTruyenThong.SlmpTests/MangTruyenThong.SlmpTests.csproj`: Link các file `Models/Tracing/*.cs` và `Services/Tracing/*.cs` vào project test.
- `MangTruyenThong.SlmpTests/Program.cs`: Bổ sung Group 9, 10, 11, 12 kiểm thử đầy đủ E1–E4 và 5 tình huống trong `Review Focus`.
- `Mang-truyen-thong_v0/ViewModels/MainViewModel.cs` & `Mang-truyen-thong_v0/Views/MainWindow.xaml`: Đăng ký `TransactionTraceVM`, thêm nút Sidebar **"Truy Vết Giao Dịch & Độ Trễ"** và nối sự kiện từ các kênh vào `TransactionTraceVM`.
- `tao_bao_cao.py` & `bao-cao.docx`: Đồng bộ 100% nội dung Chương 2 (Mục 2.3, 2.4, 2.5, 2.6), Chương 3 (Mục 3.3, 3.5, 3.6, 3.7, 3.8), Chương 4 (Mục 4.1, 4.5, 4.6, 4.7), Chương 5 (Bảng 5.2, 5.3, 5.4, 5.6) và Phụ lục.

---

### Task 1: Miền đồng hồ, Mô hình Sự kiện Chung & Bộ điều phối Giao dịch Camera (`CameraTransactionCoordinator` — E1)

**Files:**
- Create: `Mang-truyen-thong_v0/Models/Tracing/TracingPrimitives.cs`
- Create: `Mang-truyen-thong_v0/Models/Tracing/UnifiedObservedEvent.cs`
- Create: `Mang-truyen-thong_v0/Models/Tracing/ScanTransaction.cs`
- Create: `Mang-truyen-thong_v0/Services/Tracing/CameraTransactionCoordinator.cs`
- Modify: `MangTruyenThong.SlmpTests/MangTruyenThong.SlmpTests.csproj`
- Test: `MangTruyenThong.SlmpTests/Program.cs`

**Interfaces:**
- Produces:
  - `ISessionClock` (`DateTimeOffset UtcNow { get; }`, `long ElapsedMicroseconds { get; }`) & `FakeSessionClock` / `SessionClock`
  - `DataQualityBadge` (`FrameValidityState FrameValidity`, `InterpretabilityState Interpretability`, `FreshnessState Freshness`, `CorrelationCertaintyState CorrelationCertainty`)
  - `UnifiedObservedEvent` (`string SessionId`, `long EventId`, `string Source`, `string EventType`, `string? TransactionId`, `string CorrelationRole`, `DateTimeOffset ScadaTimestampUtc`, `long MonotonicUs`, `DataQualityBadge Quality`, `string? RawBytesHex`, `int[]? RmtDurations`, `byte[]? RmtLevels`, `string? ImageRelativePath`, `string Summary`)
  - `ScanTransaction` (`string TransactionId`, `TransactionOrigin Origin`, `ScanTransactionState State`, `ImageMatchStatus ImageStatus`, `long? MilestoneA_Us`, `long? MilestoneB_Us`, `long? MilestoneC_Us`, `long? MilestoneD_Us`, `long? MilestoneE_Us`, `long? MilestoneF_Us`, `long? MilestoneI_Us`, `int ConfiguredHoldTimeMs`, `string BarcodeText`, `int BarcodeType`, `bool IsOk`)
  - `CameraTransactionCoordinator` (`TryBeginTransaction`, `MarkTriggerSent`, `OnBarcodePacketObserved`, `OnImageFrameObserved`, `MarkPlcWriteStarted`, `MarkPlcWriteAcked`, `OnPlcD751Observed`, `CheckTimeouts`)

- [ ] **Step 1: Link files in `MangTruyenThong.SlmpTests.csproj` and write Group 9 failing tests in `MangTruyenThong.SlmpTests/Program.cs`**

Kiểm tra đủ 6 kịch bản:
1. `T51`: Chu kỳ `PlcAutoD751` chuẩn có đủ mốc `A → B → C → D → E → F` và nhánh ảnh `B → I` khi ảnh đến sau mã (`ImageStatus == ImageMatchStatus.MatchedInTransactionWindow`).
2. `T52`: Ảnh JPEG đến trước mã trong cửa sổ `[T_B - 200ms, T_C + 1500ms]` vẫn ghép đúng vào giao dịch hiện tại.
3. `T53`: Giao dịch 1 hết hạn chờ ảnh (`MissingImageTimeout`); khi Giao dịch 2 nhận ảnh mới, Giao dịch 1 vẫn giữ `MissingImageTimeout` (không bị gán lùi ảnh của Giao dịch 2).
4. `T54`: Giao dịch 1 bị `TimedOut` chờ mã (`3000 ms`); bản tin mã đến muộn ở `3200 ms` bị cô lập thành `CorrelationRole == "LateOrRejected"`, không gán sang Giao dịch 2.
5. `T55`: Khi Giao dịch 1 đang hoạt động (`WaitingBarcode` hoặc `WaitingPlcClear`), lệnh `TryBeginTransaction(TransactionOrigin.ManualScada)` và `Benchmark` trả về `false` kèm sự kiện `TRIGGER_REJECTED_BUSY`.
6. `T56`: Nhiều hơn 1 ảnh rơi vào cùng cửa sổ giao dịch → chuyển `ImageStatus = ImageMatchStatus.AmbiguousMultipleImages`.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet build "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: FAIL (missing `Models/Tracing/*` and `Services/Tracing/CameraTransactionCoordinator.cs`).

- [ ] **Step 3: Implement `TracingPrimitives.cs`, `UnifiedObservedEvent.cs`, `ScanTransaction.cs`, and `CameraTransactionCoordinator.cs`**

Đảm bảo tất cả phép tính thời gian trong `CameraTransactionCoordinator` dùng `ISessionClock.ElapsedMicroseconds` để unit test chạy tức thời với `FakeSessionClock` và thực tế chạy chính xác với `Stopwatch`.

- [ ] **Step 4: Run tests to verify Group 1–9 pass**

Run: `dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: All existing 122 tests + Group 9 tests PASS (`0 FAIL`).

---

### Task 2: Hồ sơ Ngữ nghĩa Chuẩn hóa, Chất lượng 4 chiều & Quy tắc Chẩn đoán (`SemanticTagRegistry` & `DiagnosticRuleEngine` — E2)

**Files:**
- Create: `Mang-truyen-thong_v0/Services/Tracing/SemanticTagRegistry.cs`
- Create: `Mang-truyen-thong_v0/Services/Tracing/DiagnosticRuleEngine.cs`
- Modify: `MangTruyenThong.SlmpTests/MangTruyenThong.SlmpTests.csproj`
- Test: `MangTruyenThong.SlmpTests/Program.cs`

**Interfaces:**
- Consumes: `TracingPrimitives.cs`, `UnifiedObservedEvent.cs`, `ScanTransaction.cs`, `ModbusDeviceProfile.cs`, `PlcEthernetRegisterMap.cs`, `Crc16Utility.cs`
- Produces:
  - `SemanticTagProfile` (`string TagId`, `string DisplayName`, `string Role`, `string DeviceName`, `string SourceAddress`, `string PlcIntermediateAddress`, `string DataType`, `string ByteWordOrder`, `double Scale`, `double Offset`, `string Unit`, `string ValidRangeText`, `string ReferenceSource`, `string ProfileVersion`)
  - `SemanticTagRegistry` (`IReadOnlyList<SemanticTagProfile> AllProfiles`, `DecodeModbusRtuFrame(byte[] rawFrame, bool isRequest, long nowUs, bool isFromGatewayCache = false)`, `ExportToJson()`, `LoadFromJson(string json)`)
  - `DiagnosticAlertItem` (`string RuleId`, `DiagnosticSeverity Severity`, `string Title`, `string Detail`, `string? TransactionId`, `long EventId`, `DateTimeOffset TimestampUtc`)
  - `DiagnosticRuleEngine` (`EvaluateFrame(...)`, `EvaluateTransaction(...)`, `CheckStaleTags(long nowUs, int staleThresholdMs = 3000)`)

- [ ] **Step 1: Write Group 10 failing tests in `MangTruyenThong.SlmpTests/Program.cs`**

Kiểm tra:
1. `T57`: Tra cứu & giải mã khung phản hồi Delta VFD-EL (Slave 2, thanh ghi `0x2103` raw `1740` → `17.40 Hz`, `PlcIntermediateAddress = "D782"`, có `ReferenceSource` trỏ đúng manual Delta VFD-EL) và TK4S (Slave 1, `0x03E8` raw `30` → `30.0 °C`).
2. `T58`: Khung Modbus sai CRC → `FrameValidity == FrameValidityState.CrcError`, kích hoạt `RULE-01`, và giá trị tin cậy trước đó (`LastTrustedValue`) của tag `VFD_FREQ_OUT` **không** bị ghi đè.
3. `T59`: Khung đọc thanh ghi không có trong profile (`Slave 9, Addr 0x9999`) → `Interpretability == InterpretabilityState.StructuralOnlyNoProfile`, kích hoạt `RULE-02`, giữ giá trị thô không đoán đơn vị.
4. `T60`: Tag không nhận cập nhật quá `3000 ms` → `CheckStaleTags` đổi `Freshness` sang `FreshnessState.StaleObserved` và phát `RULE-03`; bản tin đọc qua cache Gateway (`isFromGatewayCache: true`) luôn nhận `Freshness == FreshnessState.GatewayCachedUnknownAge`.
5. `T61`: Xuất và nạp thêm 1 `SemanticTagProfile` mới qua JSON (`LoadFromJson`) không cần sửa code giải mã.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet build "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: FAIL (missing `SemanticTagRegistry` and `DiagnosticRuleEngine`).

- [ ] **Step 3: Implement `SemanticTagRegistry.cs` and `DiagnosticRuleEngine.cs`**

Bao gồm danh mục tag mặc định cho Delta VFD-EL (`0x2000..0x210A`), vùng nhớ PLC (`D750`, `D751`, `D780..D783`, `D800..D821`, `D2500`), và TK4S (`0x03E8..0x03EA`), cùng 6 quy tắc `RULE-01..RULE-06`.

- [ ] **Step 4: Run tests to verify Group 1–10 pass**

Run: `dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: All tests PASS (`0 FAIL`).

---

### Task 3: Phân rã Độ trễ `A→F` / `B→I`, Cửa sổ Bản tin Bối cảnh & Xuất CSV (`LatencyProfilerService` & `TransactionTraceService` — E1/E3)

**Files:**
- Create: `Mang-truyen-thong_v0/Services/Tracing/LatencyProfilerService.cs`
- Create: `Mang-truyen-thong_v0/Services/Tracing/IEventSourceAdapter.cs`
- Modify: `MangTruyenThong.SlmpTests/MangTruyenThong.SlmpTests.csproj`
- Test: `MangTruyenThong.SlmpTests/Program.cs`

**Interfaces:**
- Consumes: `ScanTransaction.cs`, `UnifiedObservedEvent.cs`, `CameraTransactionCoordinator.cs`, `SemanticTagRegistry.cs`, `DiagnosticRuleEngine.cs`
- Produces:
  - `LatencyProfilerService` (`ComputeBreakdown(ScanTransaction tx)`, `ComputeSegmentStats(IEnumerable<ScanTransaction> transactions)`, `ExportSamplesCsv(...)`, `ExportSummaryCsv(...)`)
  - `IEventSourceAdapter` & `TransactionTraceService` (`GetContextEventsForTransaction(ScanTransaction tx, int paddingMs = 500)`, `RecordObservedEvent(UnifiedObservedEvent ev)`)

- [ ] **Step 1: Write Group 11 failing tests in `MangTruyenThong.SlmpTests/Program.cs`**

Kiểm tra:
1. `T62`: Tính chính xác `dAB_ms`, `dBC_ms`, `dCD_ms`, `dDE_ms`, `dAF_ms`, `dBI_ms` và tách riêng `ConfiguredHoldTimeMs` cho giao dịch `PlcAutoD751`; với giao dịch `ManualScada`, `dAB_ms` và `dAF_ms` là `null` (không bịa mốc `A` và `F`).
2. `T63`: Trên tập 20 mẫu giao dịch (có cả mẫu thành công, mẫu timeout và mẫu thiếu ảnh), `ComputeSegmentStats` tính đúng `SampleCount`, `MinMs`, `AvgMs`, `MedianMs (P50)`, `P95Ms`, `MaxMs` và xuất CSV đúng định dạng cột của Bảng 5.4.
3. `T64`: `GetContextEventsForTransaction` chỉ lấy các bản tin `SNIFFER_RS485`, `SNIFFER_RS422`, `SNIFFER_ETH` nằm trong `[T_start - paddingMs, T_end + paddingMs]`, gán `CorrelationRole == "ContextWindow"`, không lấy bản tin ngoài cửa sổ.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet build "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: FAIL.

- [ ] **Step 3: Implement `LatencyProfilerService.cs` and `IEventSourceAdapter.cs` (`TransactionTraceService`)**

- [ ] **Step 4: Run tests to verify Group 1–11 pass**

Run: `dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: All tests PASS (`0 FAIL`).

---

### Task 4: Ghi Phiên thu ra File (`manifest.json + events.jsonl + images/`) & Phát lại Ngoại tuyến An toàn (`SessionRecorderService` & `SessionReplayService` — E4)

**Files:**
- Create: `Mang-truyen-thong_v0/Services/Tracing/SessionRecorderService.cs`
- Modify: `MangTruyenThong.SlmpTests/MangTruyenThong.SlmpTests.csproj`
- Test: `MangTruyenThong.SlmpTests/Program.cs`

**Interfaces:**
- Consumes: `UnifiedObservedEvent.cs`, `ScanTransaction.cs`, `IEventSourceAdapter.cs`, `TransactionTraceService`
- Produces:
  - `SessionRecorderService` (`StartSession(string baseDirectory, SessionConfigInfo config)`, `EnqueueEvent(UnifiedObservedEvent ev, byte[]? jpegBytes = null)`, `StopAndFlushAsync()`, `long EventsReceived`, `long EventsRecorded`, `long EventsDropped`)
  - `SessionReplayService` & `FileReplayEventSourceAdapter` (`LoadAndReplayAsync(string sessionFolder, TransactionTraceService targetTraceService, CancellationToken ct = default)`, `int CorruptedLinesSkipped`)

- [ ] **Step 1: Write Group 12 failing tests in `MangTruyenThong.SlmpTests/Program.cs`**

Kiểm tra:
1. `T65`: Ghi một phiên thu gồm 2 giao dịch `ScanTransaction`, 1 ảnh JPEG thực, 3 bản tin bối cảnh RS-485/RS-422/Ethernet (kèm `RawBytesHex` và `RmtDurations`) ra thư mục tạm → kiểm tra tồn tại `manifest.json`, `events.jsonl`, `images/TXN-0001.jpg`.
2. `T66`: Dùng `SessionReplayService` nạp lại thư mục phiên thu vào một `TransactionTraceService` mới → tái dựng khớp 100% số lượng giao dịch, các mốc độ trễ `A..F`/`I`, bản tin bối cảnh, giải mã lại từ `RawBytesHex`, và cờ `IsReplayMode == true`.
3. `T67`: Khi `events.jsonl` có 1 dòng JSON hỏng và 1 sự kiện tham chiếu tới file ảnh không tồn tại, `SessionReplayService` không văng ngoại lệ, tăng `CorruptedLinesSkipped == 1`, đánh dấu thiếu file ảnh và vẫn phát lại hoàn chỉnh các sự kiện còn lại.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet build "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: FAIL.

- [ ] **Step 3: Implement `SessionRecorderService.cs` (including `SessionReplayService` & `FileReplayEventSourceAdapter`)**

Sử dụng `Channel.CreateBounded<RecorderItem>(4096)` để không chặn luồng thu thập.

- [ ] **Step 4: Run tests to verify Group 1–12 pass**

Run: `dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: All tests in Group 1–12 PASS (`0 FAIL`).

---

### Task 5: Giao diện Tab mới trên Sidebar (`TransactionTraceViewModel` & `TransactionTraceView`) và Nối Luồng Hoạt động Thực tế

**Files:**
- Create: `Mang-truyen-thong_v0/ViewModels/TransactionTraceViewModel.cs`
- Create: `Mang-truyen-thong_v0/Views/TransactionTraceView.xaml`
- Create: `Mang-truyen-thong_v0/Views/TransactionTraceView.xaml.cs`
- Modify: `Mang-truyen-thong_v0/ViewModels/MainViewModel.cs`
- Modify: `Mang-truyen-thong_v0/Views/MainWindow.xaml`

**Interfaces:**
- Consumes: `CameraTransactionCoordinator`, `TransactionTraceService`, `LatencyProfilerService`, `SemanticTagRegistry`, `DiagnosticRuleEngine`, `SessionRecorderService`, `SessionReplayService`, `PlcSlmpViewModel`, `EthernetWorkspaceViewModel`, `Rs485WorkspaceViewModel`, `EthernetSnifferViewModel`
- Produces:
  - `TransactionTraceViewModel` gắn vào `MainViewModel.TransactionTraceVM`
  - Nút điều hướng Sidebar `"Truy Vết Giao Dịch & Độ Trễ"` (`CommandParameter="TRACE"`) trong `MainWindow.xaml`
  - Hai sub-tab hiển thị rõ ràng trong `TransactionTraceView.xaml`:
    1. **Sub-tab 1: Timeline Giao Dịch & Bản Tin Bối Cảnh (Hình 4.5)**
    2. **Sub-tab 2: Phân Rã Độ Trễ, Hồ Sơ Ngữ Nghĩa & Chẩn Đoán (Hình 4.6)**
    3. Nút **"Nạp Kịch Bản Thực Nghiệm Mẫu"** (cho phép nạp nhanh phiên mẫu có đủ giao dịch chuẩn, thiếu ảnh, kết quả trễ, bản tin bối cảnh RS-485/RS-422/Ethernet để kiểm tra giao diện & chụp hình báo cáo hoặc phát lại ngoại tuyến).

- [ ] **Step 1: Implement `TransactionTraceViewModel.cs`**

Kết nối lắng nghe sự kiện từ `PlcSlmpVM`, `Matrix220Service`, `Rs485RmtService`, `PulseDecoderService`, `EthernetSnifferVM` qua `TransactionTraceService` & `CameraTransactionCoordinator`, cung cấp các lệnh `StartRecordingCommand`, `StopRecordingCommand`, `OpenReplaySessionCommand`, `ExitReplayModeCommand`, `LoadSampleSessionCommand`, `ExportLatencyCsvCommand`, `ExportTagProfilesJsonCommand`.

- [ ] **Step 2: Implement `TransactionTraceView.xaml` and `TransactionTraceView.xaml.cs`**

Thiết kế theo đúng hệ màu công nghiệp của ứng dụng (`Bg0Brush..Bg4Brush`, `Text1Brush..Text3Brush`, `ColorOKBrush`, `ColorAccentBrush`, `ScottPlot.WPF` cho biểu đồ phân bố độ trễ).

- [ ] **Step 3: Wire `TransactionTraceVM` into `MainViewModel.cs` and `MainWindow.xaml`**

Thêm `DataTemplate` cho `TransactionTraceViewModel`, thêm `NavigationNode("Truy Vết Giao Dịch & Độ Trễ", TransactionTraceVM, ...)` với `NodeKey = "TRACE"` và nút trên Sidebar `MainWindow.xaml`.

- [ ] **Step 4: Build main WPF application and run test suite**

Run: `dotnet build "Mang-truyen-thong_v0\Mang-truyen-thong_v0.csproj" --no-restore && dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj"`
Expected: `0 Warning(s), 0 Error(s)` and `0 FAIL`.

---

### Task 6: Đồng bộ 100% Khung Báo cáo (`tao_bao_cao.py` → `bao-cao.docx`) với Mã nguồn đã Nâng cấp

**Files:**
- Modify: `tao_bao_cao.py`
- Modify: `bao-cao.docx` (generated via `python tao_bao_cao.py`)

**Interfaces:**
- Đồng bộ chính xác tên interface, trường dữ liệu, quy tắc, bảng kiểm thử và lược đồ lưu trữ giữa code vừa viết (Tasks 1–5) và báo cáo:
  - **Mục 2.3 & Bảng 2.2**: `IEventSourceAdapter` và `UnifiedObservedEvent` (`SessionId`, `EventId`, `ScadaTimestampUtc`, `MonotonicUs`, `Source`, `EventType`, `TransactionId`, `CorrelationRole`, `Quality`).
  - **Mục 2.4**: Hàng đợi ghi phiên `BoundedChannel` (4096 sự kiện) và bộ đếm `EventsReceived / EventsRecorded / EventsDropped`.
  - **Mục 2.5**: Đồng hồ kép (`DateTimeOffset.UtcNow` + `Stopwatch` monotonic) và 4 chiều chất lượng (`FrameValidity`, `Interpretability`, `Freshness`, `CorrelationCertainty`), lưu ý rõ cache Gateway ESP32 (`GatewayCachedUnknownAge`).
  - **Mục 2.6 & Bảng 2.3**: Đổi tiêu đề và nội dung từ phụ thuộc SQLite sang **"Lưu trữ phiên thu thập dựa trên tệp (`manifest.json`, `events.jsonl`, `images/`) và khả năng phát lại ngoại tuyến"**, bảng 2.3 mô tả cấu trúc `manifest.json`, `events.jsonl`, `images/` và `device_profiles.v1.json`.
  - **Mục 3.3, 3.5, 3.6, 3.7 (Bảng 3.4), 3.8**: Đồng bộ máy trạng thái `CameraTransactionCoordinator`, mốc `A..F` + nhánh `B→I`, quy tắc ghép ảnh theo cửa sổ giao dịch, nhãn bản tin bối cảnh và 6 quy tắc chẩn đoán `RULE-01..RULE-06`.
  - **Mục 4.5 (Hình 4.5), 4.6 (Hình 4.6), 4.7 & Chương 5 (Bảng 5.2, 5.3, 5.4, 5.6)**: Cập nhật mô tả giao diện Tab *"Truy Vết Giao Dịch & Độ Trễ"* và điền số lượng unit test thực tế đã pass từ `MangTruyenThong.SlmpTests`.

- [ ] **Step 1: Update `tao_bao_cao.py` across Chapters 2, 3, 4, 5 and Appendices**

- [ ] **Step 2: Run `python tao_bao_cao.py` and verify generated `bao-cao.docx` headings and tables**

Run: `python tao_bao_cao.py && python -c "import docx; doc = docx.Document('bao-cao.docx'); print('\n'.join(p.text for p in doc.paragraphs if p.style.name in ('Heading 2', 'CaptionBang', 'CaptionHinh')))"`
Expected: `bao-cao.docx` generated cleanly with updated sections 2.3–2.6, 3.3–3.8, 4.5–4.7, 5.2–5.6.
