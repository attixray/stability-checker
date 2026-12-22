# Third-party software

The [MIT license](../LICENSE) covers Stability Checker. Third-party components retain their own licenses. The installation includes a package inventory in `Components.txt` and upstream notices in `licenses`.

The application uses .NET 10, Avalonia and its Fluent theme, SkiaSharp, Velopack, Microsoft.Data.Sqlite.Core and SQLitePCLRaw. Windows supplies the SQLite engine through `winsqlite3.dll`.

The following libraries are distributed in unmodified form under the [Mozilla Public License 2.0](https://www.mozilla.org/MPL/2.0/). Their source code is available at the following links.

- [LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6)
- [BlackSharp.Core 1.0.7](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0)
- [DiskInfoToolkit 1.1.2](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea)
- [RAMSPDToolkit-NDD 1.4.2](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce)

The Windows setup wizard uses the .NET Framework included with Windows. The optional service includes its own .NET runtime and Microsoft license and notice files. It embeds the unmodified IntelMSR.bin from [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/tree/0.2.12) by namazso, under LGPL 2.1 or later. See PawnIO.Modules.LICENSE in the service installation and the linked source for the module. The service checks its hash before loading.

[PawnIO](https://pawnio.eu/) is a separate optional driver. Selecting **Install PawnIO** downloads [the official signed setup](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0) from its publisher and checks its SHA-256 digest before requesting Windows approval. See the [driver source](https://github.com/namazso/PawnIO) for details.
