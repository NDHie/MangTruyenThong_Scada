# Tài Liệu Kỹ Thuật Giao Thức `MELSOFT / GOT Serial (RS-422)` — HMI GS2107 ↔ PLC FX5U

> **Phạm vi tài liệu:** Chuẩn hóa toàn bộ đặc tả khung truyền **MELSOFT Connection qua RS-422** giữa **HMI Mitsubishi GOT GS2107** và **PLC Mitsubishi FX5U**, được tổng hợp từ đối chiếu tài liệu chính thức Mitsubishi (`Manual/`) và kết quả đo thực nghiệm trên sa bàn đồ án (tổng hợp đến `02/12/2026`).
> **Cài đặt tham chiếu trong mã nguồn:** [MelsoftSerialFrameDecoder.cs](file:///d:/LuoiHocVcl/A+%20%C4%90%E1%BB%93%20%C3%A1n%20T%E1%BB%91t%20nghi%E1%BB%87p/Mang-truyen-thong_v0/Mang-truyen-thong_v0/Services/MelsoftSerialFrameDecoder.cs) và [ModbusDeepAnalyzer.cs](file:///d:/LuoiHocVcl/A+%20%C4%90%E1%BB%93%20%C3%A1n%20T%E1%BB%91t%20nghi%E1%BB%87p/Mang-truyen-thong_v0/Mang-truyen-thong_v0/Services/ModbusDeepAnalyzer.cs).

---

## 1. Định danh giao thức & Phân biệt với MC Protocol (`3C` / `4C` / `3E`)

Trên cổng nối tiếp RS-422/RS-485 tích hợp của PLC Mitsubishi FX5U (*FX5 User's Manual (Serial Communication).pdf*, mục `2.8` tr. 44), PLC tách riêng hai nhóm giao thức truyền thông:
- **`MELSOFT connection`:** Giao thức riêng của hệ sinh thái Mitsubishi (dùng cho GX Works3 và HMI GOT/GS2107 kết nối trực tiếp CPU).
- **`MELSEC communication protocol` (`MC Protocol` `1C/3C/4C`):** Giao thức chuẩn mở cho thiết bị hãng thứ 3 hoặc PC đọc/ghi PLC.

Theo *MELSEC Communication Protocol Reference Manual.pdf* (mục `4.1` tr. 30, `4.2` tr. 35, `4.3` tr. 38, `5.1` tr. 42):
- **3E / 4E / 1E** là khung dùng trên **Ethernet**, không tồn tại trên Serial RS-422.
- **3C (`F9H`)** trên Serial chỉ hỗ trợ Format 1 → 4 (ASCII), không có dạng nhị phân `10 02 ... 10 03`.
- **4C (`F8H`)** là khung MC Protocol duy nhất trên Serial có **Format 5 Binary** (`DLE 10H + STX 02H` ... `Frame ID F8H` ... `DLE 10H + ETX 03H` + `Sum Check` 2 ký tự ASCII).

| Tiêu chí | `MC 4C Format 5` (`F8H`) | `MELSOFT / GOT Serial` (Thực tế GS2107 ↔ FX5U) |
| :--- | :--- | :--- |
| **Lớp đóng gói** | `10 02` ... `10 10` (DLE stuff) ... `10 03` + `Sum (2B ASCII)` | **Mượn cùng quy tắc** `10 02` ... `10 10` ... `10 03` + `Sum (2B ASCII)` |
| **Header đầu khung** | `Frame ID = F8` (hoặc `16-bit LE` độ dài trước `F8`) | Cố định **`00 00 FC 00 00 00 11 11 00`** |
| **Token & Định tuyến** | Không có Token `1C 02` / `9C 02` | Route (`FF FF 03 ...` / `00 FD 03 ...`) + `BodyLen` + Token **`1C 02 16 14`** (Tx) / **`9C 02 18 14`** (Rx) |
| **Tập Opcode lệnh** | Lệnh MC Protocol chuẩn (`0401`, `1401`...) | Cùng họ **`04 10` / `04 11` / `14 10` / `04 13` / `01 40`** như luồng MELSOFT/GOT Ethernet cổng `5562` |

---

## 2. Lớp vật lý, Đóng khung `DLE-STX` & Thuật toán `Sum Check`

### 2.1 Tham số đường truyền
- **Chuẩn vật lý:** RS-422 Full-Duplex 4 dây (`Tx+/-`, `Rx+/-`), trở kháng đầu cuối `120 Ohm`.
- **Cấu hình driver trên GT Designer3 (đối chứng trực tiếp từ màn hình thiết lập HMI):**
  - `Manufacturer`: `MITSUBISHI ELECTRIC` | `Controller Type`: `MELSEC iQ-F` | `I/F`: `Standard I/F(RS422/485)`
  - `Driver`: **`Serial(MELSEC)`** | **`Format: 1`** | `Transmission Speed`: `19200` (hoặc `9600`) bps, khung UART **`8O1`** (`Retry: 0`, `Timeout: 3s`, `Delay: 0ms`).
  *(Ghi chú: `Format = 1` ở đây là tham số **Format của driver `Serial(MELSEC)` dành riêng cho GOT**, sử dụng khung nhị phân `DLE-STX` + `00 00 FC 00...`; khác với kênh Ethernet vốn không có tham số Format này.)*
- **Khung điều khiển đơn byte:**
  - `0x06` (`ACK`): xác nhận đã nhận khung.
  - `0x15` (`NAK`): từ chối / báo lỗi khung.

### 2.2 Quy tắc đóng gói & Khử DLE (`Byte Stuffing`)
Mỗi khung dữ liệu chuẩn có dạng:
$$\text{RawFrame} = \underbrace{\texttt{10 02}}_{\text{DLE+STX}} \;+\; \text{EscapedBody} \;+\; \underbrace{\texttt{10 03}}_{\text{DLE+ETX}} \;+\; \underbrace{\text{Sum}_H\;\text{Sum}_L}_{\text{2 byte ASCII Hex}}$$

- **Quy tắc chèn DLE (khi truyền Tx/Rx):** Bất kỳ byte nào trong `Body` có giá trị bằng **`0x10`** đều phải được truyền lặp thành **`10 10`** để tránh nhầm với `10 02` (`STX`) hoặc `10 03` (`ETX`).
  - *Ví dụ thực tế:*
    - Opcode `04 10` truyền trên dây là `04 10 10` (chỉ tính 2 byte logic: `04`, `10`).
    - Opcode `14 10` truyền trên dây là `14 10 10`.
    - Số lượng `Quantity = 16` (`0x0010` LE) như ở `SM400` / `B0` truyền trên dây là `10 10 00`.
    - `DeviceType` của `X` (`0x0010` LE) truyền trên dây là `10 10 00`.
    - Địa chỉ `HeadAddress = 0x00000010` như `W10` truyền trên dây là `10 10 00 00 00`.
- **Quy tắc khử DLE (khi giải mã):** Duyệt từ sau `10 02` đến trước `10 03`. Nếu gặp cặp `10 10`, giữ lại **1 byte `0x10`** trong mảng `UnescapedPayload` (gồm các `logical byte`), đồng thời lưu ánh xạ về `RawOffset` và `RawLength` (`2` bytes trên dây) để phục vụ tô màu từng trường trong phần mềm.

### 2.3 Công thức tính `Sum Check`
1. Lấy toàn bộ các byte nằm giữa `10 02` và `10 03` **sau khi đã khử `10 10 → 10`** (chính là `UnescapedPayload`).
2. Cộng tất cả các byte đó lại theo modulo `256`:
   $$\text{SumByte} = \left(\sum_{i=0}^{L-1} \text{logical}[i]\right) \bmod 256$$
3. Biểu diễn `SumByte` thành **2 ký tự ASCII Hex viết hoa** (`0`–`9`, `A`–`F`), đặt ngay sau `10 03`.

- **Ví dụ kiểm chứng đối xứng (`M1` vs `M100` — màn hình 1 bit):**
  - Đọc `M1` (`HeadAddress = 0x00000001`): tổng logic kết thúc là `0xB2` → 2 byte cuối sau `10 03` là **`42 32`** (ASCII `'B'`, `'2'`).
  - Đọc `M100` (`HeadAddress = 0x00000064`): mọi byte khác giống hệt `M1`, chỉ đổi `0x01 → 0x64` (tăng `+0x63`), nên `0xB2 + 0x63 = 0x115 ≡ 0x15 (mod 256)` → 2 byte cuối sau `10 03` là **`31 35`** (ASCII `'1'`, `'5'`).

---

## 3. Cấu trúc khung chuẩn (`UnescapedPayload`)

Sau khi khử `10 10 → 10`, phần thân `logical[0..L-1]` giữa `10 02` và `10 03` có bố cục cố định như sau:

| Offset trong `logical` | Độ dài | Trường | Request (`HMI → PLC`) | Response (`PLC → HMI`) |
| :---: | :---: | :--- | :--- | :--- |
| **`0..8`** | 9B | **MELSOFT Subheader** | `00 00 FC 00 00 00 11 11 00` | `00 00 FC 00 00 00 11 11 00` |
| **`9..15`** | 7B | **Access Route** | `FF FF 03 00 00 00 00` (CPU `0x03FF`) | `00 FD 03 00 FF FF 03` |
| **`16..17`** | 2B | **`BodyLen` (U16 LE)** | Số byte từ `logical[18]` đến hết `UnescapedPayload` (VD: `34 00` = 52B, `36 00` = 54B, `50 00` = 80B) | Số byte từ `logical[18]` đến hết `UnescapedPayload` (VD: `20 00` = 32B, `22 00` = 34B, `24 00` = 36B) |
| **`18..21`** | 4B | **Body Token** | **`1C 02 16 14`** | **`9C 02 18 14`** |
| **`22..`** | 20B / 22B | **Header mở rộng (Đệm)** | `20 byte 0x00` (`logical[22..41]`) | `22 byte 0x00` (`logical[22..43]`) |
| **`op`** | 2B | **Opcode** | Tại **`token + 24`** = `logical[42..43]` | Tại **`token + 26`** = `logical[44..45]` |
| **`op + 2..`** | Biến đổi | **Tham số / Dữ liệu** | Phụ thuộc Opcode (`04 10`, `04 11`, `14 10`, `04 13`, `01 40`) | Phụ thuộc Opcode |

> **Quy tắc kiểm tra nhất quán (`BodyLen`):** Luôn thỏa $\text{logical.Count} = 18 + \text{BodyLen}$. Ví dụ với `04 10` Request đọc `M1`: `BodyLen = 0x0034 = 52` → `logical.Count = 18 + 52 = 70` byte. Trên dây có 1 byte `0x10` trong `04 10` bị nhân đôi (`+1B`), cộng `10 02` (`2B`), `10 03` (`2B`), `Sum` (`2B`) → tổng độ dài raw đúng **`77 bytes`**.

---

## 4. Chi tiết các Opcode & Khung mẫu thực nghiệm

### 4.1 `04 10` — Đọc đơn vùng (`Read Single Device Range`)

- **Request (`Tx`, tính từ byte đầu Opcode `op`):**
  - `op+0..+1`: **`04 10`** (trên dây: `04 10 10`).
  - `op+2..+15`: `14 byte 0x00`.
  - `op+16..+17`: **`DeviceType`** (U16 LE) — tra Bảng mục 5.
  - `op+18..+21`: **`HeadAddress`** (U32 LE) — địa chỉ bắt đầu.
  - `op+22..+25`: `4 byte 0x00`.
  - `op+26..+27`: **`Quantity`** (U16 LE) — số điểm Bit (hoặc số Word) cần đọc liên tiếp.
- **Response (`Rx`, tính từ `op`):**
  - `op+0..+1`: **`04 10`** (trên dây: `04 10 10`).
  - `op+2..+5`: **`Status`** (`00 00 00 00` = OK).
  - `op+6..`: **Dữ liệu trả về** (mỗi phần tử đọc 16-bit LE; VD đọc 1 Bit trả 2B `00 00` = OFF / `01 00` = ON; đọc `N` Word trả `2*N` byte).

- **Khung mẫu thực tế:**
  - **Đọc 1 bit `M100` (`Tx`, 77B) → `M100 = 1 (ON)` (`Rx`, 59B):**
    ```text
    Tx: 10 02 00 00 FC 00 00 00 11 11 00 FF FF 03 00 00 00 00 34 00 1C 02 16 14 [20x00] 04 10 10 [14x00] 01 00 64 00 00 00 00 00 00 00 01 00 10 03 31 35
    Rx: 10 02 00 00 FC 00 00 00 11 11 00 00 FD 03 00 FF FF 03 22 00 9C 02 18 14 [22x00] 04 10 10 00 00 00 00 01 00 10 03 32 30
    ```
  - **Đọc 3 word `D1018..D1020` (`Tx`, 77B) → `[2, 0, 0]` (`Rx`, 63B):**
    ```text
    Tx: ... 34 00 1C 02 16 14 [20x00] 04 10 10 [14x00] 20 00 FA 03 00 00 00 00 00 00 03 00 10 03 43 46
    Rx: ... 26 00 9C 02 18 14 [22x00] 04 10 10 00 00 00 00 02 00 00 00 00 00 10 03 32 35
    ```
  - **Đọc `M4992` (`Qty = 112` bit = 7 Word, `Seq 93/94`):**
    ```text
    Tx (77B): ... 34 00 1C 02 16 14 [20x00] 04 10 10 [14x00] 01 00 80 13 00 00 00 00 00 00 70 00 10 03 42 33
    Rx (71B): ... 2E 00 9C 02 18 14 [22x00] 04 10 10 00 00 00 00 [14 byte = 7 Word x 00 00] 10 03 32 42
    ```
  *(Khi đọc nhiều bit liên tiếp như `Qty = 16` hoặc `Qty = 112`, PLC đóng gói về đúng $\lceil \text{Qty}/16 \rceil$ Word 16-bit LE.)*

---

### 4.2 `04 11` — Đọc gộp nhiều điểm rời (`Read Random / Multi-Device`)

HMI tự động gom các biến trên màn hình vào một khung `04 11` theo **tối đa 2 nhóm nối tiếp**: nhóm **Word** đi trước (nếu `WordCount > 0`) rồi đến nhóm **Bit** (nếu `BitCount > 0`). Trường hợp màn hình chỉ đọc 2 bit (VD `M207, M212`) hoặc 3 bit (`M100, M1000, M2000`) thì nhóm Word vắng mặt; trường hợp màn hình đọc đồng thời cả Word lẫn Bit (như màn chạy script `Seq 134`: 6 Word + 5 Bit), **cả 2 nhóm xuất hiện liên tiếp trong cùng một gói `04 11`**.

- **Request (`Tx`, tính từ `op`):**
  - `op+0..+1`: **`04 11`**.
  - `op+2..+15`: `14 byte 0x00`.
  - `op+16`: **`WordCount`** (`W_hdr`, 1 byte — số mục Word).
  - `op+17`: **`BitCount`** (`B_hdr`, 1 byte — số mục Bit).
  - `op+18..+21`: `4 byte 0x00`.
  - **Từ `op+22` trở đi:**
    1. *Nếu `WordCount > 0`:* `4 byte WordCount (U32 LE)` + **`WordCount × 10` byte** `[DeviceType 2B][HeadAddress 4B][00 00 00 00]`.
    2. *Nếu `BitCount > 0`:* nối tiếp ngay phía sau là `4 byte BitCount (U32 LE)` + **`BitCount × 10` byte** `[DeviceType 2B][HeadAddress 4B][00 00 00 00]`.

- **Response (`Rx`, tính từ `op`):**
  > **Điểm khác biệt quan trọng so với `04 10`:** Phần đầu phản hồi `04 11` dài **6 byte** (`op+2..+7`: `00 00 00 00 00 00`) thay vì 4 byte như `04 10`. Vùng dữ liệu bắt đầu từ **`op + 8`**.
  - **Trường hợp nhóm Word (`WordCount = N`):** `op+8` trở đi chứa lần lượt `N` Word 16-bit LE (`2*N` byte).
    - Ví dụ `D0, W10` (`Seq 133`, 62B): `04 11 | 00 00 00 00 00 00 | 00 00 00 00` → `[D0=0, W10=0]`.
  - **Trường hợp nhóm Bit (`BitCount = N`):** PLC đóng gói trạng thái của `N` điểm Bit từ **LSB (`bit 0`) trở lên** vào U16 LE tại `op+8..+9`:
    - Nhóm `[M100, M1000, M2000]`:
      - `03 00` (`0x0003`): `bit0 (M100)=1`, `bit1 (M1000)=1`, `bit2 (M2000)=0`.
      - `02 00` (`0x0002`): `bit0 (M100)=0`, `bit1 (M1000)=1`, `bit2 (M2000)=0`.
    - Nhóm `[X1, Y2, S3]`:
      - `00 00` (`0x0000`): cả 3 OFF.
      - `04 00` (`0x0004`): `bit2 (S3)=1` ngay sau lệnh `14 10` bật `S3=1`.

- **Khung `04 11` trộn cả Word + Bit (`Seq 134` — 6 Word + 5 Bit, `BodyLen = 164B`):**
  ```text
  Tx (189B): ... A4 00 1C 02 16 14 [20x00] 04 11 [14x00] 06 05 00 00 00 00
             [06 00 00 00] [6x10B: D2, D1000, D1010, D1018, D1019, D1020]
             [05 00 00 00] [5x10B+DLE: M207, M212, M2504, M4018, M4287] 10 03 44 42
  ```
- **Khung mẫu thực tế:**
  - **Đọc gộp 3 Bit `[X1, Y2, S3]` (`Tx`, 105B) & Phản hồi `S3=1` (`Rx`, 60B):**
    ```text
    Tx: 10 02 00 00 FC 00 00 00 11 11 00 FF FF 03 00 00 00 00 50 00 1C 02 16 14 [20x00] 04 11 [14x00] 00 03 00 00 00 00 03 00 00 00 [10 10 00 01 00 00 00 00 00 00 00] [11 00 02 00 00 00 00 00 00 00] [08 00 03 00 00 00 00 00 00 00] 10 03 30 31
    Rx: 10 02 00 00 FC 00 00 00 11 11 00 00 FD 03 00 FF FF 03 24 00 9C 02 18 14 [22x00] 04 11 00 00 00 00 00 00 04 00 10 03 32 36
    ```
  - **Đọc gộp 2 Word `[D0, W10]` (`Tx`, 96B):**
    ```text
    Tx: ... 46 00 1C 02 16 14 [20x00] 04 11 [14x00] 02 00 00 00 00 00 02 00 00 00 [20 00 00 00 00 00 00 00 00 00] [30 00 10 10 00 00 00 00 00 00 00] 10 03 32 36
    ```

---

### 4.3 `14 10` — Ghi đơn vùng Bit & Word (`Write Single Device`)

Cả thao tác **nhấn/nhả bit** (`Momentary`, `Set/Reset`) lẫn **nhập giá trị số vào thanh ghi Word** (`Numeric Input`) đều dùng **chung một cấu trúc opcode `14 10`**.

- **Request (`Tx`, `BodyLen = 0x0036 = 54B`, tổng `79 bytes` trên dây khi không có byte `0x10` phụ):**
  - `op+0..+1`: **`14 10`** (trên dây: `14 10 10`).
  - `op+2..+15`: `14 byte 0x00`.
  - `op+16..+17`: **`DeviceType`** (U16 LE).
  - `op+18..+21`: **`HeadAddress`** (U32 LE).
  - `op+22..+25`: `4 byte 0x00`.
  - `op+26..+27`: **`Quantity`** (U16 LE, thường `01 00`).
  - `op+28..+29`: **`WriteData`** (U16 LE):
    - Với Bit: `01 00` = **ON (1)**, `00 00` = **OFF (0)**.
    - Với Word: giá trị 16-bit LE cần ghi (VD `02 00` = **`2`**).
- **Response (`Rx`, `BodyLen = 0x0020 = 32B`, `57 bytes` trên dây):**
  - `op+0..+1`: **`14 10`** (trên dây: `14 10 10`).
  - `op+2..+5`: **`Status`** = `00 00 00 00` (ghi thành công).

- **Khung mẫu thực tế:**
  - **Momentary `M100 = 1` (`Seq 142`, Tx 79B) & `M100 = 0` (`Seq 148`, Tx 79B):**
    ```text
    Tx (M100=1): ... 36 00 1C 02 16 14 [20x00] 14 10 10 [14x00] 01 00 64 00 00 00 00 00 00 00 01 00 01 00 10 03 32 38
    Tx (M100=0): ... 36 00 1C 02 16 14 [20x00] 14 10 10 [14x00] 01 00 64 00 00 00 00 00 00 00 01 00 00 00 10 03 32 37
    Rx (ACK OK): ... 20 00 9C 02 18 14 [22x00] 14 10 10 00 00 00 00 10 03 32 44
    ```
  - **Set `S3 = 1` (`Seq 103`, Tx 79B) & `S3 = 0` (`Seq 107`, Tx 79B):**
    ```text
    Tx (S3=1): ... 36 00 1C 02 16 14 [20x00] 14 10 10 [14x00] 08 00 03 00 00 00 00 00 00 00 01 00 01 00 10 03 43 45
    Tx (S3=0): ... 36 00 1C 02 16 14 [20x00] 14 10 10 [14x00] 08 00 03 00 00 00 00 00 00 00 01 00 00 00 10 03 43 44
    ```
  - **Set Word `D1000 = 2` (`Seq 176, 186, 202, 214`, Tx 79B):**
    ```text
    Tx (D1000=2): ... 36 00 1C 02 16 14 [20x00] 14 10 10 [14x00] 20 00 E8 03 00 00 00 00 00 00 01 00 02 00 10 03 43 46
    Rx (OK, 57B): ... 20 00 9C 02 18 14 [22x00] 14 10 10 00 00 00 00 10 03 32 44
    ```

---

### 4.4 `04 13` và `01 40` — Kiểm tra trạng thái & Bắt tay hệ thống

- **`04 13` (Kiểm tra trạng thái / mở rộng):** Xuất hiện đan xen định kỳ hoặc ngay sau thao tác ghi (`Seq 36/37`, `Seq 109/110`, `Seq 144/145`, `Seq 162/163`, `Seq 204/205`, `Seq 216/217`):
  ```text
  Tx (64B): ... 28 00 1C 02 16 14 [20x00] 04 13 00 00 00 00 27 00 00 00 00 00 80 80 00 00 10 03 43 44
  Rx (60B): ... 24 00 9C 02 18 14 [22x00] 04 13 00 00 00 00 00 80 00 00 10 03 41 34
  ```
- **`01 40` (Đọc thông tin CPU / đồng hồ thời gian thực khi khởi tạo hoặc chuyển phiên):**
  - HMI gửi `Tx` dài **`169B`**, PLC FX5U trả `Rx` dài **`139B`** (`BodyLen = 110B`).

---

## 5. Bảng mã 11 thanh ghi FX5U đã xác thực thực nghiệm

| Mã `DeviceType` (U16 LE) | Thanh ghi FX5U | Tên đầy đủ | Hệ đếm địa chỉ | Kiểu | Bị `DLE 10 10`? | Ví dụ kiểm chứng trong CSV |
| :---: | :---: | :--- | :---: | :---: | :---: | :--- |
| **`0x0001`** | **`M`** | Internal Relay | Thập phân | Bit | Không | `M1`, `M100`, `M207`, `M212`, `M1000`, `M2000`, `M2610` |
| **`0x0002`** | **`SM`** | Special Relay | Thập phân | Bit | Không | `SM400` (`02 00 90 01 ... Qty=16`) |
| **`0x0003`** | **`L`** | Latch Relay | Thập phân | Bit | Không | `L12` (`03 00 0C 00 ... Qty=1`) |
| **`0x0008`** | **`S`** | Step Relay | Thập phân | Bit | Không | `S3` (`08 00 03 00 ...`, đọc `04 11` & ghi `14 10`) |
| **`0x0010`** | **`X`** | Input | **Bát phân** | Bit | **Có (`10 10 00`)** | `X1` (`Seq 50, 85, 105`) |
| **`0x0011`** | **`Y`** | Output | **Bát phân** | Bit | Không | `Y2` (`Seq 50`: `11 00 02 00`) |
| **`0x0014`** | **`B`** | Link Relay | **Hex** | Bit | Không | `B0` (`Seq 164`: `14 00 00 00 ... Qty=16`) |
| **`0x0020`** | **`D`** | Data Register | Thập phân | Word | Không | `D0`, `D1`, `D1000`, `D1018` |
| **`0x0021`** | **`SD`** | Special Register | Thập phân | Word | Không | `SD10680` (`21 00 B8 29 ... Qty=3`) |
| **`0x0027`** | **`R`** | File Register | Thập phân | Word | Không | `R8` (`Seq 48`: `27 00 08 00 ... Qty=1`) |
| **`0x0030`** | **`W`** | Link Register | **Hex** | Word | Không (`0x30`) | `W10` (`Seq 132`: `30 00 10 10 00 ...`) |

> **Ghi chú:** Trên HMI GS2107 trong cấu hình thực nghiệm này, thanh ghi `T` (Timer) và `C` (Counter) không hỗ trợ qua các opcode đọc/ghi chuẩn nêu trên.

---

## 6. Quy trình thuật toán giải mã (Decoding Pipeline)

1. **Nhận diện khung đơn byte:** Nếu `raw == [0x06]` → `ACK`; nếu `raw == [0x15]` → `NAK`.
2. **Tìm biên khung:** Định vị `STX = 10 02` (thường tại `0`) và `ETX = 10 03` gần cuối khung (cách cuối 2 byte Sum). Nếu thiếu `ETX` → đánh dấu `THIẾU ETX (CẮT KHUNG)`.
3. **Khử DLE & Kiểm tra Sum:** Quét từ `stx + 2` đến `etx - 1`, gộp `10 10 → 10` tạo mảng `logical`. Cộng tất cả `logical[i].Value` mod `256` rồi so với 2 ký tự ASCII ngay sau `10 03`.
4. **Phân loại theo Header:**
   - Nếu `logical` chứa `F8` ở vùng đầu (`MC 4C Format 5`): bóc tách theo khung `MC 4C (F8)`.
   - Nếu `logical[0..8] == 00 00 FC 00 00 00 11 11 00` (hoặc byte `[2] == 0xFC` và `[6..7] == 11 11`): xác định **`MELSOFT / GOT (Serial DLE-STX)`**.
5. **Bóc tách Header & Opcode:**
   - Đọc `Route` tại `logical[9..15]` (`TargetIoNo` tại `[9..10]` hoặc `[14..15]`).
   - Đọc `BodyLen` (`U16 LE`) tại `logical[16..17]`.
   - Đọc `Token` tại `logical[18..21]`: nếu là `9C 02 ...` → `isResp = true`, `opIdx = token + 26`; ngược lại (`1C 02 ...`) → `isResp = false`, `opIdx = token + 24`.
   - Đọc 2 byte Opcode tại `logical[opIdx..opIdx+1]`.
6. **Giải mã Payload theo Opcode:**
   - `04 10` / `14 10` **Request:** `DeviceType = op+16..17`, `HeadAddr = op+18..21`, `Qty = op+26..27`; với `14 10` đọc thêm `WriteData = op+28..`. Quy đổi `X/Y` theo hệ bát phân, `B/W` theo hệ Hex, còn lại thập phân.
   - `04 10` **Response:** đọc dữ liệu từ `op+6..` (2 byte/word LE).
   - `04 11` **Request:** đọc `WordCount = logical[op+16]` và `BitCount = logical[op+17]`; bắt đầu từ `pos = op+22`, lần lượt đọc tối đa 2 nhóm nối tiếp (`[Count 4B LE + Count × 10B]` cho Word nếu `WordCount > 0`, tiếp theo là `[Count 4B LE + Count × 10B]` cho Bit nếu `BitCount > 0`). Nếu gói dài bị cắt ngang trước `ETX`, tiếp tục bóc hết các mục 10 byte hoàn chỉnh nằm trong phần thân nhận được.
   - `04 11` **Response:** bỏ qua **6 byte header** (`op+2..+7`), đọc dữ liệu từ **`op+8..`** (nếu trả về 1 Word từ nhóm Bit thì hiển thị dưới dạng `0xXXXX (bitmask)` từ `bit0..bit(N-1)`).

---

## 7. Lưu ý vận hành phần cứng bắt gói (`ESP32 RMT` & Tốc độ Baud)

- **Baud `9600` / `19200 bps` (`8O1`):** Toàn bộ phiên sạch ghi nhận `Lỗi: 0`; độ trễ hỏi–đáp một cặp lệnh thường nằm khoảng `70–100 ms`.
- **Giới hạn độ dài khung của ESP32 RMT (`mem_block_num = 4`):**
  - Ở `57600` / `115200 bps`: có thể cắt khung `Rx` sau các gói `169B` (`THIẾU ETX`).
  - Ở `19200 bps`: các khung đọc gộp cực dài như `Seq 90` (12 Word + 5 Bit, tổng dự kiến `242B` body → bị cắt ở `184B`, `THIẾU ETX`) hoặc `Seq 134` (`189B` raw — đủ 182 byte thân nhưng byte Sum cuối `'B' = 0x42` bị lật bit 7 thành `0xC2` do tràn cuối bộ đệm xung RMT nên báo `LỖI SUM` dù nội dung khung vẫn nguyên vẹn) vẫn chạm giới hạn 256 cạnh xung của bộ đệm RMT hiện tại. Với các màn hình dưới `~170B`, `9600` / `19200 bps` đạt `Lỗi: 0`.

---

## 8. Cơ chế quét màn hình (`Screen Polling`), Màn trống & Hành vi Script HMI

### 8.1 Khi nào bus RS-422 hoàn toàn im lặng (`0` gói tin / "Màn trống")?
Thực nghiệm đối chứng cho thấy HMI GOT GS2107 **chỉ poll đúng các thanh ghi PLC đang hiện diện trên màn hình hiện tại** (hoặc trong script gắn vào màn đó/kênh PLC):
1. **Màn hình trống (không đặt tag PLC):** `0` gói tin trên bus (PLC và HMI giữ đường dây idle mức `1`).
2. **Màn hình chỉ chạy Script dùng thanh ghi nội bộ `GD` của HMI:** Trong bộ script mẫu ([reference/Script](file:///d:/LuoiHocVcl/A+%20%C4%90%E1%BB%93%20%C3%A1n%20T%E1%BB%91t%20nghi%E1%BB%87p/Mang-truyen-thong_v0/reference/Script)):
   - `scr2.txt`, `scr3.txt`, `scr4.txt`, `scr5.txt` chỉ đọc/ghi **`GD66`, `GD100`** (`if([w:GD66]==0){[w:GD100] = ...;}`). Các thao tác này thực hiện cục bộ trong RAM của GOT, **không phát bất kỳ khung nào xuống PLC FX5U** — trên đường truyền trông giống hệt màn hình trống.
   - Ngược lại, `scr1.txt` (`D1019`, `D1020` → `GD20..GD53`) và `scr6.txt` (`@2:w:D1019`, `@2:w:D1020` → `GD150..GD183`) có tham chiếu thanh ghi PLC `D`, nên khi kích hoạt sẽ làm phát sinh các lệnh đọc `04 10` (`D1018 Qty=3`) hoặc `04 11` chứa `D1019, D1020`.
3. **Các khoảng im lặng quan sát được trong chuỗi CSV đo thực tế:**
   - Trong tập log có khung (`Seq 1..162` của đợt test bit liền nhau & script, và các phiên `21:15`–`22:14`), mọi file đều có lưu lượng PLC **ngoại trừ 3 khoảng ngắt quãng ≥ `0.4s`**:
     - `Seq 112 → 113` (`22:25:28.290 → 22:25:32.228`, im lặng **`3.938s`**): xen giữa vòng lặp `M2610 / M4992 / 04 11 (12W+5B)`.
     - `Seq 26 → 27` (`22:01:07.768 → 22:01:13.832`, im lặng **`6.064s`**): tạm dừng giữa lúc đổi trạng thái `M100`.
     - `Seq 91 → 92` (`22:02:04.924 → 22:02:05.841`, im lặng **`0.917s`**).

### 8.2 Tổng hợp đầy đủ các tổ hợp màn hình / lệnh đã ghi nhận qua các phiên CSV

| Nhóm / Màn hình thử nghiệm | Opcode | Thanh ghi PLC quét trên bus | Ghi chú đặc trưng |
| :--- | :---: | :--- | :--- |
| **Màn trống / Chỉ dùng `GD` (`scr2..scr5`)** | *(không có)* | *(không có tag PLC)* | `0` gói tin trên dây |
| **Khởi tạo / Bắt tay** | `01 40`, `04 13` | CPU/RTC, Kiểm tra trạng thái | `01 40`: `169B`/`134–139B`; `04 13`: `64B`/`60B` |
| **Đơn Bit** | `04 10` | `M1`, `M100`, `M2610`, `SM400 (Qty=16)`, `B0 (Qty=16)`, `L12`, `M4992 (Qty=112)` | `Qty=112` trả về 7 Word (`14B`) |
| **Đơn Word** | `04 10` | `D0`, `D1`, `D1018 (Qty=3)`, `SD10680 (Qty=3)`, `R8` | `D1018 Qty=3` trả về `[2, 0, 0]` |
| **Gộp Bit (`BitCount > 0`)** | `04 11` | `[M207, M212]`, `[M100, M1000, M2000]`, `[X1, Y2, S3]` | `Rx` trả `op+8..+9` bitmask U16 LE |
| **Gộp Word (`WordCount > 0`)** | `04 11` | `[D0, W10]` | `Rx` trả `op+8..+11` (2 Word) |
| **Gộp hỗn hợp Word + Bit (`scr1`/`scr6` + đèn)** | `04 11` | `6W+5B` (`D2, D1000, D1010, D1018..1020` + `M207, M212, M2504, M4018, M4287`); `12W+5B` (`D2, D1018..1020, D2420..2426...`) | 2 khối nối tiếp `[Word]` rồi `[Bit]`; `189B` / bị cắt `184B` trên RMT |
| **Ghi Bit & Ghi Word** | `14 10` | `M2610=0`, `S3=1/0`, `M100=1/0`, `D1000=2` | Cùng cấu trúc `79B` Tx / `57B` Rx OK |
