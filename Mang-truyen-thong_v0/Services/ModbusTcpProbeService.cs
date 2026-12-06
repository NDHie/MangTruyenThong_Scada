using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MangTruyenThong.Models;

namespace MangTruyenThong.Services
{
    /// <summary>
    /// Client Modbus TCP nhẹ (1 outstanding request trên mỗi kết nối) để kiểm chứng cổng :502 của ESP32 Gateway
    /// và đo RTT đầu-cuối phía SCADA (FC03, FC04, FC06, FC16) phục vụ so sánh với số liệu RTU nội bộ.
    /// </summary>
    public sealed class ModbusTcpProbeService
    {
        private int _nextTid;

        public async Task<ModbusTcpProbeSample> ExecuteOnceAsync(
            string host,
            int port,
            byte unitId,
            byte functionCode,
            ushort startAddress,
            ushort quantityOrValue,
            ushort[]? writeValues = null,
            int timeoutMs = 2000,
            CancellationToken ct = default)
        {
            ushort tid = (ushort)((Interlocked.Increment(ref _nextTid) & 0x7FFF) | 1);
            byte[] request = BuildRequestAdu(tid, unitId, functionCode, startAddress, quantityOrValue, writeValues);

            using var client = new TcpClient { NoDelay = true };
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            var sw = Stopwatch.StartNew();
            try
            {
                await client.ConnectAsync(host, port, timeoutCts.Token);
                using var stream = client.GetStream();
                await stream.WriteAsync(request, timeoutCts.Token);

                byte[] header = await ReadExactAsync(stream, 7, timeoutCts.Token);
                ushort rxTid = (ushort)((header[0] << 8) | header[1]);
                ushort rxProto = (ushort)((header[2] << 8) | header[3]);
                ushort rxLen = (ushort)((header[4] << 8) | header[5]);
                byte rxUnit = header[6];

                if (rxProto != 0 || rxLen < 2 || rxLen > 260)
                    throw new InvalidDataException($"MBAP header không hợp lệ (proto={rxProto}, len={rxLen}).");

                byte[] pdu = await ReadExactAsync(stream, rxLen - 1, timeoutCts.Token);
                sw.Stop();

                if (rxTid != tid || rxUnit != unitId)
                    throw new InvalidDataException($"TID/Unit không khớp (kỳ vọng {tid}/{unitId}, nhận {rxTid}/{rxUnit}).");

                byte rxFc = pdu[0];
                if (rxFc == (byte)(functionCode | 0x80))
                {
                    byte exCode = pdu.Length >= 2 ? pdu[1] : (byte)0;
                    return new ModbusTcpProbeSample
                    {
                        Success = false,
                        FunctionCode = functionCode,
                        StartAddress = startAddress,
                        Quantity = quantityOrValue,
                        TransactionId = tid,
                        ExceptionCode = exCode,
                        RttMs = sw.Elapsed.TotalMilliseconds,
                        Summary = $"Exception 0x{exCode:X2} ({DescribeException(exCode)})"
                    };
                }

                if (rxFc != functionCode)
                    throw new InvalidDataException($"FC phản hồi sai: kỳ vọng 0x{functionCode:X2}, nhận 0x{rxFc:X2}.");

                ushort[] regs = Array.Empty<ushort>();
                string summary;
                if ((functionCode == 0x03 || functionCode == 0x04) && pdu.Length >= 2)
                {
                    byte byteCount = pdu[1];
                    int regCount = byteCount / 2;
                    regs = new ushort[regCount];
                    for (int i = 0; i < regCount && 2 + i * 2 + 1 < pdu.Length; i++)
                    {
                        regs[i] = (ushort)((pdu[2 + i * 2] << 8) | pdu[2 + i * 2 + 1]);
                    }
                    summary = $"OK FC{functionCode:00} [{string.Join(", ", regs)}]";
                }
                else
                {
                    summary = $"OK FC{functionCode:00} addr={startAddress}";
                }

                return new ModbusTcpProbeSample
                {
                    Success = true,
                    FunctionCode = functionCode,
                    StartAddress = startAddress,
                    Quantity = quantityOrValue,
                    TransactionId = tid,
                    RttMs = sw.Elapsed.TotalMilliseconds,
                    Registers = regs,
                    Summary = summary
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                sw.Stop();
                return new ModbusTcpProbeSample
                {
                    Success = false,
                    FunctionCode = functionCode,
                    StartAddress = startAddress,
                    Quantity = quantityOrValue,
                    TransactionId = tid,
                    RttMs = sw.Elapsed.TotalMilliseconds,
                    Summary = $"Transport lỗi: {ex.Message}"
                };
            }
        }

        public async Task<ModbusTcpBenchmarkSummary> RunBenchmarkAsync(
            string host,
            int port,
            byte unitId,
            byte functionCode,
            ushort startAddress,
            ushort quantityOrValue,
            int iterations,
            int delayBetweenMs = 20,
            ushort[]? writeValues = null,
            int timeoutMs = 2000,
            CancellationToken ct = default)
        {
            iterations = Math.Clamp(iterations, 1, 500);
            var samples = new List<ModbusTcpProbeSample>(iterations);
            var okRtts = new List<double>();
            int ok = 0, exceptions = 0, transportErr = 0;

            using var client = new TcpClient { NoDelay = true };
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(timeoutMs);
                try
                {
                    await client.ConnectAsync(host, port, connectCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"Không kết nối được {host}:{port} sau {timeoutMs} ms (kiểm tra dây LAN / IP máy tính cùng dải mạng).");
                }
            }
            using var stream = client.GetStream();

            for (int iter = 1; iter <= iterations; iter++)
            {
                ct.ThrowIfCancellationRequested();
                ushort tid = (ushort)((Interlocked.Increment(ref _nextTid) & 0x7FFF) | 1);
                byte[] request = BuildRequestAdu(tid, unitId, functionCode, startAddress, quantityOrValue, writeValues);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(timeoutMs);

                var sw = Stopwatch.StartNew();
                try
                {
                    await stream.WriteAsync(request, timeoutCts.Token);
                    byte[] header = await ReadExactAsync(stream, 7, timeoutCts.Token);
                    ushort rxLen = (ushort)((header[4] << 8) | header[5]);
                    if (rxLen < 2 || rxLen > 260) throw new InvalidDataException($"MBAP len={rxLen}");
                    byte[] pdu = await ReadExactAsync(stream, rxLen - 1, timeoutCts.Token);
                    sw.Stop();

                    byte rxFc = pdu[0];
                    if (rxFc == (byte)(functionCode | 0x80))
                    {
                        byte exCode = pdu.Length >= 2 ? pdu[1] : (byte)0;
                        exceptions++;
                        samples.Add(new ModbusTcpProbeSample
                        {
                            Iteration = iter,
                            Success = false,
                            FunctionCode = functionCode,
                            StartAddress = startAddress,
                            Quantity = quantityOrValue,
                            TransactionId = tid,
                            ExceptionCode = exCode,
                            RttMs = sw.Elapsed.TotalMilliseconds,
                            Summary = $"Exception 0x{exCode:X2} ({DescribeException(exCode)})"
                        });
                    }
                    else
                    {
                        ok++;
                        okRtts.Add(sw.Elapsed.TotalMilliseconds);
                        ushort[] regs = Array.Empty<ushort>();
                        if ((functionCode == 0x03 || functionCode == 0x04) && pdu.Length >= 2)
                        {
                            int n = pdu[1] / 2;
                            regs = new ushort[n];
                            for (int i = 0; i < n && 2 + i * 2 + 1 < pdu.Length; i++)
                                regs[i] = (ushort)((pdu[2 + i * 2] << 8) | pdu[2 + i * 2 + 1]);
                        }
                        samples.Add(new ModbusTcpProbeSample
                        {
                            Iteration = iter,
                            Success = true,
                            FunctionCode = functionCode,
                            StartAddress = startAddress,
                            Quantity = quantityOrValue,
                            TransactionId = tid,
                            RttMs = sw.Elapsed.TotalMilliseconds,
                            Registers = regs,
                            Summary = regs.Length > 0 ? $"OK [{string.Join(",", regs)}]" : "OK"
                        });
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    sw.Stop();
                    transportErr++;
                    samples.Add(new ModbusTcpProbeSample
                    {
                        Iteration = iter,
                        Success = false,
                        FunctionCode = functionCode,
                        StartAddress = startAddress,
                        Quantity = quantityOrValue,
                        TransactionId = tid,
                        RttMs = sw.Elapsed.TotalMilliseconds,
                        Summary = $"Lỗi: {ex.Message}"
                    });
                    break;
                }

                if (delayBetweenMs > 0 && iter < iterations)
                    await Task.Delay(delayBetweenMs, ct);
            }

            okRtts.Sort();
            double min = okRtts.Count > 0 ? okRtts[0] : 0;
            double max = okRtts.Count > 0 ? okRtts[^1] : 0;
            double avg = okRtts.Count > 0 ? okRtts.Average() : 0;
            double p95 = okRtts.Count > 0 ? okRtts[(int)Math.Min(okRtts.Count - 1, Math.Ceiling(0.95 * okRtts.Count) - 1)] : 0;

            var summary = new ModbusTcpBenchmarkSummary
            {
                TotalRequests = samples.Count,
                SuccessCount = ok,
                ExceptionCount = exceptions,
                TransportErrorCount = transportErr,
                MinMs = min,
                AvgMs = avg,
                P95Ms = p95,
                MaxMs = max
            };
            summary.Samples.AddRange(samples);
            return summary;
        }

        public static byte[] BuildRequestAdu(
            ushort tid,
            byte unitId,
            byte functionCode,
            ushort startAddress,
            ushort quantityOrValue,
            ushort[]? writeValues = null)
        {
            byte[] pdu;
            if (functionCode == 0x10)
            {
                ushort[] vals = writeValues is { Length: > 0 } ? writeValues : new[] { quantityOrValue };
                ushort qty = (ushort)vals.Length;
                pdu = new byte[6 + qty * 2];
                pdu[0] = 0x10;
                pdu[1] = (byte)(startAddress >> 8);
                pdu[2] = (byte)(startAddress & 0xFF);
                pdu[3] = (byte)(qty >> 8);
                pdu[4] = (byte)(qty & 0xFF);
                pdu[5] = (byte)(qty * 2);
                for (int i = 0; i < qty; i++)
                {
                    pdu[6 + i * 2] = (byte)(vals[i] >> 8);
                    pdu[7 + i * 2] = (byte)(vals[i] & 0xFF);
                }
            }
            else
            {
                pdu = new byte[5];
                pdu[0] = functionCode;
                pdu[1] = (byte)(startAddress >> 8);
                pdu[2] = (byte)(startAddress & 0xFF);
                pdu[3] = (byte)(quantityOrValue >> 8);
                pdu[4] = (byte)(quantityOrValue & 0xFF);
            }

            ushort mbapLen = (ushort)(1 + pdu.Length);
            byte[] adu = new byte[7 + pdu.Length];
            adu[0] = (byte)(tid >> 8);
            adu[1] = (byte)(tid & 0xFF);
            adu[2] = 0;
            adu[3] = 0;
            adu[4] = (byte)(mbapLen >> 8);
            adu[5] = (byte)(mbapLen & 0xFF);
            adu[6] = unitId;
            Buffer.BlockCopy(pdu, 0, adu, 7, pdu.Length);
            return adu;
        }

        private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
        {
            byte[] buf = new byte[count];
            int total = 0;
            while (total < count)
            {
                int n = await stream.ReadAsync(buf.AsMemory(total, count - total), ct);
                if (n == 0) throw new EndOfStreamException("Kết nối Modbus TCP bị đóng trước khi đủ byte.");
                total += n;
            }
            return buf;
        }

        public static string DescribeException(byte code) => code switch
        {
            0x01 => "Illegal Function",
            0x02 => "Illegal Data Address / No Map",
            0x03 => "Illegal Data Value",
            0x04 => "Server Failure / Cache Not Fresh",
            0x06 => "Slave Device Busy / Queue Full",
            0x0A => "Gateway Path Unavailable",
            0x0B => "Gateway Target No Response",
            _ => "Unknown Exception"
        };
    }
}
