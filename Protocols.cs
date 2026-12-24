// Battery queries of USB receivers that use their maker's own protocol. One line per protocol; App.ReadTable runs them.
// Most are taken from Battery Hub (MIT, see THIRD-PARTY.txt), which also says where each one was found.
// Only add queries that read: never one that changes a setting.
//
//   name | m(ouse) k(eyboard) h(eadset) c(ontroller) | vendor:product,product vendor:* | collections | steps | product name (regex, optional)
//
// Collections, tried in order: page/usage@interface, each part optional; "vendor" = any vendor page, "any" = all;
//   &page/usage = the device must have this one too.
// Step: [F|I] request > reply. Steps are separated by ";", the last one gives the level. An empty request only listens.
//   F: send and receive as feature report. I: send as feature report, receive as input report. Neither: output and input report.
//   The request starts with the report id (00 = none) and is padded with zeros. A reply without report id starts at its
//   first data byte, except in a feature report, which always starts with the id.
//   @n  continue at byte n        :n +  the report is n bytes, the last one the sum of the others
//   ..  any byte                  !xx   any byte but xx
//   %   level 1-100   %n  level 0-n   %m  level in the low 7 bits   %a  5% steps, low 7 bits, from 1
//   %n+ level in the low 4 bits, 0-10   %w  tenths of a percent, 2 bytes, low first   %V %v  millivolts, high / low byte first
//   =xx  charging if this byte is xx      &xx  charging if this byte has any of these bits (left out: the device doesn't say)
static partial class App
{
    static readonly string[] Protocols =
    {
        // Keyboards
        "Wireless keyboard|k|05ac:024f|ff60/61@3|00 20 01 :33 + > 20 01 00 %|^2\\.4G Dongle$|F108|GS3104T|AK820|EA75", // SONiX; 05ac is Apple's id, borrowed
        "Lofree Flow Lite|k|05ac:024f 3554:fa0a|ff02/2|08 04 @5 80 @16 c9 > 08 04 @6 % &ff|^2\\.4G Wireless Receiver$",
        "Wireless keyboard|k|0c45:fefe|ff60/61|00 20 01 :33 + > 20 01 00 %",
        "Wireless keyboard|k|0c45:fefe|ff60/61|00 aa 10 18 > 55 10 .. 00 00 @25 % =01 @26 =02",
        "Wireless keyboard|k|0c45:fefc,fef9|ff80/1 ff60|00 aa 10 18 > 55 10 .. 00 00 @25 % =01",
        "AULA MINI60 HE|k|0c45:8032|ff68|00 aa 10 30 00 00 00 01 > 55 10 .. 00 00 @25 % =01",
        "Wireless keyboard|k|3554:fa09 41e4:2001,2004 3837:201b 391d:2a01,2a02 258a:027b,024f,027f,0150|ff02/2|13 4a 01 :20 + > 13 4a 01 00 .. % =10",
        "Wireless keyboard|k|3554:fa09 41e4:2001,2004 3837:201b 391d:2a01,2a02 258a:027b,024f,027f,0150|ff02/2|13 05 01 :20 + > 13 0a 01 00 04 05 % =10",
        "MCHOSE keyboard|k|3837:3033|1/0|00 55 05 00 38 38 > aa 05 .. .. .. 00 00 @40 %m @40 &80",
        "ASUS ROG keyboard|k|0b05:196b,1a83,1a85,1c24,1c25,1b3f,1cef,1aae,1b78,1a07|ff00/1|00 12 01 > 12 01 @5 % @8 =01",
        "ASUS ROG Falchion|k|0b05:193c,193e,1b04|ff00/1|00 12 01 > 12 01 @10 % @8 =01",
        "Alienware keyboard|k|413c:211d|ff00/1|I 00 0e a1 > 0e a1 % =04",
        "Red Square keyboard|k|342d:e411|ff60/61|07 05 01 01 0a 07 8b > 07 05 a1 @6 8b @9 %|RSQ",
        "Dark Project keyboard|k|342d:e411|ff60/61|00 05 01 01 0a 07 8b > 05 a1 01 0a .. 8b @8 %|ONIONITE",
        "EWEADN keyboard|k|056d:c077|ff87 ff88|06 1f 00 00 19 38 > 06 1f 00 @8 % =01",
        "Icefall keyboard|k|379a:0921|ff87/20|06 1f 00 00 02 21 > 06 1f @7 55 % &ff",
        "NuPhy keyboard|k|19f5:a011,8f01,2620,1030,1031,1032,1033,1034,1035,1036,1037,1038,103a,103b,103c|1/0|00 55 05 00 21 01 20 00 00 > aa 05 00 .. 01 20 00 00 %m @8 &80",
        "Akko keyboard|k|25a7:2420|1/6|F 00 fd > 00 aa 55 ; F 00 fb > 00 01 % 00",
        "ATK keyboard|k|373b:11ff|ff60/61|00 aa 10 @6 01 > aa .. !ff @5 01 00 ; 00 aa 30 @6 02 > aa .. !ff @5 02 00 .. % =02",
        "Wireless keyboard|k|3299:2736 36b0:3002|ff60/61|00 aa 10 > aa 10 @7 55 ; 00 aa 30 00 00 18 > aa 30 @7 55 % &ff",
        "MonsGeek keyboard|k|3151:4011|ffff/2|F 00 f7 @8 08 > 00 .. %",
        "SteelSeries Apex Pro|k|1038:1644,1624,1630|ffc0/1@3|00 d2 > d2 %a @1 &80",
        "SteelSeries Apex Pro|k|1038:1646,1632|ffc0/1@3|00 92 > 92 %a @1 &80",
        "Corsair keyboard|k|1b1c:2b07|ff42/1|00 09 02 0f > 01 02 00 %w",
        "Corsair keyboard|k|1b1c:2b02,2b10,2b11,2b23,1bab,1bb6,2b04|ff42/1|00 08 02 0f > 00 02 00 %w",
        "DAREU keyboard|k|260d:0042,0037|c/1|F 00 10 04 07 80 > 00 .. .. 07 80 @8 % @7 =01 @7 =02",

        // Mice
        "Razer mouse|m|1532:001f,0024,0025,0032,003e,003f,0044,0045,007a,007b,0083|1/2 any|F 00 00 ff 00 00 00 02 07 80 @89 85 > 00 02 @7 07 80 .. %255",
        "Razer mouse|m|1532:0059,005a,006f,0070,0072,0073,007c,007d|1/2 any|F 00 00 3f 00 00 00 02 07 80 @89 85 > 00 02 @7 07 80 .. %255",
        "Razer mouse|m|1532:0062,0077,0080,0086,0088,008f,0090,0094,0095,009a,009c,009e,009f,00a4,00a5,00a6,00a7,00a8,00aa,00ab,00af,00b0,00b3,00b4,00b6,00b7,00b8,00b9,00be,00bf,00c0,00c1,00c2,00c3,00c4,00c5,00c7,00c8,00cc,00cd,00d0,00d1,00d3,00d4,00d6,00d7,00da,00db,00de,00df,00e0,00e2,00e3,00e5,00e6,00e7,00e8,00ea,00eb|1/2 any|F 00 00 1f 00 00 00 02 07 80 @89 85 > 00 02 @7 07 80 .. %255",
        "Razer keyboard|k|1532:025a|1/2 any|F 00 00 3f 00 00 00 02 07 80 @89 85 > 00 02 @7 07 80 .. %255",
        "Razer keyboard|k|1532:025c,0271,0290,0296,02ba,02d2,02d5|1/2 any|F 00 00 9f 00 00 00 02 07 80 @89 85 > 00 02 @7 07 80 .. %255",
        "Razer keyboard|k|1532:0258,0292,0298,02b9,02cd,02d4,02d7|1/2 any|F 00 00 1f 00 00 00 02 07 80 @89 85 > 00 02 @7 07 80 .. %255",
        "SteelSeries Rival Wireless|m|1038:1830,1872,1726,172b|@3 @0|00 aa 01 > % .. &ff",
        "SteelSeries mouse|m|1038:1838,1878,1852,185c,1860,1858,1874,1840,1848|@3|00 d2 > d2 %a @1 &80",
        "SteelSeries mouse|m|1038:183a,187a,1854,185e,1862,185a,1876,1842,184a|@3|00 92 > 92 %a @1 &80",
        "SteelSeries Aerox 3|m|1038:1890|@3|00 d2 > d2 .. % @1 =01",
        "SteelSeries Aerox 3|m|1038:1892|@3|00 92 > 92 .. % @1 =01",
        "SteelSeries Rival Pro|m|1038:1880|@2|00 92 > 92 .. %",
        "Corsair mouse|m|1b1c:1bdc,1b7f,1ba6,1b81,1b66,1b65,2b00,1b94|ff42|00 09 02 0f > 01 02 00 %w",
        "Corsair mouse|m|1b1c:1bdc,1b7f,1ba6,1b81,1b66,1b65,2b00,1b94|ff42|00 02 08 02 12 > 01 00 02 00 ; 00 02 09 02 0f > 01 01 02 00 %w",
        "Corsair mouse|m|1b1c:1bb5,1bd6,1b80,1b7e,1b4c,1b5e,1bb8,1bdb,2b22,1bf1,2b08,1bf2,1bb2,2b32,2b2e,1b98|ff42/1|00 08 02 0f > 00 02 00 %w",
        "Corsair mouse|m|1b1c:1bb5,1bd6,1b80,1b7e,1b4c,1b5e,1bb8,1bdb,2b22,1bf1,2b08,1bf2,1bb2,2b32,2b2e,1b98|ff42/1|00 02 08 02 0f > 01 00 02 00 %w",
        "Corsair Sabre v3 Pro|m|1b1c:2b42|ff42/1|00 01 01 01 02 0f > 01 .. 01 02 00 %w",
        "ASUS mouse|m|0b05:1a1a,1a18,197f,197d,1a70,1a72,1b0c,1b0a,1a94,1a92,1b67,1b63,1c69,1b16,1c0c,1d4c,1a68,1a66,1a24,1cd3,1cd5,1979,1977,19f4,1a8d,1af5,1af3,1c57,1c56|ff01@0 ff01 @0|00 12 07 > 12 07 @4 % @9 &ff",
        "ASUS mouse|m|0b05:18e5,18e3,1949|ff01@0 @0|00 12 07 > 12 07 @4 %4 @9 &ff",
        "ASUS ROG Harpe II Ace|m|0b05:1ad0|ff01|03 12 07 > 03 12 07 @5 % @10 &ff",
        "HyperX Pulsefire Haste 2|m|03f0:0f98,0d97,0ab5|ff00/1|50 02 > 51 02 % =01",
        "HyperX Pulsefire Dart|m|0951:16e1,16e2|ff00 ff13|00 51 > 51 @4 % =01",
        "MSI VERSA|m|0db0:9e22|ff0d/b0|00 0f 20 > 0f 20 @14 %m @14 &80",
        "MSI VERSA PRO|m|0db0:1fc6|ff/1|00 0d b0 01 00 00 00 05 > @6 05 .. % =01",
        "NZXT Lift Elite|m|1e71:2101,2129|ffca/1|4e 02 81 00 b0 > 4e 02 97 @17 % 00 @22 &01",
        "Cooler Master mouse|m|2516:01b7,0169,0167|ff0a@3|00 46 81 > 47 81 @10 % &ff",
        "VAXEE mouse|m|3057:1001,1002,2001,2002|ff05|F 0e a5 0b 01 01 > 0e a5 0b @5 %20",
        "CROCIRIS X7|m|36f9:aa20|ff0a/1|00 aa 12 > 55 12 @5 % @4 &ff",
        "DARKRIM SHADOW|m|3654:6901|ff02/2@3|00 fe 03 10 00 01 00 01 02 00 01 00 9b 15 > fe 03 10 .. 02 @11 %m @11 &80",
        "Ninjutso mouse|m|093a:e010,eb01,eb02,eb03|ff01 ff00 ff02|F 06 12 00 00 01 > 06 12 @8 %",
        "HUAWEI mouse|m|12d1:10db|ffb3/1|05 20 00 1a 06 > 05 .. .. 1a @7 !ff % &ff",
        "WAIZOWL OGM|m|1915:0728,0723,0725,073c|ff0a/1|00 41 00 81 01 @64 de > .. .. .. 01 @6 %",
        "AJAZZ AJ200|m|363c:ed00,ed05,ed08,ed0a,ed0c,ed1c,ed1e,ed26,fc08,fc0a,fc0c,fc1c,fc1e,fc26|ffa0/2|0b 13 > .. 13 .. 00 @18 % @17 =01",
        "AJAZZ AJ179|m|249a:5c2f 248a:5c2e,5d2e,5e2e|@2|00 10 > 10 @13 % @12 &01",
        "AJAZZ AJ159|m|7768:6425,6426,642e,6d25,6d26,6d2e|ffb2|06 05 01 > 06 05 @13 %",
        "Keychron Nape Pro|m|3434:d026,d027,0440|ff60/61|00 a7 31 > a7 31 % =01",
        "Keychron mouse|m|3434:d028 362d:d028,d107,d108 391d:103c,103d,1045,1023,1024,1042,1043,1025,1026,1a35,1a36,1a3e,1a20,1a21,1a3b,1a3c,1a22,1a23|ffc1/1|b3 06 > b4 06 @20 %m @20 &80",
        "Keychron mouse|m|3434:d030|8c/1|F 51 06 > 51 06 @11 % &03",
        "ATK X1|m|373b:108c|ffb2 ffb1|05 01 00 1a > 05 01 00 @8 % &ff",
        "ATK X1|m|373b:108b,1179,11b5,1156|ffb2 ffb1|04 01 00 1a > 04 01 00 @8 % &ff",
        "ATK A9|m|373b:1147,1148,1196|ffa0/2|0b 13 > 0b 13 @18 % @17 =01",
        "ATK Duckbill|m|373b:1282,1283|ff02/2|F 02 0e 81 01 > 02 .. .. 01 .. % !02 @6 =01",
        "MCHOSE mouse|m|3837:1014,1016,1018,101c,101d,4026,4027,4028,4029,402a,4030,4031,4032,4033,4034,4035,4037,4038,403a,403b,403d,403e,4041|ff01 ff0b|4d 01 01 00 00 09 00 00 08 > 4d @4 00 09 .. .. !ff @20 % @19 =01",
        "VGN mouse|m|391d:101b,1a18,102e,1a2a,1037,1a29|ffa0/2|a0 02 25 > a0 02 25 %",
        "VGN mouse|m|372e:10ac,10ad 9981:6002,7002|ff10/10|20 11 00 28 01 00 01 00 08 > 20 @8 08 @17 %",
        "Pulsar mouse|m|3710:5402,5403,5404,3401,3409,3410|@3|F 00 00 08 81 01 @63 8a > 00 01 08 81 @7 %",
        "EVGA X20|m|3842:2402|ffff|F 00 00 00 02 02 00 83 > 00 a1 @8 % @7 =01",
        "G-Wolves mouse|m|33e4:3917,2717|ffff|F 00 00 02 8f 01 > 00 a1 02 8f .. .. % @5 =01",
        "G-Wolves mouse|m|33e4:3617,6817,5617,3817|ffff|F 00 00 00 02 02 00 83 > 00 a1 @4 02 .. 83 .. % @7 =01",
        "Redragon mouse|m|258a:002f 1919:1919|ff00/1|F 05 90 > 05 90 .. % @2 =10",
        "Fractal Scape|h|36bc:0001|ff00/1|02 f1 21 > 02 f1 21 00 @15 %",
        // The Compx receiver chip, sold under many brands: VXE, ATK, VGN, Redragon, DAREU, HATOR, Pulsar, CHERRY XTRFY, ...
        "Wireless mouse|m|046a:0330,0332 3710:5406,3414,3510,3527,5504,7507 33e4:3854 3367:1961 14a5:c009,c010 35bb:d3fb 391d:1005,1a05,101d,1a1a,1032,102d,1034,1a2f,1035,1a30,1036,1a31,1038,1a32,1039,1a33 3554:*|ff02/2|08 04 @16 49 > 08 04 @6 % =01",
        "Wireless mouse|m|373b:* 25a7:* 260d:* 379a:*|ff02/2&ff04/2|08 04 @16 49 > 08 04 @6 % =01",

        // Headsets
        "SteelSeries Arctis 1|h|1038:12b3,12b6,12d5,12d7|ff43/202@3|06 12 > .. .. !01 %",
        "SteelSeries Arctis 7|h|1038:1252,1260,1280,12ad|ff43/202@5|06 18 > .. .. %",
        "SteelSeries Arctis 7+|h|1038:220e,2212,2216,2236|ffc0/1@3|00 b0 > b0 !01 %4 =01",
        "SteelSeries Arctis Nova 5|h|1038:2269,226d,2232,2253,2255,2264|ffc0/1@3|00 b0 > b0 !02 .. % =01",
        "SteelSeries Arctis Nova 7|h|1038:2202,2206,223a,227a,22a4,220a|ffc0/1@3|00 b0 > b0 .. %4 !00 @3 =01 @3 =02",
        "SteelSeries Arctis Nova 7|h|1038:2258,227e,229e,22a1,22a5,22a9,22ad,22a7,2298|ffc0/1@3|00 b0 > b0 .. % !00 @3 =01 @3 =02",
        "SteelSeries Arctis Nova Pro|h|1038:12e0,12e5,225d|ffc0/1@4 ffc0@4|06 b0 > 06 b0 @6 %8 @15 !01 @15 =02",
        "SteelSeries Arctis Nova Elite|h|1038:2290,2244|ffc0/1@3|01 b0 > 01 b0 @6 % @15 !01 @15 =02",
        "HyperX Cloud Alpha|h|03f0:098d|vendor|21 bb 0b > 21 bb 0b %",
        "HyperX Cloud Flight|h|0951:16c4,1723,1749 03f0:0e90|vendor|21 ff 05 > 21 ff 05 %V",
        "HyperX Cloud Flight S|h|0951:16ea,16eb,1718,0b92|ff13/1|06 00 02 00 9a 00 00 68 4a 8e 0a 00 00 00 bb 02 > !0a .. bb 02 @7 %",
        "HyperX Cloud III|h|03f0:05b7,0c9d,0fcc,0995,0795,069f|ff13/1 vendor|66 89 > 66 89 .. .. %",
        "HyperX Cloud III S|h|03f0:06be,02cc|1c0/1|0c 02 03 01 00 06 > 0c @5 06 %",
        "HyperX Cloud II|h|03f0:0696,018b,0d93|ff90/303|06 ff bb 02 > 06 ff bb 02 @7 %",
        "HyperX Cloud Flight 2|h|03f0:0ac1|ff90/ff00|50 02 > 51 02 % =01",
        "HyperX Cloud Alpha 2|h|03f0:08be|ff13/ff00|50 02 > 51 02 % =01",
        "HyperX Cloud Core|h|0951:173f,1740,170b 03f0:0a93,0a8e|ff00/1|F ff 07 00 fd 04 0c f1 02 01 04 f0 0c > ff 12 .. fe @11 %v @9 =05",
        "Corsair headset|h|1b1c:2a08,0a97,2a02,2a03,2a0f,2a0c,2a05,2a12|ff42/1|02 08 02 13 > 01 00 02 00 ; 02 08 02 12 > 01 00 02 00 ; 02 09 02 12 > 01 01 02 00 ; 02 09 02 0f > 01 01 02 00 %w",
        "Corsair headset|h|1b1c:0a3e,0a3d,0a40,0a64,0a6b,0a3f|ff42/1|02 09 02 0f > 01 01 02 00 %w",
        "Corsair headset|h|1b1c:2a09,0a69,0a62|ff42/1|02 08 02 0f > 01 00 02 00 %w",
        "Corsair headset|h|1b1c:1b1c,1b27,0a14,0a16,0a17,0a1d,0a1a,1b2a,1b23,1b29,0a55,0a51,0a52,0a38,0a4f,0a2b,0a75,0a56|ffc5/1@3|c9 64 > 64 .. %m .. !00 @4 =04 @4 =05",
        "Razer headset|h|1532:0576,0577,0579,057a,101e,0565,056c,0574|ff14/1|02 00 60 00 00 00 04 00 00 80 21 @62 c7 > 02 .. 60 @9 80 21 .. 01 %",
        "Razer headset|h|1532:056e,056b,0567|ff14/1|02 00 60 00 00 00 04 00 00 00 21 @62 47 > 02 .. 60 @10 21 .. 01 %",
        "Razer headset|h|1532:0528,051c,0536,051e|ff00/1|F ff 0a 00 fd 04 12 f1 02 05 > ff 0f .. fe @12 %V @11 =09",
        "Razer BlackShark V3 X|h|1532:057d,057c|ff82/1|F 07 00 03 00 00 00 02 07 80 @62 85 > 07 02 03 @7 07 80 .. %",
        "ASUS headset|h|0b05:1afa,1d41,1b84,1ad3|ff00/1|cc 12 07 > cc 12 07 @6 %",
        "ASUS Cetra Open|h|0b05:1cac|ff00/1|cc 12 12 > cc 12 12 @5 %",
        "ASUS Strix Go|h|0b05:18d6,18d7|vendor|F ff 08 00 fd 04 12 f1 03 52 01 > ff 1b @11 %v @9 =0a",
        "ASUS TUF H3|h|0b05:1963|vendor|F ff 07 00 fd 04 0c f1 02 01 > ff 12 .. fe @11 %v @9 =05",
        "Logitech headset|h|046d:0a5c,0a89,0a5b,0a87,0afe,0ab5,0b1f|ff43/202|11 ff 08 0a > 11 ff 08 0a %V =03",
        "Logitech G533|h|046d:0a66|ff43/202@3|11 ff 07 01 > 11 ff 07 01 %V =03",
        "Logitech G535|h|046d:0ac4|ff43/202 c/1@3|11 ff 05 0d > 11 ff 05 0d %V =03",
        "Logitech G PRO|h|046d:0aa7,0aaa,0afb,0afc,0aba|ff43/202|11 ff 06 0d > 11 ff 06 0d %V =03",
        "Logitech G325|h|046d:0b21|ffa0/1@3|50 23 0b 00 03 1a 00 03 00 07 0a > 50 23 0b @5 10 @9 07 @12 % =02",
        "Logitech G PRO X 2|h|046d:0af7|ffa0/1@3|51 08 00 03 1a 00 03 00 04 0a > 51 0b @8 04 @10 % @12 =01 @12 =02",
        "Logitech G321|h|046d:0b39|ff00/212@3|I 24 2b > 27 2b 00 0b @14 %",
        "Astro A50|h|9886:002c|ff32/74|02 54 > 02 02 ; 02 7c > 02 02 .. %m @3 &80",
        "Astro A50|h|046d:0b1c|ff32|02 0c 03 00 06 0c > 02 0c @4 06 .. % @8 &ff",
        "Wireless headset|h|3837:6045,600d 3142:00c3 291d:385d|ff90|55 65 01 > 55 65 % !1a @3 =03",
        "AULA A700|h|38a6:0001,001f|ff90/1|55 65 01 > 55 65 % !1a @3 =03 @3 =04",
        "ENDORFY Viro|h|3738:00ee,0072,00f0|ff13/1|55 65 01 > 55 65 % !1a @3 =03",
        "Misiom Aries Pro|h|39a5:3d21|ff90/1|55 70 > 55 70 %",
        "MCHOSE headset|h|3837:6011,6013|ff07/222|55 aa 01 00 01 00 01 0b > 55 aa .. .. .. 00 01 0b !00 %m @9 &80",
        "Jabra headset|h|0b0e:2e50,2e51,2e56,2e57,24c7,24c8,24c9,24ca,24e9|ff00/5 ff00/1|05 04 00 5a 46 12 02 > 05 .. .. 5a .. !fe @8 % @7 &01",
        "Jabra headset|h|0b0e:2546,2547,2548,2517,2518,2519|ff00/5 ff00/1|05 08 00 5a 46 12 02 > 05 .. .. 5a .. !fe @8 % @7 &01",
        "Lenovo headset|h|17ef:a07d|ff07/222|I 24 01 > 27 01 00 @7 %",
        "JBL Quantum|h|0ecb:2069,2088,206b,20a5|ff13 1/0|F > 49 %", // report 49 is read without a request

        // Controllers
        "PlayStation controller|c|054c:0ce6,0df2|1/5|> 01 @53 %n+ @53 &10",
        "PlayStation controller|c|054c:0ce6,0df2|1/5|> 31 @54 %n+ @54 &10",
        "PlayStation controller|c|054c:05c4,09cc|1/5|> 01 @30 %n+ @30 &10",
        "PlayStation controller|c|054c:05c4,09cc|1/5|> 11 @32 %n+ @32 &10",
        "GameSir Nova 2 Lite|c|3537:1098,100f|ff7a|00 01 01 > !f4 @18 %",
        "GameSir Super Nova|c|3537:103e|ffa0/1|07 03 0a 01 > 06 .. 0a 01 @13 %",
        "BEITONG KP70A|c|20bc:5130|ff/3|02 15 > 02 15 % .. =01",
        "ASUS ROG Raikiri II|c|0b05:1c92|ff03/1|b0 12 04 > b0 12 04 @5 % @10 =01",
    };
}
