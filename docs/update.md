# Nhật Ký Cập Nhật Kỹ Thuật & Kết Quả Thực Nghiệm Sa Bàn (Để Bổ Sung Vào Báo Cáo)

> Ngày cập nhật: 21/11/2026  
> Phạm vi: Sửa lỗi khởi động UI, tinh gọn giao diện tổng quan, nâng cấp **Ethernet Packet Sniffer** (Port Mirroring) và kết quả bắt gói tin thực tế giữa **HMI GS2107 ↔ PLC FX5U**.

---

## 1. Sửa Lỗi Khởi Động Runtime & Tinh Gọn Giao Diện (UI-Only)

### 1.1 Khắc phục 3 lỗi `XamlParseException` khi mở ứng dụng
Sau đợt chuẩn hóa Design Tokens, ứng dụng biên dịch thành công nhưng bị văng khi khởi chạy do 3 lỗi XAML lúc runtime:
1. Thiếu `InverseBoolToVisibilityConverter` trong `Converters/ValueConverters.cs` và `App.xaml` (được tham chiếu bởi sidebar thu gọn ở `Views/MainWindow.xaml`).
2. Gán nhầm `SolidColorBrush` (`ColorOKBrush`, `Bg0Brush`) vào thuộc tính `DropShadowEffect.Color` trong `Views/PlcSlmpView.xaml` và `Views/TelemetryPopupWindow.xaml` (đã sửa về `ColorOK`, `Bg0`).
3. Gán nhầm `SolidColorBrush` vào `ColorAnimation.To` tại 8 trigger trong `Views/PlcSlmpView.xaml` (đã sửa về `ColorWarn`, `ColorIdle`, `ColorOK`).

### 1.2 Tinh gọn Sidebar & Trang Tổng Quan (`MainWindow.xaml`, `SystemDashboardView.xaml`)
- **Sidebar (`MainWindow.xaml`)**: Chuyển sang dạng nút pill bo góc (`CornerRadius="6"`), bỏ dòng mô tả kỹ thuật nhỏ dưới mỗi nút (đưa vào `ToolTip`), mục đang chọn dùng nền `ColorAccentBgBrush` + viền `ColorAccentBorderBrush`.
- **Trang Tổng Quan (`SystemDashboardView.xaml`)**: Bố cục 3 tầng tách bạch (*Header thoáng* → *Status Strip 4 kênh truyền thông kèm Uptime* → *Lưới 4 Card chức năng mở nhanh tab* → *Nhật ký vận hành gọn*). Toàn bộ thay đổi chỉ nằm ở XAML, giữ nguyên 100% logic E1–E4 và ViewModel.

---

## 2. Nâng Cấp Ethernet Packet Sniffer (Port Mirroring TP-Link ES205G)

### 2.1 Mục tiêu học thuật trong đồ án
Phần Ethernet Sniffer không nhằm thay thế Wireshark mà phục vụ **3 mục tiêu chứng minh và đo lường**:
1. **Tính đa giao thức song song**: Thu thập và phân tích đồng thời bus vật lý (RS-485/RS-422 qua ESP32) và mạng Ethernet công nghiệp qua Port Mirroring.
2. **Cấu trúc đóng gói theo mô hình OSI**: Hiển thị rõ việc đóng gói dữ liệu qua từng tầng (Ethernet II → IPv4/ARP → TCP/UDP → Tầng Ứng dụng).
3. **Đo lường hiệu năng đối đầu (Benchmark)**: Cung cấp thông số `RTT TB` trên Ethernet để so sánh trực tiếp với thời gian đáp ứng Request–Response đo trên RS-422.

### 2.2 Các nâng cấp đã triển khai
1. **Bộ lọc thông minh `Ẩn poll lặp` (`OnlyMeaningfulPackets`)** (`ViewModels/EthernetSnifferViewModel.cs`, `Views/EthernetSnifferView.xaml`):
   - Tự động ẩn các gói TCP ACK thuần (`MELSOFT (Control)` `[16]`) và các khung poll lặp lại giống hệt nhau (loại bỏ nhiễu ~485–496 gói/giây từ HMI, rút gọn hàng chục nghìn gói xuống ~15–20 dòng đại diện).
   - Bỏ qua 2 byte `TransactionId` của Modbus TCP và header sequence tăng dần của MELSOFT khi so sánh lặp; luôn giữ lại mọi gói `Write`, `Exception` và các gói có thay đổi dữ liệu/độ dài.
2. **Cây cấu trúc 4 tầng OSI (`OsiLayerNode` + `TreeView`) & Hex/ASCII Dump** (`Models/EthernetSnifferModels.cs`, `Services/EthernetSnifferService.cs`, `Views/EthernetSnifferView.xaml`):
   - **Tầng 2 - Ethernet II**: MAC Nguồn, MAC Đích, EtherType.
   - **Tầng 3 - IPv4 / ARP**: IP Nguồn, IP Đích, Protocol (`TCP (6)` / `UDP (17)`), TTL.
   - **Tầng 4 - TCP / UDP**: Source Port, Destination Port, Flags (`SYN/ACK/PSH/FIN/RST`), Seq/Ack.
   - **Tầng Ứng dụng**: Nhận diện `MELSEC / GOT`, `SLMP 3E`, `Modbus TCP` đặt cạnh bảng Hex + ASCII Dump 16 byte/dòng (cho phép bôi đen copy).
3. **Chuẩn hóa bảng gói tin**:
   - Đổi tiêu đề cột sang tiếng Việt hoàn toàn: `#`, `Thời gian`, `Nguồn`, `Đích`, `Giao thức`, `Độ dài`, `Thông tin / Tóm tắt`.
   - Tô màu nổi bật cột `Thông tin / Tóm tắt`: `Request` màu vàng (`ColorWarnBrush`), `Response` màu xanh lá (`ColorOKBrush`).

---

## 3. Phân Biệt Giao Thức Thực Tế: SLMP 3E Binary vs MELSOFT / GOT (`57 00` / `D7 00`)

### 3.1 Luồng SCADA ↔ PLC FX5U (Port `5007` — Chuẩn MC Protocol 3E Binary)
- Tuân thủ đặc tả công khai trong *MELSEC Communication Protocol Reference Manual* (trang 42–43, 63):
  - Subheader cố định: `50 00` (Request) / `D0 00` (Response).
  - Mã lệnh 2 byte little-endian tại offset `[11..12]`: `0x0401` (`Batch Read`), `0x1401` (`Batch Write`), `0x0403` (`Random Read`), `0x1402` (`Random Write`).
- Trên giao diện Sniffer (khi lọc `Port 5007`), hệ thống đã giải mã trực tiếp theo đúng manual, ví dụ:
  - `SLMP 3E Req: Batch Read (Ghi/Đọc hàng loạt) ➔ Thiết bị: D750, Điểm/Từ: 40`
  - `SLMP 3E Req: Batch Read ➔ Thiết bị: D2500, Điểm/Từ: 3`
  - `SLMP 3E Req: Batch Write ➔ Thiết bị: M4550, Điểm/Từ: 1`

### 3.2 Luồng HMI GS2107 ↔ PLC FX5U (Port `5562` — MELSOFT Connection `57 00` / `D7 00`)
- **Phát hiện thực tế khi nối sa bàn**: HMI GS2107 (`192.168.3.10:5001`) giao tiếp với PLC FX5U (`192.168.3.250:5562`) bằng giao thức **MELSOFT Connection (`57 00` / `D7 00`)** — đây là giao thức nội bộ của Mitsubishi không công bố bảng mã lệnh từng byte trong *MC Protocol Reference Manual*.
- **Đối chiếu thực nghiệm từ gói tin thật bắt trên sa bàn** (trong 41.539 gói tin, tốc độ `~485–496 pkt/s`, `RTT TB = 2.01 ms`):
  - Chu kỳ poll đọc màn hình HMI lặp lại các gói mang lớp lệnh **`0x04`** tại offset `45..46` (Request `57 00`) và `47..48` (Response `D7 00`): `04 10` (`73B`/`55B`), `04 11` (`101B`/`63B`, `111B`/`65B`), `04 13` (`61B`).
  - Khi thao tác ghi trực tiếp trên màn hình HMI (3 lần bấm nút ghi liên tiếp), đều phát sinh cặp khung mang mã lệnh **`14 18`** (lớp lệnh **`0x14`**, Request `75B` / Response `53B`).
- **Cài đặt trong `EthernetSnifferService.TryDecodeMelsoftReadWrite`**:
  - Đọc byte lớp lệnh tại offset `45` (Request `57 00`) và `47` (Response `D7 00`): `0x04` → gắn nhãn `[READ ...]`, `0x14` → gắn nhãn `[WRITE ...]`.
  - **Giới hạn trung thực cần nêu rõ trong báo cáo**: Quy tắc `READ (0x04)` / `WRITE (0x14)` cho khung `57 00` / `D7 00` là **nhận diện theo mẫu thực nghiệm trên cặp FX5U–GS2107**, không phải đặc tả công khai từ manual Mitsubishi; nếu đổi sang thế hệ PLC/HMI khác có phần header mở rộng khác độ dài thì offset `45`/`47` có thể thay đổi.

---

## 4. Trạng Thái Kiểm Chứng Hiện Tại

- **Biên dịch WPF (`Mang-truyen-thong_v0.csproj`)**: `0 Warning(s), 0 Error(s)`.
- **Kiểm thử tự động ngoại tuyến (`MangTruyenThong.SlmpTests`)**: **158 PASS, 0 FAIL** (bao gồm `T01`–`T74`).
- **Thực nghiệm phần cứng đã xác nhận qua ảnh chụp màn hình**:
  - Kết nối thành công SCADA ↔ PLC FX5U (`192.168.3.250:5007`) và giải mã đúng `Batch Read`/`Batch Write` SLMP 3E.
  - Bắt thụ động thành công Port Mirroring HMI GS2107 (`192.168.3.10:5001`) ↔ PLC FX5U (`192.168.3.250:5562`) ở tốc độ `~485–496 pkt/s`, đo `RTT TB` dao động `2.01 – 2.52 ms`, lọc gọn còn ~15–20 dòng tiêu biểu và bắt chính xác 3/3 thao tác `WRITE 14 18` từ HMI.

---

## 5. Ranh Giới Kiến Trúc & Điểm Cần Tách Bạch Khi Bảo Vệ Trước Hội Đồng

### 5.1 Quan hệ giữa ESP32 Gateway và Ethernet Sniffer (Không mâu thuẫn, bổ trợ lẫn nhau)
- **Cấu hình ESP32 Gateway (`GWCP / GWCF` qua UART0)** và **Ethernet Sniffer (Port Mirroring TP-Link ES205G)** là hai chức năng bổ trợ trong cùng mục `ESP32 Gateway & Mirroring`:
  - Sub-tab Gateway dùng để nạp cấu hình ánh xạ và lịch poll cho cầu nối **Modbus TCP (`W5500 192.168.3.80:502`) ↔ Modbus RTU (`MAX485 RS-485`)**.
  - Sub-tab Ethernet Sniffer dùng để giám sát thụ động lưu lượng mạng, có sẵn bộ lọc **`Modbus TCP (502)`** để kiểm chứng chính lưu lượng đi qua ESP32 Gateway, song song với **SLMP (`:5007`)** và **MELSOFT (`:5562`)**.
- **Liên kết với hướng nghiên cứu E2 (Chất lượng 4 chiều)**:
  - Các gói phản hồi đọc **Modbus TCP Read (`FC 01..04`)** từ IP của Gateway (`192.168.3.80:502`) được `TransactionTraceViewModel` gắn nhãn **`GatewayCachedUnknownAge`**, phản ánh trung thực rằng dữ liệu đi qua Gateway lấy từ cache nội bộ chứ không xác định được tuổi thật trên bus RS-485 như khi bắt trực tiếp qua Sniffer RS-485.

### 5.2 Hai điểm cần tách bạch rõ trong báo cáo & khi trả lời hội đồng
1. **Phân biệt "ESP32 Gateway" với "ESP32 Sniffer (RMT)"**:
   - **ESP32 Gateway (`W5500 + MAX485`)**: nút chuyển đổi giao thức chủ động (`Modbus TCP ↔ Modbus RTU`).
   - **ESP32 Sniffer**: nút thu thập thụ động xung vật lý `RS-485 / RS-422` gửi về SCADA.
   - Luôn gọi rõ tên từng thiết bị trong báo cáo, không gộp chung là "ESP32".
2. **Tách riêng vai trò của ESP32 Gateway khỏi luồng phân loại chính `D751`**:
   - Luồng phân loại mã vạch chính trên sa bàn là `Cảm biến → PLC FX5U ↔ SCADA (:5007) ↔ Matrix 220` (VFD điều khiển qua RS-485).
   - **ESP32 Gateway (`:502`)** là hạ tầng cầu nối đa giao thức có thật dùng để cấu hình `GWCP/GWCF` và minh họa bài toán `GatewayCachedUnknownAge`; không gán nhầm Gateway vào chu kỳ phân loại `D751` và không dùng gói `:502` thay thế cho phép đo độ trễ thời gian thực trên bus RS-485/RS-422.

### 5.3 Sơ đồ đấu nối 5 cổng Switch TP-Link ES205G đã chốt
- **Port 1**: PLC FX5U (`192.168.3.250` — SLMP `:5007`, MELSOFT `:5562`) — *Mirrored Source*
- **Port 2**: HMI GS2107 (`192.168.3.10` — `:5001`) — *Mirrored Source*
- **Port 3**: Camera đọc mã Matrix 220 (`192.168.3.70` — `:51236` / `:1000`) — *Mirrored Source*
- **Port 4**: PC / SCADA (`192.168.3.99`) — *Mirroring Destination (nhận bản sao + điều khiển)*
- **Port 5**: ESP32 Gateway W5500 (`192.168.3.80:502`) — *Mirrored Source* (kèm cổng USB UART0 nối PC để cấu hình `GWCP/GWCF` và monitor log)


---

## 6. Sửa Lỗi Bắt Gói RS-422 Full-Duplex (HMI ↔ PLC FX5U @ 19200 bps, 8O1) — 22/11/2026

### 6.1 Khắc phục lỗi mất gói `0xFE` trong firmware `ESP_RS422_v2.ino`
- **Hiện tượng ban đầu:** Khi chạy RS-422 giữa HMI và PLC ở `19200 bps (8O1)`, giao diện hiển thị `Tx: 0 | Rx: 0` kèm cảnh báo đỏ `1 MẤT GÓI (0xFE)` trên đồ thị dao động ký; chỉ lọt được vài gói dò ngắn 7–9 byte (`00 10 02 F1 FF 10 03`).
- **Nguyên nhân gốc rễ:** Trong `reference/ESP_RS422_v2/ESP_RS422_v2.ino` (`setup()`), `Serial.setTxBufferSize(8192)` bị gọi **sau** `Serial.begin(921600)`. Trên ESP32 Arduino Core, gọi `setTxBufferSize()` sau `Serial.begin()` bị bỏ qua nên bộ đệm phát UART chỉ còn kích thước FIFO mặc định (~128 byte). Khi `txTask` kiểm tra `Serial.availableForWrite() < (int)(sz + 6)`, mọi khung MELSEC bình thường (77–148 byte dữ liệu, tương ứng >120 byte payload RMT) đều bị hủy và phát khung báo tràn `0xFE`.
- **Đã sửa:** Đảo `Serial.setTxBufferSize(8192);` lên **trước** `Serial.begin(921600);`. Sau khi nạp lại firmware, ESP32 bắt ổn định hàng trăm gói liên tục (77 B, 78 B, 148 B), hết hoàn toàn cảnh báo `0xFE`.

### 6.2 Khắc phục lỗi hiển thị `LỖI SUM` trong `ModbusDeepAnalyzer.cs`
- **Hiện tượng:** Tỷ lệ lỗi tầng giải mã (`PulseDecoderService` / `ProtocolParserService.CheckMelsecSum`) báo `0.00%`, nhưng toàn bộ các dòng trên DataGrid lại hiển thị `LỖI SUM` và bộ đếm `Lỗi` tăng tương ứng.
- **Nguyên nhân:** `ProtocolParserService.CheckMelsecSum` kiểm tra theo chuẩn MELSEC FX (`[10 02][Data...][10 03][SUM 2B ASCII]`), trong khi `ModbusDeepAnalyzer.CheckMelsecSum` (được gọi đè sau đó qua `ApplyTo`) lại giả định 1 byte checksum nằm **trước** ETX (`[SUM 1B][10 03]`, tại `raw.Length - 3`).
- **Đã sửa:** Cập nhật `CheckMelsecSum`, `CalcMelsecSum` và phần phân rã `ETX + Sum` trong `Services/ModbusDeepAnalyzer.cs` để hỗ trợ cả bố cục chuẩn `[10 03][SUM 2B ASCII / 1B]` lẫn fallback `[SUM 1B][10 03]`, đồng thời sửa logic tìm `DLE ETX (10 03)` ở cả `ProtocolParserService.cs` và `ModbusDeepAnalyzer.cs` để bỏ qua cặp mã phụ `10 10` theo đúng đặc tả **Format 5** (*MELSEC Communication Protocol Reference Manual.pdf*, mục 4.2–4.3, trang 35, 37, 39). Kiểm chứng `dotnet build`: `0 Warning(s), 0 Error(s)`.

### 6.3 Cơ chế chọn Baudrate trên giao diện RS-422
- Đường truyền USB giữa **ESP32 ↔ PC** luôn cố định ở `921600 bps` (không phụ thuộc ô chọn `Baudrate` trên thanh công cụ).
- Ô chọn `Baudrate` (`9600 / 19200 / 38400 / 57600 / 115200`) dùng để gửi lệnh `SET:{baud}` xuống ESP32 đặt ngưỡng thời gian nghỉ cắt gói RMT `idleUs` (`6000 / 4000 / 3000 / 2500 / 1500 µs`).
- Nên chọn sẵn đúng bằng baudrate thật của HMI–PLC (ví dụ `19200`) để tránh cắt nhầm gói (nếu đặt cao hơn) hoặc gộp gói (nếu đặt thấp hơn) ở những khung đầu tiên, trước khi `PulseDecoderService` tự nhận diện lại sau 3 khung ổn định (`BAUD_SWITCH_CONFIRM_COUNT = 3`).

---

## 7. Khung So Sánh 3 Mô Hình Kết Nối & Giám Sát HMI – PLC (Cho Phần Trình Diễn / Báo Cáo)

### 7.1 Ba mô hình đối chiếu
1. **RS-422 trực tiếp + Passive Sniffer (ESP32 RMT 2 kênh):**
   - *Vị trí:* Đứng ngoài đường truyền (tap song song 4 dây Tx/Rx, `DE=LOW, RE=LOW`).
   - *Đặc điểm:* Không thêm độ trễ (`0 ms` overhead), rút ESP32 thì HMI–PLC vẫn chạy; quan sát được dạng sóng vật lý, baud/parity và $\Delta t$ Request–Response, nhưng bị giới hạn tốc độ nối tiếp (`19.2 kbps`).
2. **Qua Gateway trung gian (ESP32 W5500 Modbus TCP ↔ Serial):**
   - *Vị trí:* Nằm **giữa** đường truyền (In-line, chuyển đổi giao thức và poll định kỳ theo `PeriodMs`).
   - *Đặc điểm:* Kết nối được thiết bị nối tiếp cũ lên Ethernet cho nhiều client, nhưng **tăng độ trễ end-to-end** (trễ 2 chặng + chu kỳ poll, dữ liệu gắn nhãn `GatewayCachedUnknownAge`) và là điểm lỗi đơn (ngắt Gateway = mất liên lạc).
3. **Ethernet + Port Mirroring (Switch TP-Link ES205G SPAN + Npcap):**
   - *Vị trí:* Ngoài luồng (Out-of-band, Switch nhân bản lưu lượng sang cổng monitor).
   - *Đặc điểm:* Băng thông `100 Mbps`, độ trễ cực thấp (~2 ms RTT thực nghiệm trên MELSOFT), không làm gián đoạn HMI–PLC, gom được đa thiết bị (PLC FX5U + HMI GS2107 + Matrix 220) nhưng không thấy dạng sóng vật lý lớp 1.

### 7.2 Mẫu số chung & 4 chỉ số định lượng để so sánh công bằng
Để so sánh 3 mô hình trên cùng một mặt bằng, cố định **cùng một tác vụ giao tiếp** (đọc/ghi chu kỳ cùng tập thanh ghi giữa thiết bị điều khiển và PLC trong cùng khoảng thời gian/số chu kỳ) và đối chiếu 4 chỉ số đầu ra:
1. **Độ trễ vòng lặp (Request → Response RTT, `ms`):** $\Delta t$ giữa hỏi và đáp trên RS-422 vs qua Gateway (`PeriodMs` + TCP) vs Ethernet Mirroring (`RTT TB`).
2. **Thông lượng / Tần suất cập nhật (Transactions/s hoặc Frames/s):** Số chu kỳ hỏi–đáp hoàn thành trong cùng đơn vị thời gian.
3. **Hiệu suất đóng gói (Payload hữu ích / Tổng bit truyền trên dây):** So sánh chi phí bit Start/Stop/Parity + STX/ETX/Sum (RS-422) với MBAP/TCP/IP (Gateway) và Ethernet/IP/TCP/SLMP.
4. **Độ toàn vẹn & Khả năng chịu lỗi bộ giám sát:** Tỷ lệ lỗi CRC/Sum/Timeout (%) và bài kiểm chứng ngắt nguồn bộ giám sát (Sniffer thụ động & Port Mirroring không ảnh hưởng vận hành, Gateway gây mất kết nối).

### 7.3 Kết luận thiết kế trình diễn (Không cần màn hình Live 3 cột song song)
- Do trên sa bàn vật lý **HMI – PLC không thể chạy đồng thời cả 3 kiến trúc** (RS-422 trực tiếp, Gateway trung gian, Ethernet Mirroring) trong cùng một thời điểm, việc làm một màn hình Live View đặt 3 luồng chạy song song cạnh nhau là **không cần thiết và không thực tế**.
- **Hướng trình diễn hợp lý nhất là đo từng phiên độc lập (Run-by-Run Benchmark):**
  1. Demo trực tiếp từng chế độ trên chính tab riêng của nó (`Kênh RS-422`, `ESP32 Gateway & Mirroring`) để chứng minh khả năng thu thập và phân tích thật (dạng sóng vật lý, bảng ánh xạ/poll Gateway, cây OSI Ethernet).
  2. Chạy mỗi chế độ trong cùng 1 kịch bản/thời lượng (ví dụ 30–60 giây), lấy các chỉ số tổng kết (`RTT TB / P95`, `Frames/s`, `Tỷ lệ lỗi %`, `Overhead`) qua **Xuất CSV** hoặc ảnh chụp kết quả, rồi tổng hợp thành **1 bảng/biểu đồ đối chiếu** trên slide/báo cáo (hoặc nếu mở rộng trong app sau này thì chỉ cần chức năng nạp/lưu **Snapshot kết quả từng lần chạy** để đặt cạnh nhau, chứ không cần 3 luồng Live cùng lúc).

---

## 8. Phân Tích Giới Hạn Phần Cứng RMT (256 Items) Như Một Kết Quả Nghiên Cứu (22/11/2026)

### 8.1 Tính tất định & Khả năng dự đoán trước của lỗi cắt khung `186–195 B`
- Lỗi `LỖI SUM` trên các khung `186 B` và `195 B` **không phải lỗi ngẫu nhiên** do nhiễu đường truyền hay sai baudrate, mà là **hiện tượng tất định (100% dự đoán được)** bắt nguồn từ giới hạn RAM phần cứng của ngoại vi RMT trên ESP32 (`driver/rmt.h` legacy):
  - ESP32 chỉ có tổng cộng **8 memory block × 64 items = 512 `rmt_item32_t`**.
  - Khi giám sát RS-422 toàn song công 2 kênh trên 1 ESP32 (`RMT_CH_0` và `RMT_CH_1` trong `ESP_RS422_v2.ino`), mỗi kênh chỉ được cấp **`mem_block_num = 4` → tối đa 256 `rmt_item32_t`** (tương đương tối đa ~512 cạnh chuyển mức logic LOW↔HIGH).
  - Một byte UART `8O1` tiêu tốn trung bình 1–3 `rmt_item32_t` tùy mật độ bit `0/1` trong dữ liệu (byte `0x00` tốn ít cạnh hơn byte có nhiều bit xen kẽ). Vì vậy:
    - Khung ngắn (`77 B` / `78 B`): luôn nằm dưới 256 items → **100% `OK`**.
    - Khung poll gộp nhiều biến rời rạc (`186 B` / `195 B`): chạm trần **256 items** (tùy mật độ chuyển bit của payload mà bị cắt ở byte 186 hoặc 195, dừng đột ngột trước `DLE ETX 10 03`, ví dụ `... E2 00 00`) → **100% `LỖI SUM`**.
- **Lưu ý:** Giới hạn này **không phụ thuộc baudrate** (9600 hay 115200 bps đều có cùng số cạnh chuyển mức cho cùng một chuỗi byte).

### 8.2 Giá trị học thuật khi đưa vào báo cáo / bảo vệ đồ án
1. **Định lượng được ranh giới khả năng của bộ Sniffer chi phí thấp (1 ESP32):** Xác định rõ ngưỡng trần ~256 `rmt_item32_t`/kênh khi chạy song công 2 kênh với Arduino legacy RMT driver.
2. **Tách bạch "Lỗi đường truyền thật" vs "Giới hạn thiết bị đo":** Chứng minh được HMI ↔ PLC vẫn vận hành bình thường không báo lỗi; phần mềm SCADA phân biệt được khung thiếu `DLE ETX (10 03)` ở vùng >180 byte là do **bão hòa bộ đệm phần cứng RMT** chứ không phải lỗi truyền thông giữa HMI và PLC.
3. **Luận cứ so sánh kiến trúc:** Làm nổi bật ưu thế của **Ethernet Port Mirroring** (bắt trọn gói lên tới MTU 1500 byte ở 100 Mbps, không bị giới hạn 256 xung RMT) so với mạch bắt xung nối tiếp chi phí thấp.
4. **Hướng nâng cấp đã xác định:** Dùng 2 ESP32 (`mem_block_num = 8` → 512 items/kênh) hoặc nâng cấp lên ESP-IDF v5 `driver/rmt_rx.h` hỗ trợ DMA không giới hạn 256 items.

### 8.3 Lý giải sự khác biệt giữa lần test trước (TK4S / màn hình ít biến) và hiện tại
- **Lúc test với TK4S (RS-485 Modbus RTU):** Khung hỏi Modbus RTU chỉ dài **8 byte**, khung đáp vài thanh ghi chỉ **7–25 byte** → số xung RMT rất nhỏ, không bao giờ chạm trần 256 items.
- **Lúc test HMI – PLC với màn hình ít biến:** Khung poll MELSOFT chỉ dài quanh **77–78 byte** (như các gói `77 B` / `78 B` vẫn đạt `OK` 100% hiện nay) → nằm gọn dưới 256 `rmt_item32_t`.
- **Hiện tại (màn hình HMI nhiều đối tượng / địa chỉ rời rạc hơn):** Do màn hình đang mở giám sát thêm nhiều biến rời rạc (thể hiện qua các khối 8-byte lặp `C9..CE`, `DD..E2` trong hex dump), kích thước khung poll gộp vượt ngưỡng ~180–195 byte, chạm đúng trần 256 `rmt_item32_t` của `mem_block_num = 4`.
- *Kiểm chứng đối chứng:* Chuyển HMI sang trang ít tag hơn sẽ thấy kích thước gói giảm về `77–120 B` và tỷ lệ lỗi tự động quay về `0.00%`.

### 8.4 Cải tiến chẩn đoán trên SCADA (`ModbusDeepAnalyzer.cs`)
- Trước đây, khi một khung dài (`186 B` / `195 B`) bị cắt ngang trước khi có `DLE ETX (10 03)`, `ModbusDeepAnalyzer` vẫn gán cứng 3 byte cuối (`len - 3`) làm `Sum + ETX` và báo nhầm là `LỖI SUM` (dễ hiểu nhầm thành lỗi đường truyền).
- Đã cập nhật `BuildStatusText` và `AnalyzeMelsec` trong `Services/ModbusDeepAnalyzer.cs`:
  - Khi khung có `STX (10 02)` nhưng **không có `DLE ETX (10 03)`**, trạng thái hiển thị rõ thành **`THIẾU ETX (CẮT KHUNG)`** (thay vì `LỖI SUM`), không gán bừa 3 byte cuối thành `Sum + ETX`, và ghi rõ chẩn đoán: *không phải lỗi đường truyền HMI–PLC mà do vượt ngưỡng 256 `rmt_item32_t` (`mem_block_num=4`) của ESP32*.

---

## 9. Kiểm Tra Toàn Bộ Logic Bộ Giải Mã Hiện Tại & Nối Bộ Giải Mã Modbus TCP (`01/12/2026`)

> Phạm vi rà soát: Toàn bộ chuỗi giải mã đang hoạt động từ tầng xung phần cứng RMT ESP32, khôi phục bit UART, kiểm tra checksum/CRC, bóc tách cấu trúc & thanh ghi thiết bị trên **RS-485**, **RS-422**, **Sniffer Ethernet (ES205G)**, **SLMP Client**, **Gateway Diagnostics**, **Tracing E2**, cùng các lớp legacy.

### 9.1 Tổng quan 5 luồng giải mã đang vận hành thực tế

| Luồng / Giao diện | Chuỗi lớp xử lý chính | Quy chuẩn / Manual căn cứ | Đầu ra trên UI |
| :--- | :--- | :--- | :--- |
| **Kênh RS-485 (Modbus RTU)** | `_rs485Demux` (`Rs422DemuxService`) → `Rs485RmtService` → `ModbusRtuParserService` → `Rs485RmtFrame.ToNetworkFrameItem` → **`ModbusDeepAnalyzer.Shared.ApplyTo`** | • Chuẩn Modbus RTU CRC-16 (`0xA001`) + biến thể đảo byte Autonics TK4S (`Crc16Utility.VerifyCrc16Flexible`)<br>• `Manual/RTU_TK4S.md` (Slave 1)<br>• `Manual/Delta-VFD-EL-Series-Users-Manual.pdf` Ch.4 §3.5 tr. 4-79…4-81 & `Manual/RTU_VFD.md` (Slave 2) | Bảng Tx/Rx RS-485, đồ thị dao động ký (`Durations`/`Levels` theo baudrate), popup `Bộ Giải Mã Gói Tin` |
| **Kênh RS-422 (Song công 4 dây)** | `Rs422Demux` (`Rs422DemuxService`) → `PulseDecoderService` → `MainViewModel.OnPulseDecoded` → `ProtocolParserService.ParseMelsecFrame` → **`ModbusDeepAnalyzer.Shared.ApplyTo`** *(reclassify sang `Rs485RmtService` nếu kênh 0/1 chạy Modbus RTU hợp lệ)* | • *MELSEC Communication Protocol Reference Manual.pdf* (Format 5: `DLE STX 10 02`, `DLE ETX 10 03`, DLE escape `10 10`, Sum Check ASCII 2B) | 2 bảng `Kênh 0: Master (Tx)` / `Kênh 1: Slave (Rx)`, dao động ký 4 dây, popup `Bộ Giải Mã Gói Tin` |
| **Sniffer Ethernet (TP-Link ES205G)** | `EthernetSnifferService` (SharpPcap + PacketDotNet) → **`ModbusTcpPayloadDecoder`** (cổng `:502`) / `ParseSlmpDetail` / `TryDecodeMelsoftReadWrite` → `EthernetSnifferViewModel` | • *Modbus Application Protocol Spec V1.1b3* & *Modbus TCP/IP Guide V1.0b* + `ModbusDeviceRegistry` (cổng `:502`)<br>• *MC Protocol Ref Manual* (`SLMP 3E/4E`: `50 00 / D0 00 / 54 00 / D4 00`)<br>• Mẫu thực nghiệm `MELSOFT / GOT` (`57 00 / D7 00`) | Bảng gói Ethernet (`Tóm tắt`, bộ lọc `Ẩn poll lặp`), cây 4 tầng OSI + Chi tiết giải mã + Hex/ASCII Dump |
| **SLMP Client trực tiếp (:5007) & Gateway (`GWCP/GWCF`)** | `SlmpTcpIoService` (`50 00 / D0 00` LE) · `GatewayConfigCodec` · `GatewayDiagnosticsCodec` · `ModbusTcpProbeService` | • *MC Protocol 3E Binary* (`0x0401`, `0x1401`, EndCode `[9..10]`, data `[11..]`, bit-unit pack bit 4)<br>• Đặc tả nhị phân `GWCF` V1/V2 (12 section) & `GWCP` (`0x36`, `0x37`, `0x41`, `0x45`, `0x70`) | Tab `Điều Khiển PLC FX5U`, `Cấu hình Gateway`, `Chẩn đoán & Hiệu năng` |
| **Truy vết & Độ trễ (Hướng E2)** | `SemanticTagRegistry.DecodeModbusRtuFrame` (nhận từ `Rs485RmtService` & `EthernetSnifferViewModel`) | • Hồ sơ chuẩn hóa trong `SemanticTagRegistry` (Delta VFD-EL, Autonics TK4S + JSON cấu hình ngoài) + badge 4 chiều `DataQualityBadge` | Tab `Truy Vết & Độ Trễ (E1–E4)` (nhãn `ValidSwappedCrc`, `GatewayCachedUnknownAge`, tuổi cache từ GWCP) |

> **Các lớp Legacy / không nằm trong luồng chính:**
> - `RmtDecoderService.cs` + `SerialSnifferService.cs`: sử dụng khung ngắt `0xFFFFFFFF` kiểu cũ; `SerialSnifferService` tách luồng `SerialPort` riêng cho `WaveformViewModel`, không chạy trong 2 tab `Kênh RS-485` / `Kênh RS-422` (`0xA5`).
> - `ModbusTcpParserService.cs`: chỉ được `ProtocolParserService.ParseEthernetFrame` gọi cho bài test/tái tạo khung thô 54 byte; luồng bắt gói thật `Sniffer ES205G` dùng `EthernetSnifferService` + `PacketDotNet`.

---

### 9.2 Chi tiết logic hoạt động của từng tầng giải mã

#### 1) Tầng tách khung ESP32 (`Rs422DemuxService.cs`)
- Nhận luồng byte từ cổng COM ở tốc độ cố định **921600 bps**, tìm header `0xA5` theo định dạng `[0xA5][Ch][LenL][LenH][Payload][CRC16_L][CRC16_H]`, chặn header giả khi `payloadLen > 8192` (`MaxPayloadLength`), đối chiếu **CRC-16/CCITT** (`Poly 0x1021, Init 0xFFFF`) trên `[Header 4B + Payload]`.
- Kênh điều khiển:
  - `0xFF` (`ChannelStatus`): hỗ trợ biến thể **5 byte** `[deviceId][mode][baudL][baudH][overflow]` (`ESP_RS485_v2` `deviceId=1`, `ESP_RS422_v2` `deviceId=2`) và biến thể **4 byte** (`ESP_RS422_485_v4`, `deviceId=null`) để khóa đúng cặp cổng COM ↔ board.
  - `0xFE` (`ChannelOverflow`): báo mất gói UART TX trên ESP32 (phát event mọi lần, giới hạn log 1 lần/giây).
- **Quy đổi đơn vị xung RMT 16-bit** (`1 tick = 0.25 µs`):
  - Kênh `0/1` (RS-422): quy đổi tick → `µs` trước khi đẩy cho `PulseDecoderService`.
  - Kênh `2/3` (RS-485): **giữ nguyên đơn vị tick** cho `Rs485RmtService` để tránh sai số làm tròn cộng dồn khi lấy mẫu UART trên khung dài (*Slave Response*).

#### 2) Tầng khôi phục bit UART từ xung RMT (`Rs485RmtService.cs` & `PulseDecoderService.cs`)
- **Tự nhận diện Baudrate:** lọc xung hợp lệ rồi gom cụm xung 1-bit theo 5 tốc độ chuẩn (`9600`, `19200`, `38400`, `57600`, `115200 bps`); nếu đổi baud ổn định qua **3 khung liên tiếp** thì tự gửi `SET:{baud}\n` xuống ESP32 cập nhật `idleUs`.
- **Khôi phục byte (`DecodeUartPure`):** tái tạo trục thời gian mức logic (pad `4 * bitTime` mức `1` cuối mảng), bám cạnh xuống `1 → 0` của Start bit (kiểm tâm Start tại `40%` `bitTime`), lấy mẫu **3 điểm Majority Voting (`35%, 45%, 55%`)** cho 8 data bit LSB-first, kiểm tra Stop bit ở `(frameSize - 0.7) * bitTime`.
- **Giải mã kép (Dual-frame):** thử đồng thời `frameSize = 10` (`8N1`) và `frameSize = 11` (`8E1/8O1`):
  - `Rs485RmtService`: ưu tiên bản qua `Crc16Utility.VerifyCrc16Flexible` (`8N1` trước `8E1/8O1`), chống trùng lặp trong **5 ms** (`DedupWindowMs`), phân biệt lệnh ghi Master với bản **Echo Slave `FC 0x05/0x06`** nếu nhận lại đúng 8 byte y hệt trong vòng **150 ms**.
  - `PulseDecoderService`: thử `8O1` vs `8N1` và kiểm đồng thời Sum MELSEC / CRC Modbus; nếu kênh `0/1` không khớp MELSEC nhưng CRC Modbus hợp lệ thì tự đổi `µs → tick (×4)` và định tuyến sang `Rs485RmtService.PushPulseFrame`.

#### 3) Tầng giải mã sâu RS-485 / RS-422 (`ModbusDeepAnalyzer.cs`, `ModbusDeviceProfile.cs`, `ModbusTcpPayloadDecoder.cs`)
- **Ưu tiên nhận diện:** `(1) MELSEC FX (đầu 10 02 hoặc 0x06/0x15)` → `(2) Modbus RTU (Slave 0..247 + FC chuẩn hoặc Exception | 0x80)` → `(3) Unknown`.
- **Bản đồ thiết bị `ModbusDeviceRegistry`** (`Models/ModbusDeviceProfile.cs`):
  - `SlaveId = 1` (**Autonics TK4S**): `0x03E8 (PV, °C)`, `0x03E9 (SV, °C)`, `0x03EA (MV, %)` — `Scale = 1.0`, `Decimals = 1`, `IsSigned = true`.
  - `SlaveId = 2` (**Delta VFD-EL**): `0x0107..0x010F` (Parameter), `0x2000 (CMD)`, `0x2001 (F-cmd, 0.01 Hz)`, `0x2002 (RST)`, `0x2100 (ERR)`, `0x2101 (STA bit-field)`, `0x2102 (F, 0.01 Hz)`, `0x2103 (H, 0.01 Hz)`, `0x2104 (A, 0.1 A)`, `0x2106..0x2117`.
  - Giải mã giá trị rời rạc `Command (0x2000)` / `ErrorCode (0x2100)` / `StatusWord (0x2101)` được gộp chung vào `ModbusTcpPayloadDecoder.DescribeDiscrete` & `FormatDecodedRegisterValue` để cả RS-485 RTU và Modbus TCP `:502` dùng chung một quy tắc.
- **Chẩn đoán CRC & Exception (`ModbusDeepAnalyzer`):** định vị byte CRC lệch (LSB/MSB), phân biệt rõ CRC chuẩn Modbus (`Low → High`) với CRC đảo byte (`High → Low` của Autonics TK4S), và giải thích nguyên nhân cho mã ngoại lệ `0x01..0x06`.
- **MELSEC FX (`AnalyzeMelsec`):** khử `DLE escape 10 10`, hỗ trợ `[10 03][SUM 2B ASCII / 1B]` lẫn fallback `[SUM 1B][10 03]`, đồng thời tách nhãn **`THIẾU ETX (CẮT KHUNG)`** khỏi **`LỖI SUM`** khi khung bị ESP32 RMT cắt trước `10 03`.

#### 4) Nâng cấp giải mã Modbus TCP `:502` trên Ethernet Sniffer (`EthernetSnifferService.cs` + `ModbusTcpPayloadDecoder.cs`)
- Trước `01/12/2026`, `EthernetSnifferService.TryParseModbusTcpDetail` mới đọc đến MBAP + `FC` + `ByteCount` (`Read Holding Regs Resp: 10 bytes`), chưa gắn tên thanh ghi hay quy đổi đơn vị kỹ thuật như bộ RS-485.
- **Đã nối bộ giải mã theo manual (`ModbusTcpPayloadDecoder`):**
  1. Xác thực header MBAP (`ProtoID == 0x0000`, đọc `TransId`, `MbapLen`, `UnitId`, `FC` Big-Endian).
  2. **Ghép cặp Request–Response theo khóa `(TransId, UnitId, FC)`** trong cửa sổ **10 giây** (giới hạn 512 entry, xóa sạch khi `StopCapture()`):
     - Request `FC 0x01..0x04`: liệt kê dải địa chỉ và tên viết tắt các thanh ghi khớp `ModbusDeviceRegistry` (ví dụ `@ 0x2100..0x2104 (ERR, STA, F, H, A), Qty=5`), lưu lịch chờ ghép.
     - Response `FC 0x03/0x04`: khi khớp Request, giải mã từng word 16-bit Big-Endian ra tên thanh ghi + giá trị kỹ thuật trên cả cột **Tóm tắt** lẫn ô **Chi tiết giải mã** bên dưới (ví dụ `F=8.00 Hz | H=8.00 Hz | A=1.8 A`); nếu **chưa bắt được Request khớp**, hiển thị rõ `"chưa có Req khớp để ánh xạ địa chỉ"` cùng giá trị raw từng word và **không suy đoán địa chỉ**.
     - `FC 0x05 / 0x06 / 0x10` & Exception `FC | 0x80`: giải mã trực tiếp thanh ghi điều khiển (`0x2000 → Stop/Run FWD/REV`, `0x2001 → Hz`, `0x03E9 → SV °C`) hoặc tên lỗi Modbus Exception chuẩn.

---

### 9.3 Các lỗi & điểm lệch kỹ thuật phát hiện trong đợt rà soát full

1. **[ĐÃ SỬA `01/12/2026`] Thiếu lời gọi `StorePendingRead` trong `ModbusDeepAnalyzer.AnalyzeModbusRtu`:**
   - *Hiện tượng trong code:* Hàm `StorePendingRead(slaveId, fc, startAddress, quantity)` tồn tại ở cuối `ModbusDeepAnalyzer.cs`, và `TakePendingRead` được gọi ở nhánh Response `FC 0x01..0x04`, nhưng nhánh Request `len == 8` (dòng 331–336) **chưa từng gọi `StorePendingRead`**. Do đó mọi Response `FC 0x03/0x04` chạy qua `ModbusDeepAnalyzer` (RS-485 RTU + popup `Bộ Giải Mã Gói Tin` + `DecoderSelfTest` Test 2 & Test 4) đều bị fallback `StartAddress = 0x0000` thay vì `0x03E8` (TK4S) hay `0x2100..0x2104` (Delta VFD).
   - *Đã khắc phục:* Bổ sung `if (crcOk) StorePendingRead(slaveId, fc, startAddress, quantity);` ngay trong nhánh Request `len == 8` của `AnalyzeModbusRtu`.
2. **Lệch offset phần trường chi tiết đối với khung GOT ↔ FX5U (`RS-422` mã `0x1111`):**
   - Thực nghiệm chụp tại popup `Bộ Giải Mã Gói Tin` (`19:24`) cho thấy chuỗi `77 bytes` bắt đầu bằng `10 02 00 00 FC 00 00 00 11 11 00 FF FF 03 00 00 00 34 00 ... 04 10 10 ... 10 03 42 33`. Trong đó cụm `00 FF FF 03 00` (`Net=00, PC=FF, I/O=0x03FF, Sta=00`) nằm ở offset `[10..14]` và mang chính opcode `04 10` giống luồng `MELSOFT (57 00)` qua Ethernet, chứ không phải cấu trúc MC 1E/3E ngắn (`IdxIo=4, IdxCmd=8`).
   - Do không có tài liệu công khai của Mitsubishi mô tả 8 byte bọc `00 00 FC 00 00 00 11 11`, `ModbusDeepAnalyzer.AnalyzeMelsec` hiện vẫn ánh xạ `[2..9]` theo offset 3E (nên `0x00FC` ở byte `4..5` và `0x1111` ở byte `8..9` chỉ dùng làm nhãn nhận dạng vị trí, không phải địa chỉ module/lệnh MC 3E chuẩn). Phần xác thực đường truyền (`10 02 ... 10 03`, khử `10 10`, Sum ASCII `42 33`) hoạt động chính xác.
3. **`DecodeUartPure` phân biệt `8N1` vs `8E1/8O1` nhờ Checksum/CRC, chưa kiểm tra giá trị bit Parity:**
   - Hàm `DecodeUartPure(..., frameSize=11)` trong cả `Rs485RmtService` và `PulseDecoderService` chỉ kiểm tra Stop bit ở vị trí `10.3 * bitTime` mà bỏ qua kiểm tra bit chẵn/lẻ tại vị trí thứ 9 (`9.45 * bitTime`). Khi Checksum đạt, cấu hình được phân biệt gián tiếp qua CRC/Sum (riêng `PulseDecoderService` gắn nhãn chuỗi `"Odd (8O1)"` cho mọi khung 11-bit qua check, còn `Rs485RmtService` ghi `"8E1/8O1"`).
4. **Quy tắc đoán cũ trong `ModbusRtuParserService` chỉ còn ở tầng phụ:**
   - `ModbusRtuParserService.ParseFrameDirectionAndSummary` vẫn giữ heuristic cũ (VD: `byteCount == 2` và `100..1500 → Nhiệt độ /10 °C`), nhưng trên UI RS-485 chính kết quả hiển thị luôn được `ModbusDeepAnalyzer.Shared.ApplyTo` ghi đè theo `ModbusDeviceRegistry`.
5. **Lớp legacy `ModbusTcpParserService` (không dùng trong Sniffer ES205G) thiếu gán `DestinationPort`:**
   - Trong `ModbusTcpParserService.ParseFullEthernetFrame`, code đọc `SourcePort` tại `[34..35]` nhưng bỏ sót `DestinationPort` tại `[36..37]` (mặc định `0`). Luồng bắt gói thật `Sniffer ES205G` không bị ảnh hưởng vì dùng `EthernetSnifferService` + `PacketDotNet`.

---

### 9.4 Trạng thái biên dịch & kiểm thử sau rà soát (`01/12/2026`)

- **Biên dịch WPF (`dotnet build "Mang-truyen-thong_v0\Mang-truyen-thong_v0.csproj" --no-restore`):** Thành công — **`0 Warning(s), 0 Error(s)`** (`bin\Debug\net8.0-windows\MangTruyenThong.dll`).
- **Kiểm thử tự động (`dotnet run --project "MangTruyenThong.SlmpTests\MangTruyenThong.SlmpTests.csproj" --no-restore`):** **`169 PASS, 0 FAIL, 169 total`** (bao gồm ca mới **`T84`** kiểm chứng `ModbusTcpPayloadDecoder` ghép cặp Request/Response `FC 0x03` `0x2100..0x2104` của Delta VFD, `FC 0x06` `0x2000 = 1 → Stop`, `FC 0x04` `0x03E8 = 0x001E → 30.0 °C` của Autonics TK4S, và trường hợp thiếu Request không suy đoán địa chỉ).


---

## 10. Chuẩn Hóa Giao Thức RS-422 (`MELSOFT / GOT` vs `MC Protocol 3C/4C`) & Giải Mã Thực Nghiệm Thanh Ghi (`02/12/2026`)

> Bổ sung kết quả đối chiếu tài liệu chính thức Mitsubishi (`Manual/`) cùng thí nghiệm đối chứng vi sai trên bus **RS-422 (HMI GS2107 ↔ PLC FX5U)** để hoàn thiện bộ giải mã `MelsoftSerialFrameDecoder` và tài liệu bảo vệ đồ án.

### 10.1 Đối chiếu chuẩn tài liệu: Vì sao RS-422 của HMI ↔ FX5U không phải `3C` hay `3E/1E`?

1. **Quy chuẩn MC Protocol** (*MELSEC Communication Protocol Reference Manual.pdf*, mục `4.1` tr. 30, `4.2` tr. 35, `4.3` tr. 38, `5.1` tr. 42):
   - **3E / 4E / 1E** là khung của **Ethernet**, không phải khung Serial RS-422. Nhãn cũ `"MELSEC FX (3E/1E nhị phân)"` trong `ModbusDeepAnalyzer` trước đây là đặt nhầm từ tên Ethernet sang.
   - Trên Serial (RS-232/422/485), MC Protocol dùng **1C / 2C / 3C / 4C**:
     - **3C frame** (Frame ID = **`F9`**) **chỉ hỗ trợ Format 1 → 4 (ASCII)**, không có dạng nhị phân `10 02 ... 10 03`.
     - **4C frame** (Frame ID = **`F8`**) là khung Serial duy nhất của MC Protocol hỗ trợ **Format 5 Binary** (`DLE 10H + STX 02H` … `Frame ID F8H` … `DLE 10H + ETX 03H` + `Sum Check` 2 ký tự ASCII, khử DLE `10 10` khi tính tổng & độ dài — *tr. 35, 37, 481–482*).
2. **Trên PLC FX5U** (*FX5 User's Manual (Serial Communication).pdf*, mục `2.8` tr. 44):
   - Cổng RS-485/RS-422 tích hợp của FX5U tách riêng hai giao thức: **`MELSOFT connection`** (dành cho phần mềm GX Works3 và HMI GOT/GS2107 nối trực tiếp CPU) và **`MELSEC communication protocol (1C/3C/4C frames)`** (dành cho thiết bị hãng thứ 3/PC đọc PLC).
   - Thực nghiệm bắt gói giữa **HMI GS2107 ↔ PLC FX5U** cho thấy cặp thiết bị đang chạy **`MELSOFT connection` qua RS-422**: mượn **quy tắc đóng khung & Sum Check của Format 5** (`10 02 ... 10 10 ... 10 03 + Sum 2B ASCII`), nhưng phần đầu không mang `F8H` (`4C`) mà mang header **`00 00 FC 00 00 00 11 11 00`** cùng chính tập lệnh **`04 10` / `04 11` / `04 13` / `14 10` / `01 40`** tương tự luồng **`MELSOFT / GOT` (`57 00` / `D7 00`)** trên Ethernet cổng `5562`.

---

### 10.2 Cấu trúc khung `MELSOFT / GOT Serial` rút ra từ thí nghiệm đối chứng (A/B test)

Thí nghiệm cách ly từng màn hình HMI (ở `9600` & `19200 bps`, `8O1`, **`Lỗi: 0`** trên toàn bộ phiên sạch):
- **Màn hình trống:** `0` gói tin trên bus (HMI chỉ poll tag hiển thị trên màn hình hiện tại).
- **Màn hình chỉ đèn `M1` vs chỉ đèn `M100`:** toàn bộ 77 byte `Tx` giống hệt nhau ngoại trừ 4 byte địa chỉ `[63..66]` (`01 00 00 00` = `1` vs `64 00 00 00` = `100`) và 2 byte Sum Check cuối (`42 32` `'B2' = 0xB2` vs `31 35` `'15' = 0x15`, lệch `+0x63 = 100 - 1`).
- **Lượt chuyển 5 màn hình (`Seq 14..217`):** phát hiện thêm màn đọc gộp `M100, M1000, M2000` qua lệnh **`04 11`** và màn **`M100 + D0`** (xác nhận mã vùng **`0x0020`** là thanh ghi **`D`**).

#### Bản đồ byte chuẩn hóa sau khi khử DLE escape (`10 10 → 10`)

| Thành phần | Vị trí (Request `Tx`) | Vị trí (Response `Rx`) | Mô tả & Giá trị thực tế |
| :--- | :--- | :--- | :--- |
| **STX** | `[0..1]` | `[0..1]` | `10 02` (`DLE + STX`) |
| **MELSOFT Subheader** | `logical[0..8]` | `logical[0..8]` | Cố định `00 00 FC 00 00 00 11 11 00` |
| **Access Route** | `logical[9..15]` (7B) | `logical[9..15]` (7B) | Tx: `FF FF 03 00 00 00 00` (CPU `0x03FF`); Rx: `00 FD 03 00 FF FF 03` |
| **BodyLen** | `logical[16..17]` | `logical[16..17]` | Độ dài phần thân tính từ Token (U16 LE, VD: `34 00` = 52B, `22 00` = 34B) |
| **Body Token** | `logical[18..21]` | `logical[18..21]` | Tx Request: `1C 02 16 14`; Rx Response: `9C 02 18 14` |
| **Đệm Token** | `20 byte 0x00` | `22 byte 0x00` | Khoảng đệm trước Opcode (`Tx`: `+24` từ Token; `Rx`: `+26` từ Token) |
| **Opcode** | `token + 24` | `token + 26` | **`04 10`** (Read Single/Block), **`04 11`** (Read Multi-point), **`14 10`** (Write), **`04 13`** (Read Ext/Status), **`01 40`** (Read CPU/RTC) |
| **ETX + Sum** | Đuôi khung | Đuôi khung | `10 03` (`DLE + ETX`) + Sum Check 2 byte ASCII (8 bit thấp tổng các byte giữa `STX..ETX` sau khi khử `10 10`) |

#### Chi tiết tham số bên trong Opcode (`04 10`, `14 10`, `04 11`)

- **Bảng mã nhóm thiết bị (`DeviceType`, U16 LE) — Đã xác thực đủ 11 thanh ghi FX5U qua thực nghiệm:**

| Mã `DeviceType` | Thanh ghi FX5U | Đánh số địa chỉ | Kiểu | Ví dụ thực nghiệm trong log |
| :---: | :---: | :---: | :---: | :--- |
| **`0x0001`** | **`M`** (Internal Relay) | Thập phân | Bit | `M1`, `M100`, `M207`, `M212`, `M1000`, `M2000`, `M2610` |
| **`0x0002`** | **`SM`** (Special Relay) | Thập phân | Bit | `SM400` (`02 00 90 01 ...`, `Qty=16` → Rx `09 4A...`) |
| **`0x0003`** | **`L`** (Latch Relay) | Thập phân | Bit | `L12` (`03 00 0C 00 ...`, `Qty=1`) |
| **`0x0008`** | **`S`** (Step Relay) | Thập phân | Bit | `S3` (`08 00 03 00 ...`), đọc gộp `04 11` và **ghi `14 10`** ON/OFF |
| **`0x0010`** | **`X`** (Input) | **Hệ Bát phân (Octal)** | Bit | `X1` (`10 00 01 00 ...` — trên dây `10` truyền thành `10 10` do DLE stuffing) |
| **`0x0011`** | **`Y`** (Output) | **Hệ Bát phân (Octal)** | Bit | `Y2` (`11 00 02 00 ...`) |
| **`0x0014`** | **`B`** (Link Relay) | **Hệ Hex** | Bit | `B0` (`14 00 00 00 ...`, `Qty=16`) |
| **`0x0020`** | **`D`** (Data Register) | Thập phân | Word | `D0`, `D1`, `D1018` (`20 00 00/01/FA 03`) |
| **`0x0021`** | **`SD`** (Special Register) | Thập phân | Word | `SD10680` (`21 00 B8 29 ...`, `Qty=3`) |
| **`0x0027`** | **`R`** (File Register) | Thập phân | Word | `R8` (`27 00 08 00 ...`, `Qty=1`) |
| **`0x0030`** | **`W`** (Link Register) | **Hệ Hex** | Word | `W10` (`30 00 10 00 ...`, `0x10` hex = `W10`) |

> Ghi chú thực nghiệm: HMI GS2107 không hỗ trợ theo dõi trực tiếp thanh ghi `T` / `C` bằng opcode đơn/gộp này trong phiên thử nghiệm.

- **Đọc / Ghi đơn vùng (`04 10` / `14 10` Request, tính từ byte đầu Opcode):**
  - `+2..+15`: `14 byte 0x00` (lưu ý `10` trong `04 10` / `14 10` truyền trên dây là `10 10` theo DLE stuffing; tương tự `DeviceType = 0x0010` của `X` cũng tự động nhân đôi thành `10 10 00`).
  - `+16..+17` (**`DeviceType`**, U16 LE): tra theo bảng 11 loại thanh ghi ở trên.
  - `+18..+21` (**`HeadAddress`**, U32 LE): địa chỉ bắt đầu (`M100 = 0x64`, `SM400 = 0x190`, `SD10680 = 0x29B8`, `W10 = 0x10`, `R8 = 0x08`...).
  - `+26..+27` (**`Quantity`**, U16 LE): số điểm/word (`1`, `3`, `16 = 0x10` cho `SM400` / `B0`...).
  - `+28..` (chỉ có ở **`14 10` Write**): dữ liệu ghi 16-bit LE dùng chung cho cả **Bit** và **Word** (`00 00` = OFF, `01 00` = ON qua `S3` & `M100`; **`02 00` = giá trị `2` khi Set `D1000 = 2`** ở `Seq 176, 186, 202, 214`, phản hồi `14 10` OK dài `57B`). Kèm các khung kiểm tra trạng thái `04 13` (`Seq 109, 123, 144, 162, 204, 216`).
- **Phản hồi (`04 10` Response):**
  - `+2..+5`: trạng thái (`00 00 00 00` = OK), `+6..`: dữ liệu trả về (`00 00` = OFF, `01 00` = ON, `09 4A...` cho `SM400..`, hoặc `02 00 00 00 00 00` cho 3 word `D1018..D1020`).
- **Đọc gộp nhiều điểm rời (`04 11` Request & Response bitmask):**
  - Request `+16`: số mục **Word** (`02` ở `Seq 132`: `D0, W10`; `00` ở nhóm Bit); `+17`: số mục **Bit** (`02` ở `M207, M212`; `03` ở `M100, M1000, M2000` và `X1, Y2, S3`).
  - Request `+22..+25`: **tổng số mục `N`** (U32 LE), theo sau từ **`+26`** là `N` mục × 10 byte `[DevType 2B LE][HeadAddr 4B LE][00 00 00 00]`. Lưu ý HMI tách riêng `04 11` theo nhóm Bit/Word (VD màn `M100 + D0 + W10` gửi 1 gói `04 11` cho `D0, W10` xen kẽ với 1 gói `04 10` cho `M100`).
  - **Response `04 11` (khác `04 10` ở header 6 byte):** gồm 6 byte header (`op+2..+7`: `00 00 00 00 00 00`) rồi mới đến vùng dữ liệu bắt đầu từ **`op+8`**:
    - Nhóm Word (`D0, W10`): `op+8..+11` trả về từng Word 16-bit LE (`00 00 00 00` = `[0, 0]`).
    - Nhóm Bit: PLC đóng gói trạng thái của `N` điểm Bit từ `bit0..bit(N-1)` (LSB trước) vào `U16 LE` tại `op+8..+9`:
      - `[M100, M1000, M2000]`: `03 00` (`0x0003` = `M100=1, M1000=1, M2000=0`) → khi tắt `M100` chuyển thành `02 00` (`0x0002` = `M100=0, M1000=1, M2000=0`).
      - `[X1, Y2, S3]`: `00 00` khi cả 3 OFF → ngay sau lệnh ghi `14 10` bật `S3=1` (`Seq 103`), Rx ở `Seq 106` chuyển ngay sang `04 00` (`0x0004` = bit 2 = `S3=1`), và sau lệnh tắt `S3=0` (`Seq 107`) trở lại `00 00`.
- **Phân biệt nguyên nhân `Lỗi` trên log CSV:**
  - Ở tốc độ cao (`57600`/`115200 bps`) khi HMI gửi khung dài `169B`, RMT của ESP32 (`mem_block_num = 4`, 256 items) có thể cắt ngang gói `Rx` (`2B` / `18B`, `THIẾU ETX`) trong khi màn hình HMI–PLC thật vẫn ổn định.
  - Ở `9600` / `19200 bps`, các phiên thông thường đạt `Lỗi: 0`; các lỗi đơn lẻ rất hiếm (như `Seq 101`, `0.5%`) là rớt 1 byte `0x11` trên đường bắt xung (`Length = 76` vs `77`), không phải lỗi thiết bị.

---

### 10.3 Cập nhật mã nguồn & kết quả kiểm chứng (`02/12/2026`)

1. **Thêm `Mang-truyen-thong_v0/Services/MelsoftSerialFrameDecoder.cs`:**
   - Bộ giải mã thuần C# dùng chung `FindStx`, `FindEtx`, `UnescapeInnerPayload`, `CalcSum`, `CheckSum` cho cả `ProtocolParserService` và `ModbusDeepAnalyzer` (xóa bỏ code trùng lặp).
   - Hỗ trợ đồng thời `MELSOFT / GOT (Serial DLE-STX)` (`04 10`, `04 11`, `14 10`, `04 13`, `01 40` kèm trích xuất `M`/`D`, `HeadAddr`, `Qty`, `Data`), `MC 4C (F8)`, và `ACK`/`NAK`.
2. **Cập nhật `ModbusDeepAnalyzer.cs`, `ProtocolParserService.cs`, `Rs422WorkspaceViewModel.cs`, `SystemDashboardViewModel.cs`, `SystemDashboardView.xaml`:**
   - Đổi toàn bộ nhãn hiển thị sai `"MELSEC FX (3E/1E)"` → **`MELSOFT / GOT`** (cột `Loại khung`: `MELSOFT READ`, `MELSOFT WRITE`, `MELSOFT SYS`, `MC 4C (F8)`, `MELSOFT ACK/NAK`; cột `Bóc tách` & `Summary` CSV hiện thẳng tên biến `M1`, `M100`, `D0`, `M100, M1000, M2000` và giá trị).
3. **Kiểm chứng:**
   - Unit test `MelsoftDecoderTests` trên đầy đủ khung thật lấy từ các CSV đo trên sa bàn (`M1`, `M100`, `D0`, `D1018`, `M2610`, `04 11` gộp `M207/M212` & `M100/M1000/M2000`, `14 10`, `04 13`, `01 40`, cùng `MC 4C F8`, `ACK`, `NAK`): **PASS toàn bộ**.
   - `dotnet build "Mang-truyen-thong_v0\Mang-truyen-thong_v0.csproj" --no-restore`: **0 Warning(s), 0 Error(s)**.
