# Multi-Protocol Industrial Communication SCADA Software

SCADA supervisory, passive multi-protocol analysis, scan-cycle tracing, and offline replay software built with **C# (.NET 8 WPF, MVVM)** for a laboratory industrial communication testbed.

## Supported Protocols & Media

- **Industrial Ethernet** (`TP-Link ES205G` port mirroring + `SharpPcap`/`Npcap` + BPF filtering):
  - **SLMP 3E Binary** (TCP `:5007`) — Mitsubishi FX5U PLC control and 100 ms cyclic monitoring
  - **Modbus TCP** (TCP `:502`) — ESP32 W5500 Gateway verification and RAM-cache latency probing
  - **MELSOFT Connection** (TCP `:5562`) — HMI–PLC Ethernet traffic observation
  - **Datalogic Matrix 220 TCP** (`:51236` trigger/barcode, `:1000` JPEG stream)
- **RS-485** (passive ESP32 RMT Sniffer over USB-UART `921,600 bps`, bus `9,600 bps 8E1`): **Modbus RTU** (Delta VFD-EL inverter, Slave ID 2)
- **RS-422** (full-duplex 2-channel ESP32 RMT Sniffer, bus `19,200 bps 8O1`): **MELSOFT/GOT** (Mitsubishi GS2107 HMI ↔ FX5U PLC)
- **Gateway Dynamic Configuration** (USB-UART0 `57,600 bps 8N1`): binary **GWCP/GWCF** framing with CRC-32

## Technical Report (English LaTeX & PDF)

A concise English technical report covering software architecture, data acquisition & multi-protocol decoding, WPF implementation, and physical testbed evaluation (Chapters 2–5 of the graduation thesis) is available in [`docs/report/`](docs/report/):

- **Compiled PDF:** [`docs/report/main.pdf`](docs/report/main.pdf)
- **LaTeX Source:** [`docs/report/main.tex`](docs/report/main.tex)
- **UI Screenshots:** [`docs/report/figures/`](docs/report/figures/)

To rebuild the PDF locally:

```bash
cd docs/report
pdflatex main.tex
pdflatex main.tex
```

## Author

**Nguyen Dinh Hieu** — Control Engineering and Automation, VNU University of Engineering and Technology (VNU-UET), Vietnam National University, Hanoi.
