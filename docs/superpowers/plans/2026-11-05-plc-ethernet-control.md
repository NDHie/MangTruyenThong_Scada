# PLC FX5U Ethernet Control & Register Mapping Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Triển khai toàn diện giao tiếp Ethernet (SLMP 3E Binary trên TCP port 5007) giữa PC và PLC Mitsubishi FX5U theo đúng đặc tả sheet `Interface` trong `Mapping_List.xlsx`, hỗ trợ điều khiển hệ thống (Start/Stop/Reset/Home với cơ chế acknowledge), đồng bộ tự động Barcode Handshake (D751 <-> M4555/M4556 và D800..D820), giám sát/cài đặt Biến tần & TK4S, và điều khiển Manual IO.

**Architecture:** 
Tách biệt 3 tầng rõ ràng:
1. **Model & Mapping**: `PlcEthernetRegisterMap` và `PlcEthernetSnapshot` đóng gói toàn bộ địa chỉ, bitmask và hàm chuyển đổi chuỗi 2 ký tự/word theo chuẩn `Source_Code_VISC`.
2. **Service Layer**: `PlcEthernetSyncService` chạy vòng lặp poll 100ms, thực hiện BatchRead 40 word (`D750..D789`) trong 1 transaction duy nhất, tự động quản lý Heartbeat `M4550`, máy trạng thái Barcode Handshake 4 bước, và tự hạ cờ lệnh khi PLC bật cờ xác nhận `D758`/`D759`.
3. **UI / ViewModel**: Nâng cấp `PlcSlmpViewModel` và `PlcSlmpView.xaml` thành trung tâm điều khiển SCADA Master Dashboard trực quan, tương thích kiến trúc MVVM sẵn có.

**Tech Stack:** C# .NET 8, WPF, CommunityToolkit.MVVM, SLMP 3E Binary TCP Socket, Matrix 220 TCP Service.

**Spec:** `d:\LuoiHocVcl\A+ Đồ án Tốt nghiệp\Mang-truyen-thong_v0\reference\Mapping_List.xlsx` (Sheet `Interface`), `Source_Code_VISC`.

---

## Global Constraints
- Chu kỳ poll đồng bộ và chu kỳ kiểm tra: **100 ms**.
- Lưu trữ chuỗi ký tự ASCII trong thanh ghi D: **2 ký tự / Word, Byte cao trước (High Byte = char 0, Low Byte = char 1)** theo chuẩn `Source_Code_VISC`.
- Địa chỉ thanh ghi và bit điều khiển phải tuân thủ nghiêm ngặt theo Sheet `Interface` trong `Mapping_List.xlsx`.
- Không can thiệp, không làm gián đoạn hay phá vỡ các luồng truyền thông RS-485 và RS-422 hiện có.
- Giữ vững toàn vẹn chú thích (comments), docstrings hiện hữu trong toàn bộ codebase.

---

## Review Focus
1. **Barcode Handshake State Transition**: Đảm bảo cờ `M4555`/`M4556` không bị kẹt ON nếu PLC không kịp hạ `D751` về 0 (phải có timeout an toàn).
2. **Command Acknowledge Safety**: Nút bấm Start/Stop/Reset bật `M4551..M4554` phải tự động tắt khi `D758.0..3` bật lên, đồng thời có timeout (1.5s) để tự hạ nếu PLC mất kết nối giữa chừng.
3. **Word Packing Endianness**: Đảm bảo chuỗi Barcode độ dài lẻ (ví dụ 13 ký tự EAN-13) byte cuối cùng được điền 0x00 vào low byte và toàn bộ các word thừa trong D801..D820 được xóa về 0.
4. **Thread Safety & UI Dispatching**: Vòng poll 100ms chạy trên Task nền không được gây block UI hoặc xung đột I/O trên TCP Socket.
5. **Zero Compile Errors & Warnings**: Đảm bảo `dotnet build` và `dotnet test` vượt qua 100%.

---

## Implementation Tasks

### Task 1: Data Model & ASCII Word Utility (`PlcEthernetRegisterMap` & `PlcEthernetSnapshot`)
**Files:**
- Create: `Mang-truyen-thong_v0/Models/PlcEthernetRegisterMap.cs`
- Create: `Mang-truyen-thong_v0/Models/PlcEthernetSnapshot.cs`
- Modify: `MangTruyenThong.SlmpTests/Program.cs` (thêm nhóm Unit Test cho Word Packing & Snapshot parsing)

- [ ] **Step 1.1**: Viết failing test trong `MangTruyenThong.SlmpTests/Program.cs` kiểm tra:
  - Hàm `StringToWords("1234567890123", 20)` tạo mảng 20 ushort với 2 ký tự/word (byte cao trước), word thứ 7 có high='3', low=0, các word còn lại = 0.
  - Hàm `WordsToString(words)` giải mã ngược lại đúng `"1234567890123"`.
  - Phân tích cờ bit từ `D758` (bit 0=Start Ack, bit 1=Stop Ack, bit 2=Reset Ack, bit 3=Return Ack).
- [ ] **Step 1.2**: Chạy `dotnet run --project MangTruyenThong.SlmpTests` để xác nhận test fail (chưa có code).
- [ ] **Step 1.3**: Tạo `PlcEthernetRegisterMap.cs` định nghĩa hằng số địa chỉ `D750..D789`, `M4550..M4573`, `D800..D826`, cùng hàm static `StringToWords` và `WordsToString`.
- [ ] **Step 1.4**: Tạo `PlcEthernetSnapshot.cs` chứa cấu trúc dữ liệu chụp từ 40 word `D750..D789` (SystemState, PlcCommand, ErrorFlags, VfdFeedback, Tk4sFeedback...).
- [ ] **Step 1.5**: Chạy `dotnet run --project MangTruyenThong.SlmpTests` để xác nhận toàn bộ test Task 1 PASS.

---

### Task 2: Service Layer (`PlcEthernetSyncService`)
**Files:**
- Create: `Mang-truyen-thong_v0/Services/PlcEthernetSyncService.cs`
- Modify: `MangTruyenThong.SlmpTests/Program.cs` (thêm Mock Test kiểm tra vòng poll 100ms, Heartbeat, Acknowledge reset, và Barcode handshake)

- [ ] **Step 2.1**: Viết mock test trong `MangTruyenThong.SlmpTests/Program.cs` mô phỏng:
  - Vòng poll đọc khối 40 word từ `D750`.
  - Khi kích hoạt lệnh Start (`M4551`), service bật bit `M4551`. Khi Mock PLC trả về `D758` có bit 0 = 1, service tự động hạ `M4551` về 0.
  - Khi Mock PLC đặt `D751 = 1`, service phát sự kiện `BarcodeScanRequested`, nhận kết quả barcode, ghi `D800` (type) và `D801..D820` (data), bật `M4555` = 1. Khi Mock PLC hạ `D751 = 0`, service hạ `M4555` = 0.
- [ ] **Step 2.2**: Chạy test để xác nhận fail.
- [ ] **Step 2.3**: Hiện thực `PlcEthernetSyncService.cs` với các thành phần:
  - Sử dụng `SlmpTcpIoService` để thực hiện `BatchRead(DevCodeD, 750, 40)`.
  - Vòng poll `PeriodicTimer(100ms)` hoặc `Task.Delay(100ms)`.
  - Heartbeat timer nhấp nháy `M4550`.
  - State machine cho Barcode Handshake (Idle -> WaitingResult -> SendingResult -> WaitingPlcClear -> Idle).
  - Phương thức ghi lệnh có Acknowledge: `SendSystemCommandAsync(SystemCommandType cmd)` và `SetVfdParameterAsync(...)`.
  - Phương thức ghi Manual IO: `SetManualIoAsync(...)`.
- [ ] **Step 2.4**: Chạy `dotnet run --project MangTruyenThong.SlmpTests` xác nhận PASS tất cả các test của Task 2.

---

### Task 3: Kết nối luồng Barcode Matrix 220 tự động
**Files:**
- Modify: `Mang-truyen-thong_v0/Services/PlcEthernetSyncService.cs` hoặc liên kết qua ViewModel
- Modify: `Mang-truyen-thong_v0/Services/Matrix220Service.cs` (nếu cần bổ sung sự kiện hoặc helper trigger không khóa UI)

- [ ] **Step 3.1**: Định nghĩa Interface hoặc Event kết nối giữa `PlcEthernetSyncService` và `Matrix220Service`:
  - Khi `PlcEthernetSyncService` phát `BarcodeScanRequested`, nếu `Matrix220Service` đang kết nối, gọi `TriggerAsync()` để lấy barcode thật.
  - Phân loại định dạng chuỗi đọc được (EAN-13, Code 128, hoặc NG) để điền vào `D800`.
  - Nếu không có đầu đọc kết nối hoặc timeout quét quá 1.5s, tự động trả kết quả NG (`D800 = 1`, `M4556 = 1`).
- [ ] **Step 3.2**: Thử nghiệm và kiểm tra với giả lập dữ liệu Barcode để đảm bảo tính ổn định kể cả khi không cắm phần cứng camera thật.

---

### Task 4: Tái cấu trúc Dashboard Điều khiển SCADA PLC (`PlcSlmpView.xaml` & `PlcSlmpViewModel.cs`)
**Files:**
- Modify: `Mang-truyen-thong_v0/ViewModels/PlcSlmpViewModel.cs`
- Modify: `Mang-truyen-thong_v0/Views/PlcSlmpView.xaml`

- [ ] **Step 4.1**: Cập nhật `PlcSlmpViewModel.cs`:
  - Khai báo các thuộc tính hiển thị Snapshot (`SystemStateText`, `SystemStateColor`, `CurrentModel`, `IsPlcError`, `MainErrorText`...).
  - RelayCommands: `StartSystemCommand`, `StopSystemCommand`, `ResetSystemCommand`, `ReturnHomeCommand`.
  - RelayCommands VFD: `ApplyVfdFreqCommand`, `ApplyVfdAcclCommand`, `ApplyVfdDeAcclCommand`.
  - RelayCommands Manual IO: `RunConvFwdCommand`, `RunConvBkCommand`, `StopConvCommand`, `JogMotorPlusCommand`, `JogMotorMinusCommand`, `PushSngCylCommand`, `RetSngCylCommand`, `PushSt1CylCommand`, `RetSt1CylCommand`.
  - Thuộc tính Barcode Monitor: `BarcodeRequestActive`, `LastBarcodeType`, `LastBarcodeData`, `BarcodeResultText`, `IsAutoBarcodeEnabled`.
- [ ] **Step 4.2**: Thiết kế lại giao diện `PlcSlmpView.xaml` theo phong cách Industrial Control Dashboard:
  - Header: Kết nối PLC (`IP:Port`), Trạng thái Sync 100ms, Nhịp tim Heartbeat LED, System State Banner.
  - Cột 1 (Hệ thống): 4 nút bấm công nghiệp lớn (START xanh lục, STOP đỏ, RESET vàng, RETURN lam) có đèn LED Acknowledge; Bảng thông báo lỗi giải mã từ D766..D771.
  - Cột 2 (Barcode Handshake): Quy trình trực quan hóa trạng thái bắt tay PLC <-> PC, hiển thị chuỗi Barcode, Loại mã, và nút mô phỏng quét tay.
  - Cột 3 (Biến tần & TK4S): Telemetry Cards (Tần số thực, Dòng điện, Nhiệt độ PV, Setpoint SV), ô nhập cài đặt tần số/nhiệt độ kèm nút gửi.
  - Cột 4 (Thao tác tay Manual): Các nút bấm điều khiển băng tải và xylanh phân loại.
  - Footer: Log rolling hiển thị chi tiết các transaction đọc/ghi.

---

### Task 5: Kiểm thử tích hợp toàn diện & Nghiệm thu
**Files:**
- Toàn bộ solution.

- [ ] **Step 5.1**: Chạy `dotnet test` / `dotnet run --project MangTruyenThong.SlmpTests` kiểm tra toàn bộ suite test mới và cũ.
- [ ] **Step 5.2**: Chạy `dotnet build` để bảo đảm 0 warning, 0 error.
- [ ] **Step 5.3**: Kiểm tra tương thích: Chuyển qua lại giữa các tab RS-485, RS-422, Ethernet, Matrix 220 để bảo đảm không xảy ra xung đột hay phá vỡ giao diện cũ.

