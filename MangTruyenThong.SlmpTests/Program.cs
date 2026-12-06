using System.Net;
using System.Net.Sockets;
using MangTruyenThong.Controllers;

// ============================================================
// SLMP Test Suite — 26 Tests (SLMP 3E BINARY — LITTLE-ENDIAN)
// Chuẩn đối chiếu pymcprotocol 0.3.0 + PLC thật (FX5U, port 5007):
//   • Device data: SỐ trước (3 LE) + CODE sau (1)
//   • Response: EndCode tại [9..10] LE, data từ [11] (KHÔNG có cmd echo)
//   • Bit-unit: điểm đầu = BIT 4 của byte (ON → 0x10), điểm kế = BIT 0
//   • Poll đồng bộ của app: đọc M1000 (bit-unit); Switch: M2014=1 + M1000=v
// ============================================================

int passed = 0;
int failed = 0;

void Assert(bool condition, string testName)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"  PASS: {testName}");
    }
    else
    {
        failed++;
        Console.WriteLine($"  FAIL: {testName}");
    }
}

Console.WriteLine("=== SLMP Test Suite (26 tests — chuẩn pymc: EndCode [9..10], device số trước code sau) ===\n");

// ==================== GROUP 1: Frame Building (16 tests) ====================
Console.WriteLine("--- Group 1: Frame Building (little-endian) ---");

// Test 1: Subheader (bit pattern 50 00)
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[0] == 0x50 && frame[1] == 0x00, "T01: Subheader = 50 00");
}

// Test 2: Network No = 0x00
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeD, 1000, 1);
    Assert(frame[2] == 0x00, "T02: Network No = 0x00");
}

// Test 3: PC No = 0xFF
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeD, 1000, 1);
    Assert(frame[3] == 0xFF, "T03: PC No = 0xFF");
}

// Test 4: Module I/O No = FF 03 (0x03FF little-endian)
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeD, 1000, 1);
    Assert(frame[4] == 0xFF && frame[5] == 0x03, "T04: I/O No = FF 03 (LE)");
}

// Test 5: Station No = 0x00 (own station)
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeD, 1000, 1);
    Assert(frame[6] == 0x00, "T05: Station No = 0x00");
}

// Test 6: Data length LE = 12 → 0C 00
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[7] == 0x0C && frame[8] == 0x00, "T06: Data length = 0C 00 (LE)");
}

// Test 7: Monitoring timer = 00 00
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[9] == 0x00 && frame[10] == 0x00, "T07: Monitoring timer = 0000");
}

// Test 8: Command 0x0401 LE = 01 04 (Batch Read)
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[11] == 0x01 && frame[12] == 0x04, "T08: Command = 01 04 (LE, 0x0401)");
}

// Test 9: Subcommand 0000H (word) LE = 00 00
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[13] == 0x00 && frame[14] == 0x00, "T09: Subcommand = 0000H (word)");
}

// Test 10: Head device SỐ TRƯỚC — 3 byte LE: M1000 = 0x03E8 → E8 03 00
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[15] == 0xE8 && frame[16] == 0x03 && frame[17] == 0x00, "T10: Head device = E8 03 00 (số trước, LE)");
}

// Test 11: Device code CUỐI — 0x90 (M) tại byte [18]
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[18] == 0x90, "T11: Device code = 0x90 sau số (M1000)");
}

// Test 12: Count LE = 01 00
{
    var frame = SlmpTcpIoService.BuildBatchReadRequest(SlmpTcpIoService.DevCodeM, 1000, 1);
    Assert(frame[19] == 0x01 && frame[20] == 0x00, "T12: Count = 01 00 (LE)");
}

// Test 13: Write request subheader
{
    var frame = SlmpTcpIoService.BuildBatchWriteRequest(SlmpTcpIoService.DevCodeM, 1000, new ushort[] { 1 });
    Assert(frame[0] == 0x50 && frame[1] == 0x00, "T13: Write subheader = 50 00");
}

// Test 14: Write command 0x1401 LE = 01 14
{
    var frame = SlmpTcpIoService.BuildBatchWriteRequest(SlmpTcpIoService.DevCodeM, 1000, new ushort[] { 1 });
    Assert(frame[11] == 0x01 && frame[12] == 0x14, "T14: Write command = 01 14 (LE 0x1401)");
}

// Test 15: Write data length LE: 12 + 2*1 = 14 → 0E 00
{
    var frame = SlmpTcpIoService.BuildBatchWriteRequest(SlmpTcpIoService.DevCodeM, 1000, new ushort[] { 1 });
    Assert(frame[7] == 0x0E && frame[8] == 0x00, "T15: Write data length = 0E 00 (LE)");
}

// Test 16: Write data LE: value 1 = 01 00
{
    var frame = SlmpTcpIoService.BuildBatchWriteRequest(SlmpTcpIoService.DevCodeM, 1000, new ushort[] { 1 });
    Assert(frame[21] == 0x01 && frame[22] == 0x00, "T16: Write data = 01 00 (LE)");
}

// ==================== GROUP 2: Frame Parsing (6 tests) ====================
Console.WriteLine("\n--- Group 2: Frame Parsing (EndCode [9..10] LE, data từ [11]) ---");

// Test 17: Parse read response — normal (data LE tại [11..12])
{
    var response = new byte[]
    {
        0xD0, 0x00,                    // Subheader D0 00
        0x00,                          // Network No
        0xFF,                          // PC No
        0xFF, 0x03,                    // Module I/O No (LE)
        0x00,                          // Station No
        0x04, 0x00,                    // Response data length = 4 (LE)
        0x00, 0x00,                    // End Code = OK (LE, [9..10])
        0x01, 0x00                     // Data = 1 (LE, [11..12])
    };
    bool ok = SlmpTcpIoService.ParseReadResponse(response, 1, out var values);
    Assert(ok && values.Length == 1 && values[0] == 1, "T17: Parse read response — value 1");
}

// Test 18: Parse read response — wrong subheader
{
    var response = new byte[]
    {
        0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
        0x04, 0x00, 0x00, 0x00, 0x01, 0x00
    };
    bool ok = SlmpTcpIoService.ParseReadResponse(response, 1, out _);
    Assert(!ok, "T18: Parse read — wrong subheader (50 00) returns false");
}

// Test 19: Parse read response — error end code C05C (head device out of range)
{
    var response = new byte[]
    {
        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
        0x0B, 0x00,                    // data length = 11 (khung lỗi FX5U có phần đính kèm)
        0x5C, 0xC0,                    // End Code = C05C (LE, [9..10])
        0x00, 0xFF, 0xFF, 0x03, 0x00, 0x01, 0x04, 0x00, 0x00
    };
    bool ok = SlmpTcpIoService.ParseReadResponse(response, 1, out _);
    Assert(!ok, "T19: Parse read — error end code C05C returns false");
}

// Test 20: Parse read response — insufficient length (< 11 bytes)
{
    var response = new byte[] { 0xD0, 0x00, 0x00 };
    bool ok = SlmpTcpIoService.ParseReadResponse(response, 1, out _);
    Assert(!ok, "T20: Parse read — insufficient length returns false");
}

// Test 21: Parse write response — success (11 bytes, EndCode [9..10])
{
    var response = new byte[]
    {
        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
        0x02, 0x00,                    // Response data length = 2 (LE)
        0x00, 0x00                     // End Code = OK ([9..10])
    };
    Assert(SlmpTcpIoService.ParseWriteResponse(response), "T21: Parse write response — success (11-byte frame)");
}

// Test 22: Parse write response — error end code
{
    var response = new byte[]
    {
        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
        0x02, 0x00,
        0x5C, 0xC0                     // End Code lỗi C05C
    };
    Assert(!SlmpTcpIoService.ParseWriteResponse(response), "T22: Parse write response — error end code");
}

// ==================== GROUP 3: Round-trip with Mock SLMP Server (4 tests) ====================
Console.WriteLine("\n--- Group 3: Round-trip with Mock SLMP Server (poll M1000 + switch M2014/M1000) ---");

// Test 23: Connect + BIT-UNIT read M1000 (vòng poll của app) — mock trả data byte bit4 = 1
{
    var server = await StartMockServerAsync(readValue: 1);
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        bool connected = await io.ConnectAsync();
        Assert(connected, "T23a: Connect to mock server");

        var bits = io.ReadBits(SlmpTcpIoService.DevCodeM, 1000, 1);
        Assert(bits is { Length: 1 } && bits[0], "T23b: Bit-unit read M1000 → ON (bit 4 pack)");
        io.Disconnect();
    }
    finally { server.Stop(); }
}

// Test 24: Word-unit read D1000 (vẫn hoạt động cho module khác nếu cần)
{
    var server = await StartMockServerAsync(readValue: 7);
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        await io.ConnectAsync();
        var words = io.BatchRead(SlmpTcpIoService.DevCodeD, 1000, 1);
        Assert(words is { Length: 1 } && words[0] == 7, "T24: Word-unit read returns value 7");
        io.Disconnect();
    }
    finally { server.Stop(); }
}

// Test 25: Bit-unit write M2014 = TRUE (START giao tiếp) → PLC xác nhận
{
    var server = await StartMockServerAsync();
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        await io.ConnectAsync();
        bool ok = io.WriteBit(SlmpTcpIoService.DevCodeM, 2014, true);
        Assert(ok, "T25: Bit-unit write M2014 (START) returns true");
        io.Disconnect();
    }
    finally { server.Stop(); }
}

// Test 26: Connection refused (không có server)
{
    var io = new SlmpTcpIoService("127.0.0.1", 1, timeoutMs: 500);
    bool connected = await io.ConnectAsync();
    Assert(!connected, "T26: Connection refused returns false");
}

// ==================== GROUP 4: Ethernet Register Map & Barcode Word Packing ====================
Console.WriteLine("\n--- Group 4: Ethernet Register Map & Barcode Word Packing ---");

// Test 27: StringToWords & WordsToString round-trip (EAN-13, 13 chars, 20 words)
{
    string testBarcode = "8935001234567";
    ushort[] words = MangTruyenThong.Models.PlcEthernetRegisterMap.StringToWords(testBarcode, 20);
    Assert(words.Length == 20, "T27a: StringToWords returns exact 20 words");
    // Char 0='8' (0x38), Char 1='9' (0x39) -> word 0 = 0x3938 (Low='8' 0x38, High='9' 0x39 theo chuẩn FX5U)
    Assert(words[0] == 0x3938, "T27b: Word 0 has Low='8' (0x38) High='9' (0x39) -> 0x3938");
    // Char 12='7' (0x37), Char 13=\0 -> word 6 = 0x0037 (Low='7' 0x37, High=0x00)
    Assert(words[6] == 0x0037, "T27c: Word 6 has Low='7' (0x37) High=0x00 -> 0x0037");
    Assert(words[7] == 0x0000 && words[19] == 0x0000, "T27d: Trailing words are zero-filled");

    string decoded = MangTruyenThong.Models.PlcEthernetRegisterMap.WordsToString(words);
    Assert(decoded == testBarcode, "T27e: WordsToString correctly decodes exact barcode string");
}

// Test 28: Empty/Null string produces 20 zero words
{
    ushort[] emptyWords = MangTruyenThong.Models.PlcEthernetRegisterMap.StringToWords("", 20);
    bool allZero = true;
    foreach (var w in emptyWords) if (w != 0) allZero = false;
    Assert(emptyWords.Length == 20 && allZero, "T28: Empty string produces array of all zero words");
}

// Test 29: WordsToString with null or empty
{
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.WordsToString(null) == "", "T29a: WordsToString(null) is empty");
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.WordsToString(new ushort[5]) == "", "T29b: WordsToString(all zeroes) is empty");
}

// Test 30: PlcEthernetSnapshot.FromRegisters parsing
{
    var registers = new ushort[40];
    registers[0] = 4;        // D750: Running
    registers[1] = 1;        // D751: Barcode Rq
    registers[8] = 0x0001;   // D758: bit 0 = StartAck
    registers[9] = 0x0005;   // D759: bit 0 (FreqAck) + bit 2 (DeAcclAck)
    registers[15] = 101;     // D765: Model 101
    registers[16] = 1;       // D766: Plc Error = 1
    registers[31] = 5000;    // D781: Set Freq = 50.00 Hz
    registers[32] = 4950;    // D782: Cur Freq = 49.50 Hz
    registers[37] = 250;     // D787: TK4S SV = 250
    registers[38] = 248;     // D788: TK4S PV = 248

    var snap = MangTruyenThong.Models.PlcEthernetSnapshot.FromRegisters(registers, 750);
    Assert(snap.SystemState == 4 && snap.SystemStateText.Contains("RUNNING"), "T30a: SystemState = 4 (Running)");
    Assert(snap.IsBarcodeTriggerRequested, "T30b: IsBarcodeTriggerRequested is true");
    Assert(snap.StartAck && !snap.StopAck, "T30c: StartAck is true, StopAck is false");
    Assert(snap.VfdFreqAck && snap.VfdDeAcclAck && !snap.VfdAcclAck, "T30d: VFD Acks parsed correctly");
    Assert(snap.CurrentModel == 101 && snap.HasPlcError, "T30e: Model=101, HasPlcError=true");
    Assert(Math.Abs(snap.VfdCurSetFreqHz - 50.0) < 0.001 && Math.Abs(snap.VfdCurrentFreqHz - 49.5) < 0.001, "T30f: VFD Freq Hz scaled correctly");
    Assert(snap.Tk4sSetValue == 250 && snap.Tk4sCurrentTemp == 248, "T30g: TK4S SV/PV parsed correctly");
}

// Test 31: IsBitSet boundary checks
{
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.IsBitSet(0x0001, 0), "T31a: Bit 0 is set");
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.IsBitSet(0x8000, 15), "T31b: Bit 15 is set");
    Assert(!MangTruyenThong.Models.PlcEthernetRegisterMap.IsBitSet(0x7FFF, 15), "T31c: Bit 15 is not set");
    Assert(!MangTruyenThong.Models.PlcEthernetRegisterMap.IsBitSet(0xFFFF, 16), "T31d: Bit index out of bounds returns false");
}

// ==================== GROUP 5: PlcEthernetSyncService Integration Tests ====================
Console.WriteLine("\n--- Group 5: PlcEthernetSyncService Integration Tests ---");

// Test 32: Connect & Snapshot received
{
    var server = await StartMockServerAsync();
    server.Registers[750] = 4; // Running
    server.Registers[765] = 99; // Model 99

    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        bool updated = false;
        service.SnapshotUpdated += (s, snap) =>
        {
            if (snap.SystemState == 4 && snap.CurrentModel == 99)
                updated = true;
        };

        bool ok = await service.ConnectAsync("127.0.0.1", server.Port);
        Assert(ok, "T32a: PlcEthernetSyncService connected successfully");

        // Wait up to 500ms for first snapshot poll
        for (int i = 0; i < 10 && !updated; i++) await Task.Delay(50);
        Assert(updated, "T32b: SnapshotUpdated event received with SystemState=4 and Model=99");
    }
    finally { server.Stop(); }
}

// Test 33: System command Start (M4551) with PLC Acknowledge (D758.0)
{
    var server = await StartMockServerAsync();
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);

        await service.SendStartCommandAsync();
        await Task.Delay(50);
        Assert(server.Bits[4551], "T33a: M4551 turned ON when SendStartCommandAsync invoked");

        // PLC simulates Acknowledge: turns ON D758.0
        server.Registers[758] = 0x0001;
        // Wait for next poll cycle (100ms) to detect Ack and reset M4551
        for (int i = 0; i < 10 && server.Bits[4551]; i++) await Task.Delay(50);
        Assert(!server.Bits[4551], "T33b: M4551 auto-reset to OFF after D758.0 acknowledged");
    }
    finally { server.Stop(); }
}

// Test 34: Barcode Handshake full cycle (D751=1 -> Scan -> D800..820 + M4555=1 -> D751=0 -> M4555=0)
{
    var server = await StartMockServerAsync();
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        
        service.BarcodeScanRequested += async () =>
        {
            await Task.Delay(10); // simulate scan time
            return new MangTruyenThong.Services.BarcodeResultPayload
            {
                BarcodeType = 2, // EAN13
                BarcodeText = "8935001234567",
                IsOk = true
            };
        };

        await service.ConnectAsync("127.0.0.1", server.Port);

        // Step 1: PLC triggers barcode read (D751 = 1)
        server.Registers[751] = 1;

        // Wait for service to trigger and write result
        for (int i = 0; i < 20 && !server.Bits[4555]; i++) await Task.Delay(50);
        Assert(server.Bits[4555], "T34a: M4555 (Result OK) turned ON");
        Assert(server.Registers[800] == 2, "T34b: D800 = 2 (EAN13)");

        ushort[] dataWords = new ushort[20];
        Array.Copy(server.Registers, 801, dataWords, 0, 20);
        string decoded = MangTruyenThong.Models.PlcEthernetRegisterMap.WordsToString(dataWords);
        Assert(decoded == "8935001234567", "T34c: D801..D820 contains barcode string '8935001234567'");

        // Step 2: PLC finishes processing and clears D751 to 0
        server.Registers[751] = 0;

        // Wait for service to reset M4555 back to 0
        for (int i = 0; i < 20 && server.Bits[4555]; i++) await Task.Delay(50);
        Assert(!server.Bits[4555], "T34d: M4555 auto-reset to OFF after D751 cleared to 0");
    }
    finally { server.Stop(); }
}

// Test 34_NG: Barcode Handshake NG cycle (D751=1 -> Scan NG -> Chỉ ghi D800=1, KHÔNG ghi D801..820, M4556=1)
{
    var server = await StartMockServerAsync();
    try
    {
        // Khởi tạo các thanh ghi D801..D820 với giá trị mẫu 0x55AA để xác nhận không bị ghi đè khi NG
        for (int i = 801; i <= 820; i++) server.Registers[i] = 0x55AA;

        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);

        service.BarcodeScanRequested += async () =>
        {
            await Task.Delay(10); // simulate scan time
            return new MangTruyenThong.Services.BarcodeResultPayload
            {
                BarcodeType = 1, // NG
                BarcodeText = "READ_NG",
                IsOk = false
            };
        };

        await service.ConnectAsync("127.0.0.1", server.Port);

        // Step 1: PLC triggers barcode read (D751 = 1)
        server.Registers[751] = 1;

        // Wait for service to complete and write NG flag M4556
        for (int i = 0; i < 20 && !server.Bits[4556]; i++) await Task.Delay(50);
        Assert(server.Bits[4556], "T34_NG_a: M4556 (Result NG) turned ON");
        Assert(!server.Bits[4555], "T34_NG_b: M4555 (Result OK) remains OFF");
        Assert(server.Registers[800] == 1, "T34_NG_c: D800 = 1 (Type NG)");

        // Kiểm tra D801..D820 không bị ghi đè, vẫn giữ nguyên giá trị 0x55AA ban đầu
        bool dataUntouched = true;
        for (int i = 801; i <= 820; i++)
        {
            if (server.Registers[i] != 0x55AA) dataUntouched = false;
        }
        Assert(dataUntouched, "T34_NG_d: D801..D820 KHÔNG bị ghi dữ liệu khi quét lỗi (giữ nguyên)");

        // Step 2: PLC clears D751 to 0
        server.Registers[751] = 0;

        // Wait for service to reset M4556 back to 0
        for (int i = 0; i < 20 && server.Bits[4556]; i++) await Task.Delay(50);
        Assert(!server.Bits[4556], "T34_NG_e: M4556 auto-reset to OFF after D751 cleared to 0");
    }
    finally { server.Stop(); }
}

// Test 35: Set VFD Frequency with Ack (D821 + M4559 -> D759.0 -> M4559=0)
{
    var server = await StartMockServerAsync();
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);

        await service.SetVfdFrequencyAsync(45.50); // 45.50 Hz -> 4550
        await Task.Delay(50);
        Assert(server.Registers[821] == 4550, "T35a: D821 set to 4550");
        Assert(server.Bits[4559], "T35b: M4559 turned ON");

        // PLC acknowledges: turns ON D759.0
        server.Registers[759] = 0x0001;
        for (int i = 0; i < 10 && server.Bits[4559]; i++) await Task.Delay(50);
        Assert(!server.Bits[4559], "T35c: M4559 auto-reset to OFF after D759.0 acknowledged");

        // Test 35d: Set VFD Acceleration with Ack (D822 + M4560 -> D759.1 -> M4560=0)
        await service.SetVfdAcclAsync(25); // 2.5s -> 25 (tenth-sec)
        await Task.Delay(50);
        Assert(server.Registers[822] == 25, "T35d_1: D822 set to 25 (2.5s)");
        Assert(server.Bits[4560], "T35d_2: M4560 turned ON");
        server.Registers[759] = 0x0002; // Bit 1 = AcclAck
        for (int i = 0; i < 10 && server.Bits[4560]; i++) await Task.Delay(50);
        Assert(!server.Bits[4560], "T35d_3: M4560 auto-reset to OFF after D759.1 acknowledged");

        // Test 35e: Set VFD Deceleration with Ack (D823 + M4561 -> D759.2 -> M4561=0)
        await service.SetVfdDeAcclAsync(15); // 1.5s -> 15 (tenth-sec)
        await Task.Delay(50);
        Assert(server.Registers[823] == 15, "T35e_1: D823 set to 15 (1.5s)");
        Assert(server.Bits[4561], "T35e_2: M4561 turned ON");
        server.Registers[759] = 0x0004; // Bit 2 = DeAcclAck
        for (int i = 0; i < 10 && server.Bits[4561]; i++) await Task.Delay(50);
        Assert(!server.Bits[4561], "T35e_3: M4561 auto-reset to OFF after D759.2 acknowledged");

        // Test 35f: Set VFD Jog Frequency with Ack (D824 + M4573 -> D759.5 -> M4573=0)
        await service.SetVfdJogFreqAsync(6.50); // 6.50 Hz -> 650
        await Task.Delay(50);
        Assert(server.Registers[824] == 650, "T35f_1: D824 set to 650 (6.50 Hz)");
        Assert(server.Bits[4573], "T35f_2: M4573 turned ON");
        server.Registers[759] = 0x0020; // Bit 5 = JogFreqAck (0x20 = 32)
        for (int i = 0; i < 10 && server.Bits[4573]; i++) await Task.Delay(50);
        Assert(!server.Bits[4573], "T35f_3: M4573 auto-reset to OFF after D759.5 acknowledged");

        // Test 35g: Set VFD Jog Acceleration with Ack (D825 + M4562 -> D759.3 -> M4562=0)
        await service.SetVfdJogAcclAsync(8); // 0.8s -> 8 (tenth-sec)
        await Task.Delay(50);
        Assert(server.Registers[825] == 8, "T35g_1: D825 set to 8 (0.8s)");
        Assert(server.Bits[4562], "T35g_2: M4562 turned ON");
        server.Registers[759] = 0x0008; // Bit 3 = JogAcclAck (0x08 = 8)
        for (int i = 0; i < 10 && server.Bits[4562]; i++) await Task.Delay(50);
        Assert(!server.Bits[4562], "T35g_3: M4562 auto-reset to OFF after D759.3 acknowledged");

        // Test 35h: Set VFD Jog Deceleration with Ack (D826 + M4563 -> D759.4 -> M4563=0)
        await service.SetVfdJogDeAcclAsync(12); // 1.2s -> 12 (tenth-sec)
        await Task.Delay(50);
        Assert(server.Registers[826] == 12, "T35h_1: D826 set to 12 (1.2s)");
        Assert(server.Bits[4563], "T35h_2: M4563 turned ON");
        server.Registers[759] = 0x0010; // Bit 4 = JogDeAcclAck (0x10 = 16)
        for (int i = 0; i < 10 && server.Bits[4563]; i++) await Task.Delay(50);
        Assert(!server.Bits[4563], "T35h_3: M4563 auto-reset to OFF after D759.4 acknowledged");
    }
    finally { server.Stop(); }
}

// --- Group 6: Production Classification & Sa Bàn Hardware Alignment ---
Console.WriteLine("\n--- Group 6: Production Classification & Sa Bàn Hardware Alignment ---");
{
    // T36: Test Snapshot state mappings with Hardware Tower Lamp states
    var runningSnap = new MangTruyenThong.Models.PlcEthernetSnapshot { SystemState = 4, HasPlcError = false };
    Assert(runningSnap.SystemStateText.Contains("RUNNING"), "T36a: SystemState=4 maps to RUNNING (Green Tower Lamp Y22)");

    var errorSnap = new MangTruyenThong.Models.PlcEthernetSnapshot { SystemState = 5, HasPlcError = true };
    Assert(errorSnap.SystemStateText.Contains("ERROR") && errorSnap.HasPlcError, "T36b: SystemState=5 maps to ERROR (Red Tower Lamp Y20 & Buzzer Y23)");

    var manualSnap = new MangTruyenThong.Models.PlcEthernetSnapshot { SystemState = 0, HasPlcError = false };
    Assert(manualSnap.SystemStateText.Contains("MANUAL"), "T36c: SystemState=0 maps to MANUAL (Yellow Tower Lamp Y21)");

    // T37: Barcode Result Payload Types (1=NG, 2=EAN13, 3=Code128, 4=QR)
    var pEan = new MangTruyenThong.Services.BarcodeResultPayload { BarcodeType = 2, BarcodeText = "8935001234567", IsOk = true };
    Assert(pEan.BarcodeType == 2 && pEan.IsOk, "T37a: EAN13 payload has type=2 and IsOk=true");

    var pCode128 = new MangTruyenThong.Services.BarcodeResultPayload { BarcodeType = 3, BarcodeText = "TYPE1-0012", IsOk = true };
    Assert(pCode128.BarcodeType == 3 && pCode128.IsOk, "T37b: Code128 payload has type=3 and IsOk=true");

    var pQr = new MangTruyenThong.Services.BarcodeResultPayload { BarcodeType = 4, BarcodeText = "QR-PRODUCT-X", IsOk = true };
    Assert(pQr.BarcodeType == 4 && pQr.IsOk, "T37c: QR payload has type=4 and IsOk=true");

    var pNg = new MangTruyenThong.Services.BarcodeResultPayload { BarcodeType = 1, BarcodeText = "NO_READ", IsOk = false };
    Assert(pNg.BarcodeType == 1 && !pNg.IsOk, "T37d: NG payload has type=1 and IsOk=false");
}

// --- Group 7: Matrix 220 M4557 & Hardware Trigger Hold Tests ---
Console.WriteLine("\n--- Group 7: Matrix 220 M4557 & Hardware Trigger Hold Tests ---");
{
    var server = await StartMockServerAsync();
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);

        // T38: SetBarcodeReaderConnectedAsync updates M4557 on PLC
        await service.SetBarcodeReaderConnectedAsync(true);
        await Task.Delay(50);
        Assert(server.Bits[4557], "T38a: M4557 (Reader Connected) set to TRUE");

        await service.SetBarcodeReaderConnectedAsync(false);
        await Task.Delay(50);
        Assert(!server.Bits[4557], "T38b: M4557 (Reader Connected) set to FALSE");

        // T39: Hardware / External Trigger (D751=0) holds M4555 for 500ms then auto-resets
        var extPayload = new MangTruyenThong.Services.BarcodeResultPayload
        {
            BarcodeType = 3, // Code 128
            BarcodeText = "CODE128-EXT-TEST",
            IsOk = true
        };
        await service.CompleteBarcodeScanAsync(extPayload, fromD751: false);
        await Task.Delay(50);

        Assert(server.Bits[4555], "T39a: M4555 turned ON immediately for external trigger");
        Assert(server.Registers[800] == 3, "T39b: D800 = 3 (Code 128)");

        ushort[] words = new ushort[20];
        Array.Copy(server.Registers, 801, words, 0, 20);
        string decoded = MangTruyenThong.Models.PlcEthernetRegisterMap.WordsToString(words);
        Assert(decoded == "CODE128-EXT-TEST", "T39c: D801..D820 contains 'CODE128-EXT-TEST'");

        // Before 500ms, M4555 should still be ON (hold time)
        await Task.Delay(200);
        Assert(server.Bits[4555], "T39d: M4555 still ON at 250ms (safe hold window for PLC)");

        // Wait until > 550ms, poll cycle should auto-clear M4555
        for (int i = 0; i < 15 && server.Bits[4555]; i++) await Task.Delay(60);
        Assert(!server.Bits[4555], "T39e: M4555 auto-reset to OFF after 500ms hold time");
    }
    finally { server.Stop(); }
}

// --- Group 8: PLC Config Data (D2500 hold time, D752.0, D755.1) ---
Console.WriteLine("\n--- Group 8: PLC Config Data (D2500 / D752.0 / D755.1) ---");

// T40: Hằng số bản đồ địa chỉ khối cấu hình
{
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.ConfigBlockStart == 2500,
        "T40a: ConfigBlockStart = 2500 (D2500)");
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.AddrRecvCmdFlagsHoldTime == 2500,
        "T40b: AddrRecvCmdFlagsHoldTime = D2500");
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.ConfigBlockCount >= 1,
        "T40c: ConfigBlockCount >= 1");
    Assert(MangTruyenThong.Models.PlcEthernetRegisterMap.IsValidHoldTime(100) &&
           MangTruyenThong.Models.PlcEthernetRegisterMap.IsValidHoldTime(5000) &&
           !MangTruyenThong.Models.PlcEthernetRegisterMap.IsValidHoldTime(99) &&
           !MangTruyenThong.Models.PlcEthernetRegisterMap.IsValidHoldTime(5001),
        "T40d: IsValidHoldTime chỉ chấp nhận 100..5000 ms");
}

// T41: D2500 = 0 (PLC chưa cấu hình) → dùng mặc định 500/1500
{
    var server = await StartMockServerAsync();
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);
        await Task.Delay(300); // chờ ít nhất 1 vòng poll đọc D2500

        Assert(service.PlcHoldTimeMs == 0, "T41a: PlcHoldTimeMs = 0 (chưa cấu hình)");
        Assert(service.EffectiveResultHoldMs == 500 && service.EffectiveAckTimeoutMs == 1500,
            "T41b: D2500=0 → fallback 500ms (giữ cờ) / 1500ms (timeout Ack)");
    }
    finally { server.Stop(); }
}

// T42: D2500 = 1200 hợp lệ → áp dụng cho cả giữ cờ và timeout Ack
{
    var server = await StartMockServerAsync();
    server.Registers[2500] = 1200;
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);

        for (int i = 0; i < 20 && service.PlcHoldTimeMs != 1200; i++) await Task.Delay(50);
        Assert(service.PlcHoldTimeMs == 1200, "T42a: D2500=1200 được đọc về service");
        Assert(service.EffectiveResultHoldMs == 1200 && service.EffectiveAckTimeoutMs == 1200,
            "T42b: Áp dụng 1200ms cho giữ cờ và timeout Ack");
    }
    finally { server.Stop(); }
}

// T43: D2500 = 50 (ngoài khoảng 100..5000) → bỏ qua, dùng mặc định
{
    var server = await StartMockServerAsync();
    server.Registers[2500] = 50;
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);

        for (int i = 0; i < 20 && service.PlcHoldTimeMs != 50; i++) await Task.Delay(50);
        Assert(service.PlcHoldTimeMs == 50, "T43a: D2500=50 vẫn được đọc về");
        Assert(service.EffectiveResultHoldMs == 500 && service.EffectiveAckTimeoutMs == 1500,
            "T43b: D2500 ngoài khoảng → fallback 500/1500");
    }
    finally { server.Stop(); }
}

// T44: D752.0 = 1 (Return Barcode Data Not Req) → chỉ ghi D800, không ghi D801..D820
{
    var server = await StartMockServerAsync();
    server.Registers[752] = 0x0001; // D752.0 = 1
    for (int i = 801; i <= 820; i++) server.Registers[i] = 0x55AA;
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        service.BarcodeScanRequested += async () =>
        {
            await Task.Delay(10);
            return new MangTruyenThong.Services.BarcodeResultPayload
            {
                BarcodeType = 2,
                BarcodeText = "8935001234567",
                IsOk = true
            };
        };

        await service.ConnectAsync("127.0.0.1", server.Port);
        server.Registers[751] = 1;

        for (int i = 0; i < 20 && !server.Bits[4555]; i++) await Task.Delay(50);
        Assert(server.Bits[4555], "T44a: M4555 (Result OK) vẫn bật");
        Assert(server.Registers[800] == 2, "T44b: D800 = 2 (EAN13)");

        bool untouched = true;
        for (int i = 801; i <= 820; i++)
        {
            if (server.Registers[i] != 0x55AA) untouched = false;
        }
        Assert(untouched, "T44c: D752.0=1 → D801..D820 KHÔNG bị ghi (giữ 0x55AA)");

        server.Registers[751] = 0;
        for (int i = 0; i < 20 && server.Bits[4555]; i++) await Task.Delay(50);
    }
    finally { server.Stop(); }
}

// T45: D755.1 = 1 (CMD bit Auto OFF Not Req) → không tự hạ theo timeout, chỉ hạ khi Ack
{
    var server = await StartMockServerAsync();
    server.Registers[2500] = 200;      // timeout Ack ngắn để test nhanh
    server.Registers[755] = 0x0002;    // D755.1 = 1
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);
        for (int i = 0; i < 20 && service.EffectiveAckTimeoutMs != 200; i++) await Task.Delay(50);

        await service.SendStartCommandAsync();
        await Task.Delay(50);
        Assert(server.Bits[4551], "T45a: M4551 bật sau khi gửi START");

        // Quá 3x timeout (200ms) nhưng D755.1=1 → KHÔNG được tự hạ
        await Task.Delay(700);
        Assert(server.Bits[4551], "T45b: D755.1=1 → M4551 vẫn ON dù quá timeout");

        // PLC Ack → lúc này mới được hạ
        server.Registers[758] = 0x0001; // D758.0
        for (int i = 0; i < 20 && server.Bits[4551]; i++) await Task.Delay(50);
        Assert(!server.Bits[4551], "T45c: D755.1=1 → M4551 chỉ hạ khi có Ack D758.0");
    }
    finally { server.Stop(); }
}

// T46: D755.1 = 0 (mặc định) → vẫn tự hạ theo timeout khi PLC không Ack
{
    var server = await StartMockServerAsync();
    server.Registers[2500] = 200;
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);
        for (int i = 0; i < 20 && service.EffectiveAckTimeoutMs != 200; i++) await Task.Delay(50);

        await service.SendStopCommandAsync();
        await Task.Delay(50);
        Assert(server.Bits[4552], "T46a: M4552 bật sau khi gửi STOP");

        for (int i = 0; i < 20 && server.Bits[4552]; i++) await Task.Delay(50);
        Assert(!server.Bits[4552], "T46b: D755.1=0 → M4552 tự hạ theo timeout (không cần Ack)");
    }
    finally { server.Stop(); }
}

// T47: D2500 = 1000 → cờ kết quả M4555 được giữ ~1000ms (không còn cứng 500ms)
{
    var server = await StartMockServerAsync();
    server.Registers[2500] = 1000;
    try
    {
        var io = new SlmpTcpIoService("127.0.0.1", server.Port);
        using var service = new MangTruyenThong.Services.PlcEthernetSyncService(io);
        await service.ConnectAsync("127.0.0.1", server.Port);
        for (int i = 0; i < 20 && service.EffectiveResultHoldMs != 1000; i++) await Task.Delay(50);

        await service.CompleteBarcodeScanAsync(new MangTruyenThong.Services.BarcodeResultPayload
        {
            BarcodeType = 3,
            BarcodeText = "HOLD-1000-TEST",
            IsOk = true
        }, fromD751: false);

        await Task.Delay(50);
        Assert(server.Bits[4555], "T47a: M4555 bật ngay sau khi gửi kết quả");

        await Task.Delay(600); // tổng ~650ms < 1000ms
        Assert(server.Bits[4555], "T47b: D2500=1000 → M4555 vẫn ON ở ~650ms");

        for (int i = 0; i < 25 && server.Bits[4555]; i++) await Task.Delay(80);
        Assert(!server.Bits[4555], "T47c: M4555 hạ sau khi hết hold time 1000ms");
    }
    finally { server.Stop(); }
}

// T48: Matrix220Service.TryFindCompleteJpegFrame không cắt nhầm vào EXIF FF D9 khi ảnh đến nhiều chunk
{
    var streamBytes = new System.Collections.Generic.List<byte>();
    // 21-byte Matrix 220 prefix header
    for (int i = 0; i < 21; i++) streamBytes.Add((byte)(0x30 + (i % 10)));
    // Main JPEG SOI
    streamBytes.Add(0xFF); streamBytes.Add(0xD8);
    // APP1 EXIF segment containing an embedded thumbnail (FF D8 ... FF D9)
    byte[] app1Payload = new byte[]
    {
        0x45, 0x78, 0x69, 0x66, 0x00, 0x00,
        0xFF, 0xD8, 0x11, 0x22, 0xFF, 0xD9
    };
    int app1Len = app1Payload.Length + 2;
    streamBytes.Add(0xFF); streamBytes.Add(0xE1);
    streamBytes.Add((byte)(app1Len >> 8)); streamBytes.Add((byte)(app1Len & 0xFF));
    streamBytes.AddRange(app1Payload);

    // Chunk 1 chưa có SOS FF DA và EOI thật -> phải trả về false
    bool partialFound = MangTruyenThong.Services.JpegFrameExtractor.TryFindCompleteJpegFrame(streamBytes, out _, out _);
    Assert(!partialFound, "T48a: Không cắt nhầm tại FF D9 trong EXIF APP1 khi ảnh chưa đủ");

    // Bổ sung SOS FF DA + scan data (kèm byte-stuffed FF 00 & RST0 FF D0) + EOI thật FF D9
    streamBytes.Add(0xFF); streamBytes.Add(0xDA);
    streamBytes.Add(0x00); streamBytes.Add(0x04); streamBytes.Add(0x01); streamBytes.Add(0x00);
    streamBytes.AddRange(new byte[] { 0xAA, 0xFF, 0x00, 0xBB, 0xFF, 0xD0, 0xCC });
    streamBytes.Add(0xFF); streamBytes.Add(0xD9);

    bool completeFound = MangTruyenThong.Services.JpegFrameExtractor.TryFindCompleteJpegFrame(streamBytes, out int soi, out int eoi);
    Assert(completeFound, "T48b: Nhận diện đủ JPEG hoàn chỉnh sau SOS FF DA");
    Assert(soi == 21, $"T48c: SOI đúng sau 21-byte prefix (soi={soi})");
    Assert(eoi == streamBytes.Count - 1, $"T48d: EOI đúng ở cuối frame (eoi={eoi}, expected={streamBytes.Count - 1})");
}

// T49: ESP32 Gateway GWCF V1 binary encode/decode round-trip (ConfigCodec.cpp compatible)
{
    var doc = MangTruyenThong.Models.GwConfigurationDocument.CreateSaBanDefault();
    byte[] gwcf = MangTruyenThong.Services.GatewayConfigCodec.Encode(doc);
    Assert(gwcf.Length > 16 && gwcf.Length <= 4096, $"T49a: Ảnh GWCF kích thước hợp lệ ({gwcf.Length}B)");
    Assert(gwcf[0] == (byte)'G' && gwcf[1] == (byte)'W' && gwcf[2] == (byte)'C' && gwcf[3] == (byte)'F',
        "T49b: Header magic = GWCF");

    var decoded = MangTruyenThong.Services.GatewayConfigCodec.Decode(gwcf);
    Assert(decoded.Ports.Count == 2 && decoded.Routes.Count == 2 && decoded.AddressMaps.Count == 2 && decoded.Polls.Count == 1,
        "T49c: Decode đủ 11 section GWCF");
    Assert(decoded.Ports[0].IpString == "192.168.3.80" && decoded.Endpoints[0].TcpListenPort == 502,
        "T49d: Giữ nguyên cấu hình Ethernet W5500 192.168.3.80:502");
}

// T50: ESP32 Gateway GWCP V1 transport frame build + CRC32 + skip UART0 boot log
{
    byte[] respFrame = MangTruyenThong.Services.GwcpFrameCodec.BuildFrame(0x81, 7, new byte[] { 0x00 });
    var rxBuf = new System.Collections.Generic.List<byte>(System.Text.Encoding.ASCII.GetBytes("rst:0x1 (POWERON_RESET)\r\nboot:0x13\r\n"));
    rxBuf.AddRange(respFrame);

    bool ok = MangTruyenThong.Services.GwcpFrameCodec.TryExtractFrame(rxBuf, out byte cmd, out ushort seq, out byte[] payload);
    Assert(ok, "T50a: Bỏ qua boot log UART0 và tách đúng khung GWCP");
    Assert(cmd == 0x81 && seq == 7 && payload.Length == 1 && payload[0] == 0x00,
        "T50b: Command/Sequence/Status GWCP khớp chính xác");
}

// ==================== GROUP 9: CameraTransactionCoordinator & Image Correlation (E1) ====================
Console.WriteLine("\n--- Group 9: CameraTransactionCoordinator & Image Correlation (E1) ---");
{
    var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock();
    var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);

    // T51: Chu kỳ PlcAutoD751 chuẩn (đủ mốc A->B->C->D->E->F và nhánh ảnh B->I, ảnh đến sau mã)
    clock.AdvanceMicroseconds(10_000); // T = 10 ms
    bool started1 = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx1);
    Assert(started1 && tx1 != null && tx1.MilestoneA_Us == 10_000, "T51a: Bắt đầu giao dịch TXN-0001 từ D751 ở mốc A = 10ms");

    clock.AdvanceMicroseconds(2_500); // T = 12.5 ms
    coord.MarkTriggerSent(tx1!.TransactionId);
    Assert(tx1.MilestoneB_Us == 12_500, "T51b: Ghi nhận mốc B (gửi trigger 'T') = 12.5ms");

    clock.AdvanceMicroseconds(18_400); // T = 30.9 ms (B->C = 18.4ms)
    var rxEv1 = coord.OnBarcodePacketObserved("8935001234567", 2, true, "38 39 33");
    Assert(tx1.MilestoneC_Us == 30_900 && rxEv1.CorrelationRole == "PrimaryTransaction", "T51c: Ghi nhận mốc C (nhận mã) = 30.9ms");

    clock.AdvanceMicroseconds(5_100); // T = 36.0 ms (ảnh đến sau mã 5.1ms, B->I = 23.5ms)
    var imgEv1 = coord.OnImageFrameObserved(new byte[] { 0xFF, 0xD8, 0x00, 0xFF, 0xD9 }, "images/TXN-0001.jpg");
    Assert(tx1.MilestoneI_Us == 36_000 && tx1.ImageStatus == MangTruyenThong.Models.Tracing.ImageMatchStatus.MatchedInTransactionWindow && imgEv1.TransactionId == tx1.TransactionId,
        "T51d: Ảnh đến sau mã trong cửa sổ hợp lệ được ghép đúng vào TXN-0001 (B->I = 23.5ms)");

    clock.AdvanceMicroseconds(1_200); // T = 37.2 ms
    coord.MarkPlcWriteStarted(tx1.TransactionId);
    clock.AdvanceMicroseconds(4_800); // T = 42.0 ms
    coord.MarkPlcWriteAcked(tx1.TransactionId);
    Assert(tx1.MilestoneD_Us == 37_200 && tx1.MilestoneE_Us == 42_000, "T51e: Ghi nhận mốc D (ghi PLC) và E (SLMP EndCode=0x0000)");

    clock.AdvanceMicroseconds(510_000); // T = 552.0 ms (PLC hạ D751 sau thời gian giữ cờ)
    coord.OnPlcD751Observed(false);
    Assert(tx1.MilestoneF_Us == 552_000 && tx1.State == MangTruyenThong.Models.Tracing.ScanTransactionState.CompletedPlcCleared,
        "T51f: Ghi nhận mốc F khi quan sát PLC hạ D751 về 0 và hoàn tất giao dịch");

    // T52: Ảnh JPEG đến TRƯỚC mã trong cửa sổ giao dịch hiện tại
    clock.AdvanceMicroseconds(100_000);
    bool started2 = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx2);
    clock.AdvanceMicroseconds(2_000);
    coord.MarkTriggerSent(tx2!.TransactionId);
    clock.AdvanceMicroseconds(14_000); // Ảnh đến trước mã
    var imgEv2 = coord.OnImageFrameObserved(new byte[] { 0xFF, 0xD8, 0x01, 0xFF, 0xD9 }, "images/TXN-0002.jpg");
    clock.AdvanceMicroseconds(4_000); // Mã đến sau ảnh
    coord.OnBarcodePacketObserved("CODE128-PREIMG", 3, true, "43 4F 44 45");
    coord.MarkPlcWriteStarted(tx2.TransactionId);
    coord.MarkPlcWriteAcked(tx2.TransactionId);
    clock.AdvanceMicroseconds(505_000);
    coord.OnPlcD751Observed(false);
    Assert(tx2.ImageStatus == MangTruyenThong.Models.Tracing.ImageMatchStatus.MatchedInTransactionWindow && imgEv2.TransactionId == tx2.TransactionId,
        "T52: Ảnh đến trước mã trong cửa sổ hợp lệ vẫn ghép đúng vào TXN-0002");

    // T53: Giao dịch thiếu ảnh (MissingImageTimeout) -> ảnh của lượt sau KHÔNG được gán lùi vào giao dịch cũ
    clock.AdvanceMicroseconds(50_000);
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx3);
    coord.MarkTriggerSent(tx3!.TransactionId);
    clock.AdvanceMicroseconds(20_000);
    coord.OnBarcodePacketObserved("893000333", 2, true, "38 39");
    coord.MarkPlcWriteStarted(tx3.TransactionId);
    coord.MarkPlcWriteAcked(tx3.TransactionId);
    clock.AdvanceMicroseconds(1_600_000); // Vượt ImageWaitWindowMs (1500ms) và HoldTime (500ms)
    coord.OnPlcD751Observed(false);
    coord.CheckTimeouts();
    Assert(tx3.ImageStatus == MangTruyenThong.Models.Tracing.ImageMatchStatus.MissingImageTimeout,
        "T53a: Hết hạn chờ ảnh 1500ms -> TXN-0003 đóng cửa sổ ảnh với MissingImageTimeout");

    // Bắt đầu TXN-0004 và nhận ảnh cho TXN-0004
    clock.AdvanceMicroseconds(20_000);
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx4);
    coord.MarkTriggerSent(tx4!.TransactionId);
    clock.AdvanceMicroseconds(15_000);
    var imgEv4 = coord.OnImageFrameObserved(new byte[] { 0xFF, 0xD8, 0x04, 0xFF, 0xD9 }, "images/TXN-0004.jpg");
    coord.OnBarcodePacketObserved("893000444", 2, true, "38 39");
    coord.MarkPlcWriteStarted(tx4.TransactionId);
    coord.MarkPlcWriteAcked(tx4.TransactionId);
    clock.AdvanceMicroseconds(510_000);
    coord.OnPlcD751Observed(false);
    Assert(tx3.ImageStatus == MangTruyenThong.Models.Tracing.ImageMatchStatus.MissingImageTimeout &&
           tx3.ImageRelativePath == null &&
           tx4.ImageStatus == MangTruyenThong.Models.Tracing.ImageMatchStatus.MatchedInTransactionWindow &&
           imgEv4.TransactionId == tx4.TransactionId,
        "T53b: Ảnh của TXN-0004 không bị gán lùi vào TXN-0003 bị thiếu ảnh trước đó");

    // T54: Giao dịch timeout chờ mã (3000ms) -> kết quả đến muộn bị cô lập (LateOrRejected), không gán sang lượt mới
    clock.AdvanceMicroseconds(50_000);
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx5);
    coord.MarkTriggerSent(tx5!.TransactionId);
    clock.AdvanceMicroseconds(3_100_000); // Quá 3000ms
    coord.CheckTimeouts();
    Assert(tx5.State == MangTruyenThong.Models.Tracing.ScanTransactionState.TimedOut,
        "T54a: Quá 3000ms không nhận được mã -> TXN-0005 chuyển sang TimedOut");

    clock.AdvanceMicroseconds(100_000); // Mã đến muộn ở 3200ms
    var lateEv = coord.OnBarcodePacketObserved("LATE-BARCODE-999", 3, true, "4C 41 54 45");
    Assert(lateEv.CorrelationRole == "LateOrRejected" && lateEv.TransactionId == null,
        "T54b: Bản tin mã đến muộn sau timeout bị cô lập với CorrelationRole=LateOrRejected");

    // T54c: Trong cửa sổ canh gác 500ms ngay sau khi timeout, nếu có yêu cầu tạo giao dịch mới hoặc mã muộn tới thì KHÔNG được gán nhầm vào giao dịch mới
    clock.AdvanceMicroseconds(50_000); // Vẫn trong cửa sổ 500ms sau timeout (3250ms < 3600ms)
    bool startedInCooldown = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out _);
    Assert(!startedInCooldown && coord.NeedsResync,
        "T54c: Chặn tạo giao dịch mới khi đang trong cửa sổ canh gác 500ms sau timeout (NeedsResync=true)");

    // T55: Khi đang bận giao dịch tự động, trigger tay và benchmark bị từ chối rõ ràng
    clock.AdvanceMicroseconds(600_000); // Hết cooldown
    coord.ConfirmResync("Operator confirmed camera idle for T55");
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx6);
    coord.MarkTriggerSent(tx6!.TransactionId);
    bool manualWhileBusy = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.ManualScada, 500, out _);
    bool benchWhileBusy = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.Benchmark, 500, out _);
    Assert(!manualWhileBusy && !benchWhileBusy && coord.RejectedBusyCount == 3,
        "T55: Trigger tay và Benchmark khi đang có giao dịch bận bị từ chối rõ ràng (RejectedBusyCount=3)");

    // T56: Nhiều hơn 1 ảnh rơi vào cùng cửa sổ giao dịch -> AmbiguousMultipleImages
    clock.AdvanceMicroseconds(10_000);
    coord.OnImageFrameObserved(new byte[] { 0xFF, 0xD8, 0x06, 0xFF, 0xD9 }, "images/TXN-0006a.jpg");
    clock.AdvanceMicroseconds(5_000);
    coord.OnImageFrameObserved(new byte[] { 0xFF, 0xD8, 0x07, 0xFF, 0xD9 }, "images/TXN-0006b.jpg");
    Assert(tx6.ImageStatus == MangTruyenThong.Models.Tracing.ImageMatchStatus.AmbiguousMultipleImages,
        "T56: Hai ảnh rơi vào cùng cửa sổ một giao dịch được đánh dấu AmbiguousMultipleImages");
}

// ==================== GROUP 10: SemanticTagRegistry, 4D Quality & DiagnosticRuleEngine (E2) ====================
Console.WriteLine("\n--- Group 10: SemanticTagRegistry, 4D Quality & DiagnosticRuleEngine (E2) ---");
{
    var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock();
    var registry = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
    var ruleEngine = new MangTruyenThong.Services.Tracing.DiagnosticRuleEngine(registry);

    byte[] WithCrc(params byte[] payload)
    {
        ushort crc = MangTruyenThong.Utils.Crc16Utility.CalculateCRC16(payload, 0, payload.Length);
        var full = new byte[payload.Length + 2];
        Array.Copy(payload, full, payload.Length);
        full[payload.Length] = (byte)(crc & 0xFF);
        full[payload.Length + 1] = (byte)((crc >> 8) & 0xFF);
        return full;
    }

    // T57: Tra cứu & giải mã phản hồi Delta VFD-EL (Slave 2, FC 03, reg 0x2103 = 1740 -> 17.40 Hz, PlcIntermediateAddress=D782) & TK4S (Slave 1, FC 04, reg 0x03E8 = 30 -> 30.0 °C)
    clock.AdvanceMicroseconds(10_000);
    // Request trước để biết địa chỉ bắt đầu 0x2103
    byte[] vfdReq = WithCrc(0x02, 0x03, 0x21, 0x03, 0x00, 0x01);
    registry.DecodeModbusRtuFrame(vfdReq, isRequest: true, clock.ElapsedMicroseconds);
    // Response: Slave=2, FC=3, ByteCount=2, Data=0x06CC (1740) -> 17.40 Hz
    byte[] vfdResp = WithCrc(0x02, 0x03, 0x02, 0x06, 0xCC);
    var vfdEval = registry.DecodeModbusRtuFrame(vfdResp, isRequest: false, clock.ElapsedMicroseconds);
    Assert(vfdEval.Quality.FrameValidity == MangTruyenThong.Models.Tracing.FrameValidityState.Valid &&
           vfdEval.Quality.Interpretability == MangTruyenThong.Models.Tracing.InterpretabilityState.FullProfile &&
           vfdEval.DecodedTags.Count == 1 &&
           Math.Abs(vfdEval.DecodedTags[0].ScaledValue - 17.40) < 0.001 &&
           vfdEval.DecodedTags[0].Unit == "Hz" &&
           vfdEval.DecodedTags[0].PlcIntermediateAddress == "D782" &&
           vfdEval.DecodedTags[0].ReferenceSource.Contains("VFD-EL"),
        "T57a: Giải mã phản hồi Delta VFD-EL 0x2103 (raw 1740 -> 17.40 Hz, trung gian D782, nguồn manual VFD-EL)");

    byte[] tk4sReq = WithCrc(0x01, 0x04, 0x03, 0xE8, 0x00, 0x01);
    registry.DecodeModbusRtuFrame(tk4sReq, isRequest: true, clock.ElapsedMicroseconds);
    byte[] tk4sResp = WithCrc(0x01, 0x04, 0x02, 0x00, 0x1E); // 30 -> 30.0 °C
    var tk4sEval = registry.DecodeModbusRtuFrame(tk4sResp, isRequest: false, clock.ElapsedMicroseconds);
    Assert(tk4sEval.DecodedTags.Count == 1 &&
           Math.Abs(tk4sEval.DecodedTags[0].ScaledValue - 30.0) < 0.001 &&
           tk4sEval.DecodedTags[0].Unit == "°C",
        "T57b: Giải mã phản hồi TK4S 0x03E8 (raw 30 -> 30.0 °C, hồ sơ thử nghiệm)");

    // T58: Khung Modbus sai CRC -> FrameValidity = CrcError, RULE-01 kích hoạt, KHÔNG ghi đè giá trị tin cậy 17.40 Hz
    byte[] badCrcResp = new byte[] { 0x02, 0x03, 0x02, 0x13, 0x88, 0x00, 0x00 }; // 5000 (50.00 Hz) nhưng CRC sai
    var badEval = registry.DecodeModbusRtuFrame(badCrcResp, isRequest: false, clock.ElapsedMicroseconds);
    var badAlerts = ruleEngine.EvaluateFrame(badEval, 101, clock.UtcNow);
    double? trustedFreq = registry.GetLastTrustedScaledValue("VFD_FREQ_OUT");
    Assert(badEval.Quality.FrameValidity == MangTruyenThong.Models.Tracing.FrameValidityState.CrcError &&
           badAlerts.Exists(a => a.RuleId == "RULE-01") &&
           trustedFreq.HasValue && Math.Abs(trustedFreq.Value - 17.40) < 0.001,
        "T58: Khung sai CRC bị đánh dấu CrcError, kích hoạt RULE-01 và bảo toàn giá trị tin cậy 17.40 Hz");

    // T59: Khung đọc thanh ghi không có trong profile -> StructuralOnlyNoProfile, kích hoạt RULE-02
    byte[] unknownReq = WithCrc(0x09, 0x03, 0x99, 0x99, 0x00, 0x01);
    var unkEval = registry.DecodeModbusRtuFrame(unknownReq, isRequest: true, clock.ElapsedMicroseconds);
    var unkAlerts = ruleEngine.EvaluateFrame(unkEval, 102, clock.UtcNow);
    Assert(unkEval.Quality.Interpretability == MangTruyenThong.Models.Tracing.InterpretabilityState.StructuralOnlyNoProfile &&
           unkAlerts.Exists(a => a.RuleId == "RULE-02"),
        "T59: Địa chỉ/Slave ngoài hồ sơ nhận StructuralOnlyNoProfile và kích hoạt RULE-02");

    // T60: Quá thời hạn 3000ms không nhận cập nhật -> StaleObserved (RULE-03); đọc qua cache Gateway -> GatewayCachedUnknownAge
    clock.AdvanceMicroseconds(3_500_000); // +3.5s
    var staleAlerts = ruleEngine.CheckStaleTags(clock.ElapsedMicroseconds, clock.UtcNow, staleThresholdMs: 3000);
    var gwEval = registry.DecodeModbusRtuFrame(vfdResp, isRequest: false, clock.ElapsedMicroseconds, isFromGatewayCache: true);
    Assert(staleAlerts.Exists(a => a.RuleId == "RULE-03") &&
           gwEval.Quality.Freshness == MangTruyenThong.Models.Tracing.FreshnessState.GatewayCachedUnknownAge,
        "T60: Tag quá hạn 3000ms phát cảnh báo RULE-03; dữ liệu từ cache Gateway gắn nhãn GatewayCachedUnknownAge");

    // T61: Xuất & nạp thêm hồ sơ tag mới từ JSON không cần sửa code giải mã
    string exportedJson = registry.ExportToJson();
    var customProfile = new MangTruyenThong.Services.Tracing.SemanticTagProfile
    {
        TagId = "CUSTOM_PRESSURE_PV",
        DisplayName = "Áp suất đường ống thử nghiệm",
        Role = "Actual",
        DeviceName = "Cảm biến áp suất Slave 5",
        SlaveId = 5,
        RegisterAddress = 0x0100,
        SourceAddress = "0x0100",
        PlcIntermediateAddress = "D795",
        Scale = 0.1,
        Unit = "bar",
        ReferenceSource = "Custom Sensor Datasheet v1.0",
        ProfileVersion = "1.1"
    };
    registry.RegisterOrUpdateProfile(customProfile);
    string jsonWithCustom = registry.ExportToJson();
    var registry2 = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
    int loadedCount = registry2.LoadFromJson(jsonWithCustom);
    registry2.DecodeModbusRtuFrame(WithCrc(0x05, 0x03, 0x01, 0x00, 0x00, 0x01), isRequest: true, clock.ElapsedMicroseconds);
    var customEval = registry2.DecodeModbusRtuFrame(WithCrc(0x05, 0x03, 0x02, 0x00, 0x32), isRequest: false, clock.ElapsedMicroseconds); // 50 * 0.1 = 5.0 bar
    Assert(loadedCount > 10 && customEval.DecodedTags.Count == 1 &&
           Math.Abs(customEval.DecodedTags[0].ScaledValue - 5.0) < 0.001 &&
           customEval.DecodedTags[0].Unit == "bar",
        "T61: Nạp thêm hồ sơ thiết bị mới từ JSON giải mã đúng 5.0 bar không cần sửa code");

    // T61b: Hỗ trợ CRC đảo byte của TK4S và không gán nhầm FullProfile cho Exception FC
    ushort rawTkCrc = MangTruyenThong.Utils.Crc16Utility.CalculateCRC16(new byte[] { 0x01, 0x04, 0x02, 0x00, 0x1E }, 0, 5);
    byte[] swappedTkResp = new byte[] { 0x01, 0x04, 0x02, 0x00, 0x1E, (byte)((rawTkCrc >> 8) & 0xFF), (byte)(rawTkCrc & 0xFF) };
    registry.DecodeModbusRtuFrame(WithCrc(0x01, 0x04, 0x03, 0xE8, 0x00, 0x01), isRequest: true, clock.ElapsedMicroseconds);
    var swappedEval = registry.DecodeModbusRtuFrame(swappedTkResp, isRequest: false, clock.ElapsedMicroseconds, allowSwappedCrc: true);
    byte[] excFrame = WithCrc(0x02, 0x83, 0x02);
    var excEval = registry.DecodeModbusRtuFrame(excFrame, isRequest: false, clock.ElapsedMicroseconds);
    Assert(swappedEval.Quality.FrameValidity == MangTruyenThong.Models.Tracing.FrameValidityState.ValidSwappedCrc &&
           excEval.Quality.Interpretability == MangTruyenThong.Models.Tracing.InterpretabilityState.StructuralOnlyNoProfile,
        "T61b: Chấp nhận CRC đảo byte của TK4S khi bật profile opt-in và đánh dấu StructuralOnlyNoProfile cho khung Exception");
}

// ==================== GROUP 11: LatencyProfilerService & ContextWindowFilter (E1/E3) ====================
Console.WriteLine("\n--- Group 11: LatencyProfilerService & ContextWindowFilter (E1/E3) ---");
{
    var profiler = new MangTruyenThong.Services.Tracing.LatencyProfilerService();
    var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock();
    var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);
    var registry = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
    var ruleEngine = new MangTruyenThong.Services.Tracing.DiagnosticRuleEngine(registry);
    var traceSvc = new MangTruyenThong.Services.Tracing.TransactionTraceService(clock, coord, registry, ruleEngine, profiler);

    // T62: Tính đúng phân rã từng đoạn A->B, B->C, C->D, D->E, A->F, B->I cho PlcAutoD751; với ManualScada thì A->B và A->F = null
    clock.AdvanceMicroseconds(100_000); // A = 100.0 ms
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var txAuto);
    clock.AdvanceMicroseconds(3_200);   // B = 103.2 ms (A->B = 3.2 ms)
    coord.MarkTriggerSent(txAuto!.TransactionId);
    clock.AdvanceMicroseconds(18_500);  // C = 121.7 ms (B->C = 18.5 ms)
    coord.OnBarcodePacketObserved("8935001112223", 2, true, "38 39");
    clock.AdvanceMicroseconds(4_500);   // I = 126.2 ms (B->I = 23.0 ms)
    coord.OnImageFrameObserved(new byte[] { 0xFF, 0xD8, 0x01, 0xFF, 0xD9 }, "images/TXN-0001.jpg");
    clock.AdvanceMicroseconds(1_000);   // D = 127.2 ms (C->D = 5.5 ms)
    coord.MarkPlcWriteStarted(txAuto.TransactionId);
    clock.AdvanceMicroseconds(6_300);   // E = 133.5 ms (D->E = 6.3 ms)
    coord.MarkPlcWriteAcked(txAuto.TransactionId);
    clock.AdvanceMicroseconds(506_500); // F = 640.0 ms (A->F = 540.0 ms)
    coord.OnPlcD751Observed(false);

    var bdAuto = profiler.ComputeBreakdown(txAuto);
    Assert(bdAuto.SegmentAB_Ms.HasValue && Math.Abs(bdAuto.SegmentAB_Ms.Value - 3.2) < 0.01 &&
           bdAuto.SegmentBC_Ms.HasValue && Math.Abs(bdAuto.SegmentBC_Ms.Value - 18.5) < 0.01 &&
           bdAuto.SegmentCD_Ms.HasValue && Math.Abs(bdAuto.SegmentCD_Ms.Value - 5.5) < 0.01 &&
           bdAuto.SegmentDE_Ms.HasValue && Math.Abs(bdAuto.SegmentDE_Ms.Value - 6.3) < 0.01 &&
           bdAuto.SegmentAF_Ms.HasValue && Math.Abs(bdAuto.SegmentAF_Ms.Value - 540.0) < 0.01 &&
           bdAuto.SegmentBI_Ms.HasValue && Math.Abs(bdAuto.SegmentBI_Ms.Value - 23.0) < 0.01,
        "T62a: Phân rã chính xác A->B=3.2ms, B->C=18.5ms, C->D=5.5ms, D->E=6.3ms, A->F=540.0ms, B->I=23.0ms");

    clock.AdvanceMicroseconds(50_000);
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.ManualScada, 500, out var txMan);
    coord.MarkTriggerSent(txMan!.TransactionId);
    clock.AdvanceMicroseconds(19_000);
    coord.OnBarcodePacketObserved("MANUAL-128", 3, true);
    coord.MarkPlcWriteStarted(txMan.TransactionId);
    clock.AdvanceMicroseconds(5_000);
    coord.MarkPlcWriteAcked(txMan.TransactionId);
    coord.CompleteManualOrBenchmarkHold(txMan.TransactionId);

    var bdMan = profiler.ComputeBreakdown(txMan);
    Assert(!bdMan.SegmentAB_Ms.HasValue && !bdMan.SegmentAF_Ms.HasValue && bdMan.SegmentBC_Ms.HasValue,
        "T62b: Giao dịch ManualScada không bịa mốc A->B và A->F (đều bằng null)");

    // T63: Thống kê phân vị Median (P50), P95, Max và xuất CSV đúng cột Bảng 5.4
    var stats = profiler.ComputeSegmentStats(coord.Transactions);
    string summaryCsv = profiler.ExportSummaryCsv(stats);
    string samplesCsv = profiler.ExportSamplesCsv(coord.Transactions);
    Assert(stats.Count == 6 &&
           stats[1].SegmentCode == "B->C" && stats[1].SampleCount == 2 &&
           Math.Abs(stats[1].MedianMs - 18.75) < 0.05 &&
           summaryCsv.Contains("A->B") && summaryCsv.Contains("B->C") && summaryCsv.Contains("P95Ms") &&
           samplesCsv.Contains("TXN-0001") && samplesCsv.Contains("ConfiguredHoldTimeMs"),
        "T63: Tính đúng thống kê Median/P95/Max cho 6 đoạn và xuất CSV mẫu + tổng hợp");

    // T64: Lọc bản tin truyền thông bối cảnh theo cửa sổ [T_start - paddingMs, T_end + paddingMs]
    // txAuto có StartMonotonicUs = 100_000 (100ms), EndMonotonicUs = 640_000 (640ms). Với padding = 500ms -> [0, 1_140_000]
    traceSvc.RecordContextPacket("SNIFFER_RS485", "RS485_FRAME", 250_000, "02 03 02 06 CC", "VFD Output Freq = 17.40 Hz");
    traceSvc.RecordContextPacket("SNIFFER_RS422", "RS422_FRAME", 400_000, "02 30 30", "HMI Read D0");
    traceSvc.RecordContextPacket("SNIFFER_ETH", "ETH_PACKET", 5_000_000, "50 00", "Gói ngoài cửa sổ (5000ms)");

    var ctxEvents = traceSvc.GetContextEventsForTransaction(txAuto, paddingMs: 500);
    Assert(ctxEvents.Count == 2 &&
           ctxEvents.TrueForAll(e => e.CorrelationRole == "ContextWindow" &&
                                     e.Quality.CorrelationCertainty == MangTruyenThong.Models.Tracing.CorrelationCertaintyState.ContextTimeWindow),
        "T64: Cửa sổ bối cảnh ±500ms chỉ lọc đúng 2 bản tin RS-485/RS-422 trong khoảng thời gian và gắn nhãn ContextWindow");
}

// ==================== GROUP 12: SessionRecorderService & Offline SessionReplayService (E4) ====================
Console.WriteLine("\n--- Group 12: SessionRecorderService & Offline SessionReplayService (E4) ---");
{
    string tempBaseDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ScadaTraceTest_" + Guid.NewGuid().ToString("N"));
    try
    {
        var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_RECORD_01");
        var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);
        var registry = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
        var ruleEngine = new MangTruyenThong.Services.Tracing.DiagnosticRuleEngine(registry);
        var profiler = new MangTruyenThong.Services.Tracing.LatencyProfilerService();
        var traceSvc = new MangTruyenThong.Services.Tracing.TransactionTraceService(clock, coord, registry, ruleEngine, profiler);
        var recorder = new MangTruyenThong.Services.Tracing.SessionRecorderService(clock);

        string sessionDir = recorder.StartSession(tempBaseDir, new MangTruyenThong.Models.Tracing.SessionConfigInfo());
        traceSvc.EventRecorded += (_, ev) => recorder.EnqueueEvent(ev);

        // Thực hiện 1 giao dịch đầy đủ + 1 ảnh JPEG + 2 bản tin bối cảnh
        clock.AdvanceMicroseconds(50_000);
        coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx1);
        clock.AdvanceMicroseconds(2_800);
        coord.MarkTriggerSent(tx1!.TransactionId);
        clock.AdvanceMicroseconds(19_100);
        coord.OnBarcodePacketObserved("8935009998887", 2, true, "38 39 33");
        clock.AdvanceMicroseconds(4_200);
        byte[] sampleJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0xFF, 0xD9 };
        string savedImgRel = recorder.SaveTransactionImage(tx1.TransactionId, sampleJpeg);
        coord.OnImageFrameObserved(sampleJpeg, savedImgRel);
        clock.AdvanceMicroseconds(1_100);
        coord.MarkPlcWriteStarted(tx1.TransactionId);
        clock.AdvanceMicroseconds(5_400);
        coord.MarkPlcWriteAcked(tx1.TransactionId);

        // Bản tin bối cảnh RS-485 có kèm RawBytesHex và RmtDurations
        byte[] vfdResp = new byte[] { 0x02, 0x03, 0x02, 0x06, 0xCC, 0x3D, 0x89 };
        traceSvc.RecordContextPacket(
            "SNIFFER_RS485", "RS485_FRAME", clock.ElapsedMicroseconds,
            "02 03 02 06 CC 3D 89", "VFD Output Freq = 17.40 Hz",
            rawBytes: vfdResp, isModbusRequest: false,
            rmtDurations: new int[] { 104, 208, 104 }, rmtLevels: new byte[] { 0, 1, 0 });

        clock.AdvanceMicroseconds(505_000);
        coord.OnPlcD751Observed(false);

        var manifest = await recorder.StopAndFlushAsync(coord.Transactions.Count);
        string manifestPath = System.IO.Path.Combine(sessionDir, "manifest.json");
        string eventsPath = System.IO.Path.Combine(sessionDir, "events.jsonl");
        string imgPath = System.IO.Path.Combine(sessionDir, "images", "TXN-0001.jpg");

        // T65: Kiểm tra tạo đúng cấu trúc manifest.json + events.jsonl + images/TXN-0001.jpg
        Assert(System.IO.File.Exists(manifestPath) && System.IO.File.Exists(eventsPath) && System.IO.File.Exists(imgPath) &&
               manifest.EventsRecorded >= 7 && manifest.EventsDropped == 0 && manifest.TotalTransactions == 1,
            "T65: Ghi phiên thu tạo đầy đủ manifest.json, events.jsonl và images/TXN-0001.jpg");

        // T66: Phát lại phiên thu ngoại tuyến vào TransactionTraceService dùng SessionClock thật (giống WPF UI)
        var replayClock = new MangTruyenThong.Models.Tracing.SessionClock("SES_REPLAY");
        var replayCoord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(replayClock);
        var replayReg = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
        var replayRules = new MangTruyenThong.Services.Tracing.DiagnosticRuleEngine(replayReg);
        var replayProf = new MangTruyenThong.Services.Tracing.LatencyProfilerService();
        var replayTrace = new MangTruyenThong.Services.Tracing.TransactionTraceService(replayClock, replayCoord, replayReg, replayRules, replayProf);
        var replaySvc = new MangTruyenThong.Services.Tracing.SessionReplayService();

        var replayResult = await replaySvc.LoadAndReplayAsync(sessionDir, replayTrace);
        var replayedTx = replayCoord.Transactions.Count == 1 ? replayCoord.Transactions[0] : null;
        var replayedBd = replayedTx != null ? replayProf.ComputeBreakdown(replayedTx) : null;
        var replayedCtx = replayedTx != null ? replayTrace.GetContextEventsForTransaction(replayedTx, 500) : null;

        Assert(replayTrace.IsReplayMode && replayResult.Success &&
               replayedTx != null && replayedTx.BarcodeText == "8935009998887" &&
               replayedBd != null && replayedBd.SegmentBC_Ms.HasValue && Math.Abs(replayedBd.SegmentBC_Ms.Value - 19.10) < 0.05 &&
               replayedCtx != null && replayedCtx.Count == 1 && replayedCtx[0].RmtDurations is { Length: 3 },
            "T66: Replay ngoại tuyến với SessionClock thật tái dựng khớp 100% giao dịch, mốc độ trễ B->C=19.10ms, bản tin bối cảnh và mảng xung RMT");

        // T67: Chống lỗi khi events.jsonl có dòng JSON hỏng và tham chiếu ảnh bị thiếu
        await System.IO.File.AppendAllLinesAsync(eventsPath, new[]
        {
            "{ CORRUPTED_JSON_LINE_WITHOUT_CLOSING_BRACE ",
            "{\"SessionId\":\"SES_RECORD_01\",\"EventId\":999,\"Source\":\"CAMERA_IMAGE\",\"EventType\":\"CAM_IMAGE_RX\",\"CorrelationRole\":\"Unassigned\",\"MonotonicUs\":999000,\"ImageRelativePath\":\"images/MISSING_FILE.jpg\",\"Summary\":\"Missing image file test\"}"
        });

        var replayClock2 = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_REPLAY_2");
        var replayCoord2 = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(replayClock2);
        var replayReg2 = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
        var replayRules2 = new MangTruyenThong.Services.Tracing.DiagnosticRuleEngine(replayReg2);
        var replayProf2 = new MangTruyenThong.Services.Tracing.LatencyProfilerService();
        var replayTrace2 = new MangTruyenThong.Services.Tracing.TransactionTraceService(replayClock2, replayCoord2, replayReg2, replayRules2, replayProf2);

        var replayResult2 = await replaySvc.LoadAndReplayAsync(sessionDir, replayTrace2);
        Assert(replayResult2.Success && replayResult2.CorruptedLinesSkipped == 1 && replayResult2.MissingImageFilesCount == 1 &&
               replayCoord2.Transactions.Count == 1,
            "T67: Replay chịu lỗi dòng JSON hỏng (CorruptedLinesSkipped=1) và thiếu file ảnh (MissingImageFilesCount=1) mà không crash");
    }
    finally
    {
        try { if (System.IO.Directory.Exists(tempBaseDir)) System.IO.Directory.Delete(tempBaseDir, true); } catch { }
    }
}

// ==================== GROUP 7: P1–P4 Counterfactual & Safety Tests (T68–T75) ====================
Console.WriteLine("\n--- Group 7: P1-P4 Counterfactual & Safety Tests ---");

// T68 (P2): Timeout sets NeedsResync=true and stays locked past 500ms until explicit ConfirmResync()
{
    var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_T68");
    var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);
    coord.BarcodeTimeoutMs = 500;
    bool ok1 = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var tx);
    Assert(ok1 && tx != null, "T68a: Bắt đầu giao dịch trước timeout");
    coord.MarkTriggerSent(tx!.TransactionId);
    clock.AdvanceMicroseconds(550_000);
    coord.CheckTimeouts();

    bool lockedAt550 = coord.NeedsResync && !coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out _);
    clock.AdvanceMicroseconds(600_000); // > 500ms LateResultGuardWindowMs
    coord.CheckTimeouts();
    bool stillLockedAfter600 = coord.NeedsResync && !coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out _);

    bool resynced = coord.ConfirmResync("Operator verified camera idle");
    bool okAfter = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out var txAfter);
    Assert(lockedAt550 && stillLockedAfter600 && resynced && !coord.NeedsResync && okAfter && txAfter != null,
        "T68b: Sau timeout, NeedsResync KHÔNG tự xóa sau 500ms; chỉ mở khóa khi gọi ConfirmResync()");
}

// T69 (P2): IsImageWindowOpen rejects image timestamped BEFORE MilestoneB_Us (no -200ms negative window)
{
    var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_T69");
    var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);
    clock.AdvanceMicroseconds(1_000_000);
    coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.ManualScada, 500, out var tx);
    clock.AdvanceMicroseconds(50_000);
    coord.MarkTriggerSent(tx!.TransactionId);
    long preTriggerUs = tx.MilestoneB_Us!.Value - 50_000; // 50ms before Trigger 'T'
    long postTriggerUs = tx.MilestoneB_Us!.Value + 50_000; // 50ms after Trigger 'T'
    Assert(!coord.IsImageWindowOpen(tx, preTriggerUs) && coord.IsImageWindowOpen(tx, postTriggerUs),
        "T69: IsImageWindowOpen từ chối ảnh có timestamp trước mốc B (không còn cửa sổ âm -200ms)");
}

// T70 (P1): Benchmark session exclusivity blocks PlcAutoD751 & ManualScada, and MilestoneB_Us cannot be overwritten
{
    var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_T70");
    var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);
    bool benchStarted = coord.BeginBenchmarkSession();
    bool autoBlocked = !coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751, 500, out _);
    bool benchStartedTx = coord.TryBeginTransaction(MangTruyenThong.Models.Tracing.TransactionOrigin.Benchmark, 500, out var benchTx);
    long firstB = 0;
    if (benchTx != null)
    {
        clock.AdvanceMicroseconds(1_000);
        coord.MarkTriggerSent(benchTx.TransactionId);
        firstB = benchTx.MilestoneB_Us ?? 0;
        clock.AdvanceMicroseconds(25_000);
        coord.MarkTriggerSent(benchTx.TransactionId);
    }
    coord.EndBenchmarkSession();
    Assert(benchStarted && autoBlocked && benchStartedTx && benchTx != null && firstB > 0 && benchTx.MilestoneB_Us == firstB,
        "T70: Benchmark khóa quyền camera khỏi Auto/Manual và không ghi đè MilestoneB_Us");
}

// T71 (P3): Strict Modbus CRC rejects swapped CRC by default; only accepts when allowSwappedCrc=true with explicit note
{
    var reg = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
    byte[] payload = { 0x01, 0x03, 0x02, 0x00, 0x64 };
    byte[] stdCrc = MangTruyenThong.Utils.Crc16Utility.ComputeCrcBytes(payload);
    byte[] swappedFrame = { 0x01, 0x03, 0x02, 0x00, 0x64, stdCrc[1], stdCrc[0] }; // High-Low swapped (TK4S)

    var strictEval = reg.DecodeModbusRtuFrame(swappedFrame, isRequest: false, nowMonotonicUs: 100_000);
    var optInEval = reg.DecodeModbusRtuFrame(swappedFrame, isRequest: false, nowMonotonicUs: 200_000, allowSwappedCrc: true);
    Assert(strictEval.Quality.FrameValidity == MangTruyenThong.Models.Tracing.FrameValidityState.CrcError &&
           optInEval.Quality.FrameValidity == MangTruyenThong.Models.Tracing.FrameValidityState.ValidSwappedCrc,
        "T71: CRC đảo byte bị từ chối mặc định (CrcError) và chỉ gắn nhãn ValidSwappedCrc khi bật profile opt-in");
}

// T72 (P3): Segmented stats by TransactionOrigin and separate Timeout / NG / MissingImage counts
{
    var prof = new MangTruyenThong.Services.Tracing.LatencyProfilerService();
    var txAutoOk = new MangTruyenThong.Models.Tracing.ScanTransaction
    {
        TransactionId = "TX_A1", Origin = MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751,
        State = MangTruyenThong.Models.Tracing.ScanTransactionState.CompletedPlcCleared,
        BarcodeType = 2, IsOk = true, ImageStatus = MangTruyenThong.Models.Tracing.ImageMatchStatus.MatchedInTransactionWindow,
        MilestoneA_Us = 1000, MilestoneB_Us = 2000, MilestoneC_Us = 12000, MilestoneD_Us = 13000, MilestoneE_Us = 16000, MilestoneF_Us = 30000
    };
    var txAutoNg = new MangTruyenThong.Models.Tracing.ScanTransaction
    {
        TransactionId = "TX_A2", Origin = MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751,
        State = MangTruyenThong.Models.Tracing.ScanTransactionState.CompletedPlcCleared,
        BarcodeType = 1, IsOk = false, ImageStatus = MangTruyenThong.Models.Tracing.ImageMatchStatus.MissingImageTimeout
    };
    var txAutoTo = new MangTruyenThong.Models.Tracing.ScanTransaction
    {
        TransactionId = "TX_A3", Origin = MangTruyenThong.Models.Tracing.TransactionOrigin.PlcAutoD751,
        State = MangTruyenThong.Models.Tracing.ScanTransactionState.TimedOut,
        BarcodeType = 1, BarcodeText = "TIMEOUT", IsOk = false, ImageStatus = MangTruyenThong.Models.Tracing.ImageMatchStatus.MissingImageTimeout
    };
    var txBench = new MangTruyenThong.Models.Tracing.ScanTransaction
    {
        TransactionId = "TX_B1", Origin = MangTruyenThong.Models.Tracing.TransactionOrigin.Benchmark,
        State = MangTruyenThong.Models.Tracing.ScanTransactionState.BarcodeReceived,
        BarcodeType = 2, IsOk = true, ImageStatus = MangTruyenThong.Models.Tracing.ImageMatchStatus.MatchedInTransactionWindow
    };
    var summary = prof.ComputeOriginSummary(new[] { txAutoOk, txAutoNg, txAutoTo, txBench });
    Assert(summary.AutoCount == 3 && summary.ManualCount == 0 && summary.BenchmarkCount == 1 &&
           summary.TimeoutCount == 1 && summary.NgCount == 1 && summary.MissingImageCount == 2,
        "T72: Tách riêng thống kê Auto/Manual/Benchmark và tách riêng TimeoutCount, NgCount, MissingImageCount");
}

// T73 (P1): D751 held=1 across hard timeout requires D751=0 before re-arming trigger
{
    var gate = new MangTruyenThong.Services.PlcD751TriggerGate();
    bool fire1 = gate.ShouldTriggerOnPoll(d751Requested: true, hasActiveSession: false);
    gate.NotifyTimedOutWhileHeld();
    bool fire2WhileStillHeld = gate.ShouldTriggerOnPoll(d751Requested: true, hasActiveSession: false);
    gate.ShouldTriggerOnPoll(d751Requested: false, hasActiveSession: false); // D751=0 observed
    bool fire3AfterRearm = gate.ShouldTriggerOnPoll(d751Requested: true, hasActiveSession: false);
    Assert(fire1 && !fire2WhileStillHeld && fire3AfterRearm,
        "T73: Giữ D751=1 qua hard timeout không tự trigger lại; chỉ trigger lại sau khi thấy D751=0");
}

// T74 (P4): SessionRecorderService surfaces write errors & Replay flags missing manifest.json
{
    string tempBase = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ScadaP4Test_" + Guid.NewGuid().ToString("N")[..8]);
    System.IO.Directory.CreateDirectory(tempBase);
    try
    {
        var clockRec = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_ERR");
        var rec = new MangTruyenThong.Services.Tracing.SessionRecorderService(clockRec);
        string dir = rec.StartSession(tempBase, new MangTruyenThong.Models.Tracing.SessionConfigInfo());
        // Lock events.jsonl with an exclusive FileStream to simulate I/O write failure
        string eventsPath = System.IO.Path.Combine(dir, "events.jsonl");
        using (var locker = new System.IO.FileStream(eventsPath, System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
        {
            rec.EnqueueEvent(new MangTruyenThong.Models.Tracing.UnifiedObservedEvent
            {
                SessionId = "SES_ERR", Source = "PLC_SLMP", EventType = "TEST_ERR", Summary = "Should fail write"
            });
            await rec.StopAndFlushAsync(0);
        }
        bool errorSurfaced = rec.WriteErrorCount > 0 && rec.HasWriteError;

        // Replay folder without manifest.json
        string noManifestDir = System.IO.Path.Combine(tempBase, "NoManifest");
        System.IO.Directory.CreateDirectory(noManifestDir);
        await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(noManifestDir, "events.jsonl"),
            "{\"SessionId\":\"SES_NM\",\"EventId\":1,\"Source\":\"PLC_SLMP\",\"EventType\":\"PLC_D751_RISE\",\"MonotonicUs\":1000,\"Summary\":\"test\"}\n");
        var replaySvc = new MangTruyenThong.Services.Tracing.SessionReplayService();
        var clock = new MangTruyenThong.Models.Tracing.FakeSessionClock("SES_NM");
        var coord = new MangTruyenThong.Services.Tracing.CameraTransactionCoordinator(clock);
        var reg = new MangTruyenThong.Services.Tracing.SemanticTagRegistry();
        var trace = new MangTruyenThong.Services.Tracing.TransactionTraceService(clock, coord, reg, new MangTruyenThong.Services.Tracing.DiagnosticRuleEngine(reg), new MangTruyenThong.Services.Tracing.LatencyProfilerService());
        var res = await replaySvc.LoadAndReplayAsync(noManifestDir, trace);
        Assert(errorSurfaced && res.Success && res.HasMissingManifestWarning,
            "T74: SessionRecorderService báo lỗi ghi file (WriteErrorCount>0) và Replay cảnh báo thiếu manifest.json");
    }
    finally
    {
        try { if (System.IO.Directory.Exists(tempBase)) System.IO.Directory.Delete(tempBase, true); } catch { }
    }
}

// ==================== GROUP 13: Gateway G7 (GWCF V2, Diagnostics 0x30-0x4D, Modbus TCP Probe & E2 Cache Age) ====================
Console.WriteLine("\n--- Group 13: Gateway G7 Codec V2, Diagnostics, Modbus Probe & E2 Bridge ---");

// T75: GWCF V2 encode/decode & exact Section 12 byte layout (Adaptive/2/250/12000)
{
    var docV2 = MangTruyenThong.Models.GwConfigurationDocument.CreateSaBanDefault();
    docV2.FormatVersion = 2;
    docV2.RuntimePolicy = new MangTruyenThong.Models.GwRuntimePolicy
    {
        PollingMode = MangTruyenThong.Models.GwPollingMode.Adaptive,
        MaxConsecutiveWrites = 2,
        MaxReadWaitMs = 250,
        TcpIdleTimeoutMs = 12000
    };
    docV2.Polls[0].PolicyFlags = MangTruyenThong.Models.GwPollPolicyFlags.NoBatch | MangTruyenThong.Models.GwPollPolicyFlags.InitOnly;

    byte[] imgV2 = MangTruyenThong.Services.GatewayConfigCodec.Encode(docV2);
    // Kiểm tra exact Section 12 bytes ở cuối image: 0C 01 08 00 | 02 02 FA 00 E0 2E 00 00
    byte[] expectedTail = new byte[] { 0x0C, 0x01, 0x08, 0x00, 0x02, 0x02, 0xFA, 0x00, 0xE0, 0x2E, 0x00, 0x00 };
    bool tailMatch = imgV2.Length > expectedTail.Length && imgV2.AsSpan(imgV2.Length - expectedTail.Length).SequenceEqual(expectedTail);
    var decV2 = MangTruyenThong.Services.GatewayConfigCodec.Decode(imgV2);
    Assert(tailMatch && decV2.FormatVersion == 2 && decV2.RuntimePolicy != null &&
           decV2.RuntimePolicy.MaxReadWaitMs == 250 && decV2.RuntimePolicy.TcpIdleTimeoutMs == 12000 &&
           decV2.Polls[0].PolicyFlags == (MangTruyenThong.Models.GwPollPolicyFlags.NoBatch | MangTruyenThong.Models.GwPollPolicyFlags.InitOnly),
        "T75a: GWCF V2 encode/decode khớp layout 12 section & policy_flags");

    docV2.Endpoints[0].TcpMaxClients = 8;
    var valErrors = MangTruyenThong.Services.GatewayConfigCodec.ValidateDocument(docV2);
    Assert(valErrors.Count > 0, "T75b: ValidateDocument phát hiện TcpMaxClients=8 vượt giới hạn runtime 1–4");
}

// T76: ValidateDocument + Multi-Area GwConfigurationDocument consistency
{
    var multiDoc = MangTruyenThong.Models.GwConfigurationDocument.CreateSaBanDefault();
    multiDoc.Areas.Add(new MangTruyenThong.Models.GwMemoryArea
    {
        AreaId = 3, MemoryId = 1, Type = MangTruyenThong.Models.GwAreaType.InputRegister, LogicalStart = 0, Count = 4
    });
    multiDoc.AddressMaps.Add(new MangTruyenThong.Models.GwProtocolAddressMap
    {
        MapId = 3, MemoryId = 1, AreaId = 3, AreaType = MangTruyenThong.Models.GwAreaType.InputRegister,
        ProtocolStart = 100, LogicalStart = 0, Count = 4, AccessFlags = MangTruyenThong.Models.GwAccessFlags.Read
    });
    byte[] multiImg = MangTruyenThong.Services.GatewayConfigCodec.Encode(multiDoc);
    var decMulti = MangTruyenThong.Services.GatewayConfigCodec.Decode(multiImg);
    var errsOk = MangTruyenThong.Services.GatewayConfigCodec.ValidateDocument(decMulti);
    Assert(errsOk.Count == 0 && decMulti.Areas.Count == 3 && decMulti.Areas[2].Type == MangTruyenThong.Models.GwAreaType.InputRegister,
        "T76: GWCF hỗ trợ nhiều MemoryArea (HoldingRegister + InputRegister) và qua ValidateDocument");
}

// T77: GWCP frame demuxing between unsolicited 0x70 WATCH_DATA and response frames
{
    byte[] watchPayload = new byte[11];
    watchPayload[0] = 0x05; watchPayload[1] = 0x00; // id=5
    watchPayload[2] = 0x00; // Good
    watchPayload[3] = 0xD2; watchPayload[4] = 0x04; // raw=1234
    byte[] watchFrame = MangTruyenThong.Services.GwcpFrameCodec.BuildFrame(0x70, 0, watchPayload);
    byte[] pingResp = MangTruyenThong.Services.GwcpFrameCodec.BuildFrame(0x81, 42, new byte[] { 0x00 });

    var stream = new System.Collections.Generic.List<byte>(watchFrame);
    stream.AddRange(pingResp);

    bool ok1 = MangTruyenThong.Services.GwcpFrameCodec.TryExtractFrame(stream, out byte c1, out ushort s1, out byte[] p1);
    bool ok2 = MangTruyenThong.Services.GwcpFrameCodec.TryExtractFrame(stream, out byte c2, out ushort s2, out byte[] p2);
    Assert(ok1 && c1 == 0x70 && s1 == 0 && p1.Length == 11 &&
           ok2 && c2 == 0x81 && s2 == 42 && p2.Length == 1 && p2[0] == 0x00,
        "T77: TryExtractFrame tách riêng 0x70 WATCH_DATA (seq=0) và response 0x81 (seq=42)");
}

// T78: Gateway binary diagnostic parsers (0x45, 0x41, 0x37 Group 1..7, quality=2 cache age, 0x4D)
{
    byte[] bootBytes = new byte[] { 1, 0x07, 0x00, 0x00, 0x00, 0xE8, 0x03, 0x00, 0x00, 1, 3, 1 };
    var boot = MangTruyenThong.Models.GatewayDiagnosticsCodec.ParseBootInfo(bootBytes);

    byte[] hwBytes = new byte[111];
    hwBytes[0] = 1; hwBytes[5] = 0x04; hwBytes[7] = 0x01; // W5500 ver=4, PHY link up
    hwBytes[19] = 192; hwBytes[20] = 168; hwBytes[21] = 3; hwBytes[22] = 80;
    hwBytes[31 + 2] = 0x14; hwBytes[31 + 4] = 0xF6; hwBytes[31 + 5] = 0x01; // Socket 0 LISTEN port 502
    var hw = MangTruyenThong.Models.GatewayDiagnosticsCodec.ParseEthHardware(hwBytes);

    var reportDict = new System.Collections.Generic.Dictionary<byte, System.Collections.Generic.List<MangTruyenThong.Models.GwReportRecord>>
    {
        [1] = new()
        {
            new(0, 1, 1, 0, 1), new(0, 2, 1, 0, 5000), new(0, 3, 1, 0, 40), new(0, 4, 1, 0, 12000), new(0, 5, 1, 0, 2),
            new(1, 1, 1, 0, 100), new(1, 2, 1, 0, 30), new(1, 16, 1, 0, 45), // item 1 valid age=45ms
            new(2, 1, 1, 0, 200), new(2, 2, 1, 0, 0), new(2, 16, 1, 2, 0)   // item 2 quality=2 -> CacheAgeMs=null
        },
        [4] = new() { new(0, 1, 1, 0, 2), new(0, 2, 1, 0, 8), new(0, 3, 1, 0, 42) },
        [6] = new() { new(0, 1, 1, 0, 1), new(0, 3, 1, 0, 4), new(0, 19, 1, 0, 4), new(0, 20, 1, 0, 140000), new(0, 21, 1, 0, 31000), new(0, 22, 1, 0, 39000) },
        [7] = new() { new(0, 1, 1, 0, 3), new(0, 2, 1, 0, 0) }
    };
    var snap = MangTruyenThong.Models.GatewayDiagnosticsCodec.BuildReportSnapshot(reportDict);

    Assert(boot.BootId == 7 && boot.BootState == MangTruyenThong.Models.GwBootState.Running && boot.EthReady &&
           hw.IsVersionValid && hw.IsLinkUp && hw.IpString == "192.168.3.80" && hw.Sockets[0].Port == 502 &&
           snap.PollingItems.Count == 2 && snap.PollingItems[0].CacheAgeMs == 45 && !snap.PollingItems[1].CacheAgeMs.HasValue &&
           snap.AdaptiveCap == 8 && snap.AdaptiveLoadPct == 42 && Math.Abs(snap.WtTotalUs.Avg - 35000.0) < 0.1 && snap.StaleCacheCount == 3,
        "T78: Giải mã chuẩn 0x45, 0x41 (111B), Group 1..7 (quality=2 => N/A), Adaptive & Write-Through µs");
}

// T79: ModbusTcpProbeService FC03 read & Exception 0x04 against mock Modbus TCP server
{
    using var mbListener = new TcpListener(IPAddress.Loopback, 0);
    mbListener.Start();
    int mbPort = ((IPEndPoint)mbListener.LocalEndpoint).Port;
    var serverTask = Task.Run(async () =>
    {
        for (int s = 0; s < 2; s++)
        {
            using var client = await mbListener.AcceptTcpClientAsync();
            using var st = client.GetStream();
            byte[] buf = new byte[64];
            int n = await st.ReadAsync(buf, 0, buf.Length);
            if (n < 12) continue;
            byte unit = buf[6];
            byte fc = buf[7];
            ushort addr = (ushort)((buf[8] << 8) | buf[9]);
            if (addr == 999)
            {
                // Exception 0x04 (Cache Not Fresh)
                byte[] ex = new byte[] { buf[0], buf[1], 0, 0, 0, 3, unit, (byte)(fc | 0x80), 0x04 };
                await st.WriteAsync(ex, 0, ex.Length);
            }
            else
            {
                byte[] ok = new byte[] { buf[0], buf[1], 0, 0, 0, 7, unit, fc, 4, 0x00, 0xEA, 0x01, 0xF4 };
                await st.WriteAsync(ok, 0, ok.Length);
            }
        }
    });

    var probe = new MangTruyenThong.Services.ModbusTcpProbeService();
    var okSample = await probe.ExecuteOnceAsync("127.0.0.1", mbPort, 1, 0x03, 0, 2);
    var exSample = await probe.ExecuteOnceAsync("127.0.0.1", mbPort, 1, 0x03, 999, 1);
    await serverTask;
    mbListener.Stop();

    Assert(okSample.Success && okSample.Registers.Length == 2 && okSample.Registers[0] == 234 && okSample.Registers[1] == 500 &&
           !exSample.Success && exSample.ExceptionCode == 0x04,
        "T79: ModbusTcpProbeService đọc đúng FC03 Big-Endian và bắt Exception 0x04 Cache Not Fresh");
}

// T80: E2 DataQualityBadge preserves GatewayCachedUnknownAge and formats GWCP live cache age when measured
{
    var badgeUnknown = new MangTruyenThong.Models.Tracing.DataQualityBadge
    {
        Freshness = MangTruyenThong.Models.Tracing.FreshnessState.GatewayCachedUnknownAge
    };
    var badgeMeasured = new MangTruyenThong.Models.Tracing.DataQualityBadge
    {
        Freshness = MangTruyenThong.Models.Tracing.FreshnessState.GatewayCachedUnknownAge,
        ObservedGatewayCacheAgeMs = 85,
        GatewayCacheFresh = true
    };
    Assert(badgeUnknown.SummaryText.Contains("GatewayCachedUnknownAge") &&
           badgeMeasured.SummaryText.Contains("85 ms") && badgeMeasured.SummaryText.Contains("GWCP Live"),
        "T80: E2 DataQualityBadge giữ tương thích GatewayCachedUnknownAge và nâng cấp tuổi cache thực từ GWCP");
}

// T81: GatewayConfigJsonStore saves & loads human-readable JSON and builds valid GWCF V2 document
{
    string tmpJson = Path.Combine(Path.GetTempPath(), $"gw_json_test_{Guid.NewGuid():N}.json");
    try
    {
        var profile = MangTruyenThong.Services.GatewayConfigJsonStore.FromDocument(
            MangTruyenThong.Models.GwConfigurationDocument.CreateSaBanDefault(), "COM7", 57600);
        profile.Rs485Parity = "Even";
        profile.Rs485StopBits = 2;
        profile.TcpIdleTimeoutMs = 60000;
        profile.PollingMode = MangTruyenThong.Models.GwPollingMode.Contiguous;
        profile.Polls[0].InitOnly = true;

        MangTruyenThong.Services.GatewayConfigJsonStore.Save(tmpJson, profile);
        var loaded = MangTruyenThong.Services.GatewayConfigJsonStore.LoadOrCreateDefault(tmpJson, out bool loadedFromFile, out string? err);
        var doc = MangTruyenThong.Services.GatewayConfigJsonStore.ToDocument(loaded);
        var errs = MangTruyenThong.Services.GatewayConfigCodec.ValidateDocument(doc);
        var bytes = MangTruyenThong.Services.GatewayConfigCodec.Encode(doc);
        var decoded = MangTruyenThong.Services.GatewayConfigCodec.Decode(bytes);

        var rs = decoded.Ports.First(p => p.Type == MangTruyenThong.Models.GwPortType.Rs485);
        Assert(loadedFromFile && err == null && errs.Count == 0 &&
               rs.Parity == 1 && rs.StopBits == 2 &&
               decoded.RuntimePolicy?.TcpIdleTimeoutMs == 60000 &&
               decoded.RuntimePolicy?.PollingMode == MangTruyenThong.Models.GwPollingMode.Contiguous &&
               (decoded.Polls[0].PolicyFlags & MangTruyenThong.Models.GwPollPolicyFlags.InitOnly) != 0,
            "T81: GatewayConfigJsonStore lưu/đọc JSON Parity/StopBits/IdleTimeout/InitOnly và encode GWCF hợp lệ");
    }
    finally
    {
        if (File.Exists(tmpJson)) File.Delete(tmpJson);
    }
}

// T82: Standard VFD007EL21A SaBan profile + disabled-route exclusion + G7.3 overlap validation
{
    var std = MangTruyenThong.Models.GwConfigurationDocument.CreateStandardVfdSaBan();
    var stdErrs = MangTruyenThong.Services.GatewayConfigCodec.ValidateDocument(std);
    byte[] stdBytes = MangTruyenThong.Services.GatewayConfigCodec.Encode(std);
    var stdDec = MangTruyenThong.Services.GatewayConfigCodec.Decode(stdBytes);

    // Kiểm tra Route disable không sinh GatewayRoute trỏ vào slave tắt
    var jsonProf = MangTruyenThong.Services.GatewayConfigJsonStore.FromDocument(std);
    jsonProf.Routes[0].Enabled = false;
    var filteredDoc = MangTruyenThong.Services.GatewayConfigJsonStore.ToDocument(jsonProf);
    var filteredErrs = MangTruyenThong.Services.GatewayConfigCodec.ValidateDocument(filteredDoc);

    int decodedMaps = stdDec.AddressMaps.Count;
    int decodedPolls = stdDec.Polls.Count;
    ushort vfdAreaWords = stdDec.Areas.First(a => a.MemoryId == 2).Count;

    // Kiểm tra phát hiện chồng lấn Poll khi có InitOnly/NoBatch
    stdDec.Polls.Add(new MangTruyenThong.Models.GwPollingItem
    {
        ItemId = 99, RtuMasterDeviceId = 2, RtuSlaveEntryId = 2, FunctionCode = 0x03,
        MemoryAreaId = 1, DeviceStart = 0x0109, LogicalStart = 3, Count = 1, PeriodMs = 200,
        Enabled = 1, PolicyFlags = MangTruyenThong.Models.GwPollPolicyFlags.None
    });
    var overlapErrs = MangTruyenThong.Services.GatewayConfigCodec.ValidateDocument(stdDec);

    Assert(stdErrs.Count == 0 && stdDec.FormatVersion == 2 &&
           decodedMaps == 8 && decodedPolls == 6 && vfdAreaWords == 13 &&
           stdDec.Ports.First(p => p.Type == MangTruyenThong.Models.GwPortType.Rs485).Parity == 1 &&
           filteredDoc.Routes.Count == 1 && filteredErrs.Count == 0 &&
           overlapErrs.Any(e => e.Contains("chồng lấn")),
        "T82: Cấu hình chuẩn VFD007EL21A (13W + 1 Cyclic + 5 InitOnly/NoBatch, 8E1), lọc Route tắt & kiểm tra chồng lấn G7.3");
}

// T83: ParseWatchRead (0x36) & ResolveVirtualMemorySlots (0x2100..0x2104 -> Mem=2, Area=1, LogAddr=5..9)
{
    var std = MangTruyenThong.Models.GwConfigurationDocument.CreateStandardVfdSaBan();
    var slots = MangTruyenThong.Models.GatewayDiagnosticsCodec.ResolveVirtualMemorySlots(std, 2, 0x03, 0x2100, 5);

    byte[] rawWatch = new byte[11];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(rawWatch.AsSpan(0, 2), 0x7F00);
    rawWatch[2] = 0; // Good
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(rawWatch.AsSpan(3, 4), 5000u);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(rawWatch.AsSpan(7, 4), 123456u);
    var parsed = MangTruyenThong.Models.GatewayDiagnosticsCodec.ParseWatchRead(rawWatch);

    Assert(slots.Count == 5 &&
           slots.All(s => s.MemoryId == 2 && s.AreaId == 1 && !s.IsBit) &&
           slots.Select(s => s.LogicalAddress).SequenceEqual(new ushort[] { 5, 6, 7, 8, 9 }) &&
           parsed.Id == 0x7F00 && parsed.Quality == 0 && parsed.RawValue == 5000u && parsed.TimestampMs == 123456u,
        "T83: Giải mã GET_WATCH (0x36) & ánh xạ địa chỉ ảo Slave 2 (0x2100..0x2104 -> Mem=2, Area=1, LogAddr=5..9)");
}

// T84: ModbusTcpPayloadDecoder (:502) Request/Response pairing & ModbusDeviceRegistry decoding
{
    var sniffer = new MangTruyenThong.Services.ModbusTcpPayloadDecoder();
    var t0 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    // 1) Delta VFD (Unit 2) FC03 Req: Trans #172, 0x2100..0x2104 (Qty=5)
    byte[] vfdReq = new byte[] { 0x00, 0xAC, 0x00, 0x00, 0x00, 0x06, 0x02, 0x03, 0x21, 0x00, 0x00, 0x05 };
    bool okReq = sniffer.TryAnalyze(vfdReq, true, out string reqSum, out string reqDet, t0);

    // 2) Delta VFD (Unit 2) FC03 Resp: Trans #172, 10 bytes: ERR=0, STA=0x0500, F=800 (8.00 Hz), H=800 (8.00 Hz), A=18 (1.8 A)
    byte[] vfdResp = new byte[]
    {
        0x00, 0xAC, 0x00, 0x00, 0x00, 0x0D, 0x02, 0x03, 0x0A,
        0x00, 0x00, 0x05, 0x00, 0x03, 0x20, 0x03, 0x20, 0x00, 0x12
    };
    bool okResp = sniffer.TryAnalyze(vfdResp, false, out string respSum, out string respDet, t0.AddMilliseconds(25));

    // 3) Unmatched FC03 Resp (Trans #999): phải không đoán địa chỉ
    byte[] orphanResp = new byte[] { 0x03, 0xE7, 0x00, 0x00, 0x00, 0x05, 0x02, 0x03, 0x02, 0x03, 0x20 };
    bool okOrphan = sniffer.TryAnalyze(orphanResp, false, out string orphanSum, out _, t0.AddMilliseconds(30));

    // 4) Delta VFD FC06 Write Single Reg @ 0x2000 = 1 (Stop)
    byte[] cmdReq = new byte[] { 0x00, 0xA9, 0x00, 0x00, 0x00, 0x06, 0x02, 0x06, 0x20, 0x00, 0x00, 0x01 };
    bool okCmd = sniffer.TryAnalyze(cmdReq, true, out string cmdSum, out _, t0.AddMilliseconds(40));

    // 5) Autonics TK4S (Unit 1) FC04 Read PV @ 0x03E8 -> Resp 0x001E (30 -> 30.0 °C theo ModbusDeviceProfile)
    byte[] tkReq = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x04, 0x03, 0xE8, 0x00, 0x01 };
    byte[] tkResp = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x05, 0x01, 0x04, 0x02, 0x00, 0x1E };
    bool okTkReq = sniffer.TryAnalyze(tkReq, true, out _, out _, t0.AddMilliseconds(50));
    bool okTkResp = sniffer.TryAnalyze(tkResp, false, out string tkSum, out _, t0.AddMilliseconds(70));

    Assert(okReq && reqSum.Contains("Delta VFD") && reqSum.Contains("0x2100..0x2104 (ERR, STA, F, H, A)") && reqDet.Contains("0x2103") &&
           okResp && respSum.Contains("F=8.00 Hz") && respSum.Contains("H=8.00 Hz") && respSum.Contains("A=1.8 A") && respDet.Contains("0x2104") &&
           okOrphan && orphanSum.Contains("chưa có Req khớp") &&
           okCmd && cmdSum.Contains("0x2000 (CMD)") && cmdSum.Contains("Stop") &&
           okTkReq && okTkResp && tkSum.Contains("TK4S") && tkSum.Contains("PV=30.0 °C"),
        "T84: ModbusTcpPayloadDecoder ghép cặp Req/Resp Modbus TCP (:502) & giải mã thanh ghi Delta VFD + TK4S theo manual");
}

// T85: PulseBitTimeEstimator giữ tốc độ 57600 bps trên khung thưa xung và nhận diện chính xác cụm 57600 bps
{
    var sparseWithGlitch = new List<int> { 10, 156, 35, 17, 156, 35 }; // Chỉ 1 xung 17µs + 1 gai 10µs -> phải giữ preferred 57600
    float bitSparse = MangTruyenThong.Services.PulseBitTimeEstimator.CalculateBitTime(sparseWithGlitch, 57600, out int baudSparse);

    var dense57k = new List<int> { 17, 18, 17, 17, 35, 52, 18 };
    float bitDense = MangTruyenThong.Services.PulseBitTimeEstimator.CalculateBitTime(dense57k, 115200, out int baudDense);

    Assert(baudSparse == 57600 && Math.Abs(bitSparse - 17.3611f) < 0.05f &&
           baudDense == 57600 && bitDense >= 16.5f && bitDense <= 18.5f,
        "T85: PulseBitTimeEstimator giữ 57600 bps khi thưa xung/có gai hẹp và nhận đúng cụm 57600 dù preferred=115200");
}

// ==================== Summary ====================
Console.WriteLine($"\n=== Results: {passed} PASS, {failed} FAIL, {passed + failed} total ===");
return failed == 0 ? 0 : 1;

// ==================== Helper types (sau top-level statements) ====================

static async Task<MockSlmpServer> StartMockServerAsync(ushort readValue = 1)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;

    var server = new MockSlmpServer(listener, readValue);
    _ = Task.Run(() => server.RunAsync());
    await Task.Delay(100);
    return server;
}

/// <summary>
/// Mock SLMP 3E binary server — phản hồi LITTLE-ENDIAN chuẩn pymc:
///   Read word : D0 00 | 00 | FF | FF 03 | 00 | dataLen(LE) | 00 00 | data(LE)
///   Read bit  : D0 00 | 00 | FF | FF 03 | 00 | 03 00 | 00 00 | bitdata(điểm đầu=bit4)
///   Write     : D0 00 | 00 | FF | FF 03 | 00 | 02 00 | 00 00
/// </summary>
class MockSlmpServer
{
    private readonly TcpListener _listener;
    private readonly ushort _readValue;
    private volatile bool _running = true;

    public int Port { get; }
    public ushort[] Registers { get; } = new ushort[3000];
    public bool[] Bits { get; } = new bool[6000];

    public MockSlmpServer(TcpListener listener, ushort readValue)
    {
        _listener = listener;
        _readValue = readValue;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Registers[1000] = 7; // Legacy test T24
    }

    public void Stop() { _running = false; try { _listener.Stop(); } catch { } }

    public async Task RunAsync()
    {
        while (_running)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClient(client));
            }
            catch { break; }
        }
    }

    private async Task HandleClient(TcpClient client)
    {
        try
        {
            using var stream = client.GetStream();
            var buffer = new byte[1024];

            while (client.Connected && _running)
            {
                int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (read <= 0) break;
                if (read < 11) continue;

                // Parse command + subcommand từ request: Little-Endian (buffer[11] là LSB)
                int cmd = buffer[11] | (buffer[12] << 8);
                int sub = buffer[13] | (buffer[14] << 8);

                byte[] response;
                if (cmd == 0x0401 && sub == 0x0000) // Batch Read word units → EndCode + data LE
                {
                    int addr = buffer[15] | (buffer[16] << 8) | (buffer[17] << 16);
                    int count = buffer[19] | (buffer[20] << 8);
                    if (count < 1) count = 1;

                    int dataLen = 2 + count * 2;
                    response = new byte[9 + dataLen];
                    response[0] = 0xD0; response[1] = 0x00;
                    response[2] = 0x00; response[3] = 0xFF;
                    response[4] = 0xFF; response[5] = 0x03;
                    response[6] = 0x00;
                    response[7] = (byte)(dataLen & 0xFF);
                    response[8] = (byte)((dataLen >> 8) & 0xFF);
                    response[9] = 0x00; response[10] = 0x00; // End Code OK

                    for (int i = 0; i < count; i++)
                    {
                        ushort val = (addr + i < Registers.Length) ? Registers[addr + i] : _readValue;
                        response[11 + i * 2] = (byte)(val & 0xFF);
                        response[11 + i * 2 + 1] = (byte)((val >> 8) & 0xFF);
                    }
                }
                else if (cmd == 0x0401 && sub == 0x0001) // Batch Read bit units → data byte, điểm đầu = bit 4
                {
                    int addr = buffer[15] | (buffer[16] << 8) | (buffer[17] << 16);
                    bool bitVal = (addr < Bits.Length && Bits[addr]) || (_readValue != 0);
                    byte bitByte = bitVal ? (byte)0x10 : (byte)0x00;
                    response = new byte[]
                    {
                        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
                        0x03, 0x00,                        // data len = 3 (LE)
                        0x00, 0x00,                        // End Code OK ([9..10])
                        bitByte                            // điểm đầu = bit 4
                    };
                }
                else if (cmd == 0x1401 && sub == 0x0001) // Batch Write bit units
                {
                    int addr = buffer[15] | (buffer[16] << 8) | (buffer[17] << 16);
                    byte valByte = buffer[21];
                    bool on = (valByte & 0x10) != 0;
                    if (addr < Bits.Length) Bits[addr] = on;

                    response = new byte[]
                    {
                        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
                        0x02, 0x00, 0x00, 0x00
                    };
                }
                else if (cmd == 0x1401 && sub == 0x0000) // Batch Write word units
                {
                    int addr = buffer[15] | (buffer[16] << 8) | (buffer[17] << 16);
                    int count = buffer[19] | (buffer[20] << 8);
                    for (int i = 0; i < count; i++)
                    {
                        if (21 + i * 2 + 1 < read)
                        {
                            ushort val = (ushort)(buffer[21 + i * 2] | (buffer[21 + i * 2 + 1] << 8));
                            if (addr + i < Registers.Length) Registers[addr + i] = val;
                        }
                    }

                    response = new byte[]
                    {
                        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
                        0x02, 0x00, 0x00, 0x00
                    };
                }
                else
                {
                    // End Code lỗi C059 cho lệnh lạ
                    response = new byte[]
                    {
                        0xD0, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00,
                        0x02, 0x00, 0x59, 0xC0
                    };
                }
                await stream.WriteAsync(response, 0, response.Length);
            }
        }
        catch { /* client disconnected */ }
    }
}
