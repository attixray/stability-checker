# Third-party software

The [MIT license](../LICENSE) covers Stability Checker. Third-party components retain their own licenses. The installation includes a package inventory in `Components.txt` and upstream notices in `licenses`.

The [Gigabyte sensor catalogs](https://github.com/frankcrawford/it87/tree/7acfdb0d52c99bb619fbf81def54d3efd5269eba/Sensors%20configs/Gigabyte/configs) from frankcrawford/it87 are distributed as separate, unmodified configuration files under GPL-2.0. The installed `Profiles` directory includes both source files and their `COPYING` license. Stability Checker reads the files as data. It uses only channel labels and constant voltage dividers.

The additional hardware mappings use channel assignments and divider values from [lm-sensors configuration files](https://github.com/lm-sensors/lm-sensors/tree/cb9a02a34035bfac3029cc1f4d981d099586a2cf/configs), including Victor Serverov's [ASUS P8H77-I](https://github.com/lm-sensors/lm-sensors/blob/cb9a02a34035bfac3029cc1f4d981d099586a2cf/configs/Asus/P8H77-I.conf) and Leandro Nini's [Biostar A960D+V2](https://github.com/lm-sensors/lm-sensors/blob/cb9a02a34035bfac3029cc1f4d981d099586a2cf/configs/Biostar/A960D%2BV2.conf).

The ThinkPad reader uses the ACPI EC interface supplied by LibreHardwareMonitor. Layout references include the [ThinkPad ACPI driver](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/lenovo/thinkpad_acpi.c), [NBFC](https://github.com/nbfc-linux/nbfc-linux/tree/main/share/nbfc/configs) and [ThinkPad fan telemetry](https://github.com/stebet/FanControl.LenovoThinkPad). The supported desktop ranges follow Intel's published base and maximum turbo power specifications for [12th Gen](https://cdrdv2-public.intel.com/754040/CPM-21-02_12thGen_QuickRefGuide_P2_v2.pdf), [13th Gen](https://download.intel.com/newsroom/2023/client-computing/13th-Gen-Intel-Core-Desktop-65W-Media_Presentation.pdf), [unlocked models](https://www.intel.com/content/www/us/en/products/compare.html?productIds=134589,230493,134594,230500,134599,230496) and [14th Gen](https://cdrdv2-public.intel.com/787258/Intel%20Core%20Desktop%20Processors%2014th%20gen%20Quick%20Reference%20Guide%20Phase%202.pdf).

The application uses .NET 10, Avalonia and its Fluent theme, SkiaSharp, Velopack, Microsoft.Data.Sqlite.Core and SQLitePCLRaw. Windows supplies the SQLite engine through `winsqlite3.dll`.

The following libraries are distributed in unmodified form under the [Mozilla Public License 2.0](https://www.mozilla.org/MPL/2.0/). Their source code is available at the following links.

- [LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/tree/v0.9.6)
- [BlackSharp.Core 1.0.7](https://github.com/Blacktempel/BlackSharp/tree/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0)
- [DiskInfoToolkit 1.1.2](https://github.com/Blacktempel/DiskInfoToolkit/tree/25319eae5781e75bcf141e844ceab2afe94d40ea)
- [RAMSPDToolkit-NDD 1.4.2](https://github.com/Blacktempel/RAMSPDToolkit/tree/3b47b960e0830fef344624ad5e389675d5f0a1ce)

The Windows setup wizard uses the .NET Framework included with Windows. The optional services include their own .NET runtime and Microsoft license and notice files. The desktop sensor reader and the services embed the unmodified IntelMSR.bin from [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/tree/0.2.12) by namazso, under LGPL 2.1 or later. See Assets/PawnIO.Modules.LICENSE in the desktop app or PawnIO.Modules.LICENSE in the service installation and the linked source for the module. The readers check its hash before loading.

[PawnIO](https://pawnio.eu/) is a separate optional driver. Selecting **Install PawnIO** downloads [the official signed setup](https://github.com/namazso/PawnIO.Setup/releases/tag/2.2.0) from its publisher and checks its SHA-256 digest before requesting Windows approval. See the [driver source](https://github.com/namazso/PawnIO) for details.
